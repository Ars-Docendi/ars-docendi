using System.Diagnostics;
using ArsDocendi.Shared.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Modules.Asistente.Application;

/// <summary>How a «Más detalle» request ended.</summary>
internal enum DesenlaceDelCarrilDeDetalle
{
    /// <summary>Not served: never listed here, the thread expired, or the actor lost visibility. No call was made.</summary>
    NoDisponible,

    /// <summary>The model wrote prose from the article.</summary>
    Detalle,

    /// <summary>The model said the article does not answer, or its output could not be used.</summary>
    SinRespuesta,

    /// <summary>The call failed; the turn is degraded service.</summary>
    Degradado,
}

/// <summary>What the detail lane hands back to the conversational layer.</summary>
internal sealed record ResultadoDelCarrilDeDetalle(
    DesenlaceDelCarrilDeDetalle Desenlace,
    ArticuloDeAyudaServido? Articulo = null,
    string? TextoDelArticulo = null,
    string? Prosa = null,
    CausaDelTurno? Causa = null,
    string? TextoDeLaDegradacion = null)
{
    public static ResultadoDelCarrilDeDetalle NoDisponible { get; } = new(DesenlaceDelCarrilDeDetalle.NoDisponible);
}

/// <summary>
/// The «Más detalle» lane (design D9): one chat-model call grounded only on the article the user
/// chose. The request is served only for an article this thread listed, and visibility is checked
/// again now with the permissions identity holds today. Everything that cannot be served ends in
/// the same answer with no call, so the response never tells the requester whether the article
/// exists.
/// </summary>
/// <remarks>
/// Public only because <see cref="CapaConversacional"/> is: every member is internal, and it is
/// registered through a factory because the container does not see internal constructors.
/// </remarks>
public sealed class CarrilDeDetalle
{
    private readonly IProveedorDeModelo modelo;
    private readonly IConsultasDeAyuda consultas;
    private readonly FuentesDeAyuda fuentes;
    private readonly IConsultasIdentity identidad;
    private readonly IOptions<OpcionesAsistente> opciones;
    private readonly ILogger<CarrilDeDetalle> log;

    internal CarrilDeDetalle(
        IProveedorDeModelo modelo,
        IConsultasDeAyuda consultas,
        FuentesDeAyuda fuentes,
        IConsultasIdentity identidad,
        IOptions<OpcionesAsistente> opciones,
        ILogger<CarrilDeDetalle> log)
    {
        this.modelo = modelo;
        this.consultas = consultas;
        this.fuentes = fuentes;
        this.identidad = identidad;
        this.opciones = opciones;
        this.log = log;
    }

    /// <summary>
    /// Resolves a request for <paramref name="articulo"/> (<c>modulo/articulo</c>) against the list the
    /// thread served, or against nothing when the thread holds none.
    /// </summary>
    internal async Task<ResultadoDelCarrilDeDetalle> ResolverAsync(
        Guid actor, ListaDeAyudaServida? lista, string articulo, CancellationToken ct)
    {
        var inicio = Stopwatch.GetTimestamp();

        var servido = lista?.Articulos.FirstOrDefault(a => string.Equals(a.Id, articulo, StringComparison.Ordinal));
        if (lista is null || servido is null)
        {
            return NoServido(inicio);
        }

        var delArticulo = fuentes.Articulo(servido.Id);
        var fragmento = fuentes.Fragmento(servido.FragmentoId);
        var delModulo = delArticulo is null ? null : fuentes.Modulo(delArticulo.ModuloSlug);
        if (delArticulo is null || fragmento is null || delModulo is null)
        {
            // The list was built from this same snapshot, so this is a snapshot that changed under a
            // live thread (a deploy): the article cannot be rendered, so it cannot be served.
            return NoServido(inicio);
        }

        // The permissions come from identity now, never from the request and never from the time the
        // list was served: an actor who lost the permission since gets the same answer as a stranger.
        var permisos = await identidad.ObtenerCodigosDePermisosAsync(actor, ct);

        bool visible;
        try
        {
            visible = await consultas.EsVisibleAsync(delArticulo.ModuloSlug, delArticulo.Slug, permisos, ct);
        }
        catch (FalloDeBusquedaDeAyudaException excepcion)
        {
            // Fails closed: with no way to check, nothing is served.
            log.LogWarning(excepcion, "No se pudo revisar la visibilidad del artículo; no se sirve el detalle.");
            return NoServido(inicio);
        }

        if (!visible)
        {
            return NoServido(inicio);
        }

        var textoDelArticulo = TextoDeAyuda.Literal(delArticulo, fragmento);

        string salida;
        bool cortada;
        try
        {
            var respuesta = await modelo.CompletarAsync(
                new SolicitudAlModelo
                {
                    PrefijoEstable = InstruccionesDelDetalle.Texto,
                    Mensaje = ArmarMensaje(lista.Pregunta, RenderizadorDeArticulo.Renderizar(delArticulo, delModulo)),
                    Temperatura = 0m,
                    Esfuerzo = EsfuerzoDelModelo.Minimo,
                    // Configurable (Ayuda:TopeDeTokensDelDetalle, 400): the spike's longest answer was 142
                    // tokens for the 120-word instruction, so the default never cuts a healthy one.
                    MaximoDeTokens = opciones.Value.Ayuda.TopeDeTokensDelDetalle,
                },
                ct);

            salida = respuesta.Texto?.Trim() ?? string.Empty;
            cortada = respuesta.SeQuedoSinTokens;
        }
        catch (TechoDeLlamadasSuperado)
        {
            log.LogWarning("El turno del asistente agotó su techo de llamadas al modelo.");
            return Degradado(CausaDelTurno.TechoDeLlamadas, null);
        }
        catch (ProveedorNoDisponible)
        {
            log.LogInformation("El corte al proveedor del modelo sigue abierto.");
            return Degradado(CausaDelTurno.ProveedorNoDisponible, null);
        }
        catch (ProveedorSaturado excepcion)
        {
            log.LogInformation("{Motivo}", excepcion.Message);
            return Degradado(CausaDelTurno.ProveedorSaturado, PoliticaDeAbstencion.TextoProveedorSaturado);
        }
        catch (TimeoutDelProveedor excepcion)
        {
            log.LogWarning(excepcion, "El proveedor del modelo agotó el tiempo de la llamada.");
            return Degradado(CausaDelTurno.TimeoutProveedor, null);
        }
        catch (HttpRequestException excepcion)
        {
            log.LogWarning(excepcion, "El proveedor del modelo no respondió.");
            return Degradado(CausasDelTurno.DeHttp(excepcion.StatusCode), null);
        }
        catch (TaskCanceledException excepcion) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(excepcion, "El proveedor del modelo agotó su tiempo de respuesta.");
            return Degradado(CausaDelTurno.TimeoutProveedor, null);
        }

        var milisegundos = (long)Stopwatch.GetElapsedTime(inicio).TotalMilliseconds;

        // Output cut at the ceiling is never shown: half an explanation is worse than none. It ends the
        // way an abstention does, with the cause the SQL lane uses for the same event.
        if (cortada)
        {
            log.LogInformation("Detalle de ayuda: generacion_cortada en {Milisegundos} ms.", milisegundos);
            return SinRespuesta(servido, textoDelArticulo, CausaDelTurno.GeneracionCortada);
        }

        if (salida.Length == 0)
        {
            log.LogWarning("Detalle de ayuda: el modelo no devolvió texto.");
            return SinRespuesta(servido, textoDelArticulo, CausaDelTurno.RespuestaIninteligible);
        }

        // Only the verdict is logged: never the question, the article text or the model output.
        if (DetectorDeAbstencionDelDetalle.EsAbstencion(salida))
        {
            log.LogInformation("Detalle de ayuda: detalle_sin_respuesta en {Milisegundos} ms.", milisegundos);
            return SinRespuesta(servido, textoDelArticulo, causa: null);
        }

        log.LogInformation("Detalle de ayuda: detalle en {Milisegundos} ms.", milisegundos);
        return new ResultadoDelCarrilDeDetalle(
            DesenlaceDelCarrilDeDetalle.Detalle, servido, textoDelArticulo, salida);
    }

    /// <summary>
    /// The user message: the original question (never the button label) and the article rendered as
    /// plain text. Nothing else is in the grounding.
    /// </summary>
    internal static string ArmarMensaje(string pregunta, string articuloRenderizado) =>
        $"Pregunta del usuario:\n{pregunta}\n\nArtículo del Centro de ayuda:\n\n{articuloRenderizado}";

    // One reason for every case on purpose: a log line that told «lost visibility» from «never
    // listed» would let whoever reads the logs tell a hidden article from an absent one.
    private ResultadoDelCarrilDeDetalle NoServido(long inicio)
    {
        log.LogInformation(
            "Detalle de ayuda no servido tras {Milisegundos} ms.",
            (long)Stopwatch.GetElapsedTime(inicio).TotalMilliseconds);
        return ResultadoDelCarrilDeDetalle.NoDisponible;
    }

    private static ResultadoDelCarrilDeDetalle SinRespuesta(
        ArticuloDeAyudaServido articulo, string textoDelArticulo, CausaDelTurno? causa) =>
        new(DesenlaceDelCarrilDeDetalle.SinRespuesta, articulo, textoDelArticulo, Causa: causa);

    private static ResultadoDelCarrilDeDetalle Degradado(CausaDelTurno causa, string? texto) =>
        new(DesenlaceDelCarrilDeDetalle.Degradado, Causa: causa, TextoDeLaDegradacion: texto);
}
