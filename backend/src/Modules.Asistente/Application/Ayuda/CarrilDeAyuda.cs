using System.Diagnostics;
using ArsDocendi.Shared.Identity;
using Microsoft.Extensions.Logging;

namespace Modules.Asistente.Application;

/// <summary>How the help lane ended for a captured question (design D7).</summary>
internal enum DesenlaceDelCarrilDeAyuda
{
    /// <summary>One to three visible articles reached the floor.</summary>
    Lista,

    /// <summary>No visible article reached the floor. Never falls through to the SQL lane.</summary>
    SinArticulo,

    /// <summary>The lane could not run: the turn continues as it would without it.</summary>
    Omitida,
}

/// <summary>What the lane hands back to the conversational layer.</summary>
internal sealed record ResultadoDelCarrilDeAyuda(
    DesenlaceDelCarrilDeAyuda Desenlace,
    string Texto,
    IReadOnlyList<ArticuloDeAyudaServido> Articulos)
{
    public static ResultadoDelCarrilDeAyuda Omitida { get; } = new(DesenlaceDelCarrilDeAyuda.Omitida, string.Empty, []);

    public static ResultadoDelCarrilDeAyuda SinArticulo { get; } =
        new(DesenlaceDelCarrilDeAyuda.SinArticulo, PoliticaDeAbstencion.TextoSinArticuloDeAyuda, []);
}

/// <summary>
/// The help lane: embed the question, take the best fragment of each article the actor may see at
/// or above the calibrated floor, and list at most three (design D6/D7). It needs no chat model,
/// so it runs under an open breaker, an exhausted quota and maintenance, and it never makes a
/// provider call: the cost of a help turn is one embedding and one exact scan.
/// </summary>
/// <remarks>
/// Public only because <see cref="CapaConversacional"/> is: every member is internal, and it is
/// registered through a factory because the container does not see internal constructors.
/// </remarks>
public sealed class CarrilDeAyuda
{
    private readonly EstadoDelIndiceDeAyuda estado;
    private readonly IGeneradorDeEmbeddings generador;
    private readonly IConsultasDeAyuda consultas;
    private readonly FuentesDeAyuda fuentes;
    private readonly IConsultasIdentity identidad;
    private readonly ILogger<CarrilDeAyuda> log;

    internal CarrilDeAyuda(
        EstadoDelIndiceDeAyuda estado,
        IGeneradorDeEmbeddings generador,
        IConsultasDeAyuda consultas,
        FuentesDeAyuda fuentes,
        IConsultasIdentity identidad,
        ILogger<CarrilDeAyuda> log)
    {
        this.estado = estado;
        this.generador = generador;
        this.consultas = consultas;
        this.fuentes = fuentes;
        this.identidad = identidad;
        this.log = log;
    }

    /// <summary>The most articles a list carries.</summary>
    internal const int MaximoDeArticulos = 3;

    /// <summary>Whether the lane can run now: index ready, runtime reachable and a calibration committed.</summary>
    internal bool Disponible => estado.Actual.Disponible;

    /// <summary>Resolves a question the gate already captured.</summary>
    internal async Task<ResultadoDelCarrilDeAyuda> ResolverAsync(Guid actor, string mensaje, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mensaje);

        var inicio = Stopwatch.GetTimestamp();
        var indice = estado.Actual;

        if (!indice.Disponible)
        {
            return Omitir(MotivoDelLog(indice.Motivo), inicio);
        }

        var calibracion = indice.Calibracion!;

        float[] vector;
        try
        {
            vector = await generador.GenerarConsultaAsync(mensaje.Trim(), ct);
        }
        catch (FalloDeEmbeddingsException falla)
        {
            return Omitir(MotivoDelLog(falla.Motivo), inicio);
        }

        // The permissions are read after the embedding on purpose: a runtime that is down never
        // costs a database round trip. They come from identity and never from the request.
        var permisos = await identidad.ObtenerCodigosDePermisosAsync(actor, ct);

        IReadOnlyList<CandidatoDeAyuda> candidatos;
        try
        {
            candidatos = await consultas.BuscarAsync(
                new BusquedaDeAyuda(
                    vector, permisos, indice.Modelo!, indice.Dimension!.Value, calibracion.Piso, MaximoDeArticulos),
                ct);
        }
        catch (FalloDeBusquedaDeAyudaException excepcion)
        {
            log.LogWarning(excepcion, "La consulta del Centro de ayuda falló; se omite el carril.");
            return Omitir("consulta", inicio);
        }

        if (candidatos.Count == 0)
        {
            log.LogInformation(
                "Carril de ayuda: sin artículo en {Milisegundos} ms.", Milisegundos(inicio));
            return ResultadoDelCarrilDeAyuda.SinArticulo;
        }

        var articulos = new List<ArticuloDeAyudaServido>(candidatos.Count);
        string? literalDelPrimero = null;

        foreach (var candidato in candidatos)
        {
            var articulo = fuentes.Articulo($"{candidato.ModuloSlug}/{candidato.ArticuloSlug}");
            var fragmento = fuentes.Fragmento(candidato.FragmentoId);
            var modulo = fuentes.Modulo(candidato.ModuloSlug);

            if (articulo is null || fragmento is null || modulo is null)
            {
                // The index and the snapshot are built from the same file, so this is not expected;
                // an article that cannot be rendered is not listed.
                continue;
            }

            literalDelPrimero ??= TextoDeAyuda.Literal(articulo, fragmento);
            articulos.Add(new ArticuloDeAyudaServido(
                articulo.Referencia, articulo.Titulo, modulo.Titulo, TextoDeAyuda.Ancla(articulo, fragmento), fragmento.Id));
        }

        if (articulos.Count == 0)
        {
            return Omitir("indice", inicio);
        }

        log.LogInformation(
            "Carril de ayuda: lista de {Candidatos} en {Milisegundos} ms (mejor fragmento {Tipo}, puntaje {Puntaje}).",
            articulos.Count,
            Milisegundos(inicio),
            candidatos[0].Tipo,
            Math.Round(candidatos[0].Puntaje, 2));

        return new ResultadoDelCarrilDeAyuda(
            DesenlaceDelCarrilDeAyuda.Lista, TextoDeAyuda.Respuesta(literalDelPrimero!, articulos), articulos);
    }

    private ResultadoDelCarrilDeAyuda Omitir(string motivo, long inicio)
    {
        log.LogInformation(
            "Carril de ayuda omitido ({Motivo}) tras {Milisegundos} ms.", motivo, Milisegundos(inicio));
        return ResultadoDelCarrilDeAyuda.Omitida;
    }

    private static long Milisegundos(long inicio) => (long)Stopwatch.GetElapsedTime(inicio).TotalMilliseconds;

    private static string MotivoDelLog(MotivoDeFalloDeEmbeddings motivo) => motivo switch
    {
        MotivoDeFalloDeEmbeddings.Timeout => "timeout",
        MotivoDeFalloDeEmbeddings.Breaker => "breaker",
        _ => "runtime",
    };

    private static string MotivoDelLog(MotivoDeIndisponibilidad motivo) => motivo switch
    {
        MotivoDeIndisponibilidad.SinCalibracion => "calibracion",
        MotivoDeIndisponibilidad.ModeloDistinto or MotivoDeIndisponibilidad.RevisionDistinta
            or MotivoDeIndisponibilidad.DimensionDistinta => "modelo",
        MotivoDeIndisponibilidad.SinRuntime or MotivoDeIndisponibilidad.RuntimeInalcanzable => "runtime",
        _ => "indice",
    };
}
