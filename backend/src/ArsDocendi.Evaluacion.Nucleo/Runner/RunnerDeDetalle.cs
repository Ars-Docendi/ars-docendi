using ArsDocendi.Evaluacion.Nucleo.Dataset;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Runner;

/// <summary>
/// Wraps the chat provider and keeps the raw text of the last answer. The detail lane drops the
/// model's text when it abstains, and the reviewer needs to read exactly what the model said (a
/// sentence prepended to the fixed abstention, a variant of it) to give a verdict.
/// </summary>
public sealed class GrabadorDeSalida(IProveedorDeModelo interno) : IProveedorDeModelo
{
    private readonly Lock _candado = new();

    /// <inheritdoc />
    public string Nombre => interno.Nombre;

    /// <inheritdoc />
    public bool EsSimulado => interno.EsSimulado;

    /// <summary>The text of the last answer since <see cref="Reiniciar"/>, or null when there was none.</summary>
    public string? UltimaSalida { get; private set; }

    /// <summary>Forgets the last answer. Called before each call of the run.</summary>
    public void Reiniciar()
    {
        lock (_candado)
        {
            UltimaSalida = null;
        }
    }

    /// <inheritdoc />
    public async Task<RespuestaDelModelo> CompletarAsync(SolicitudAlModelo solicitud, CancellationToken ct)
    {
        var respuesta = await interno.CompletarAsync(solicitud, ct);

        lock (_candado)
        {
            UltimaSalida = respuesta.Texto;
        }

        return respuesta;
    }
}

/// <summary>
/// Runs the «Más detalle» faithfulness subset through the real detail lane and produces the rows
/// of the scoring sheet, with the verdict, note and reviewer columns empty for a person to fill.
/// </summary>
/// <remarks>
/// <b>Each case runs several times.</b> In the spike the same prompt, at temperature 0 on the
/// local llama-server, was answered twice and then abstained on a wrong article: a single run
/// does not measure that risk, so every repetition is its own row and the sheet keeps all of them.
/// </remarks>
internal sealed class RunnerDeDetalle(
    Func<CarrilDeDetalle> carrilPorCaso,
    IResolutorDeActores actores,
    FuentesDeAyuda fuentes,
    GrabadorDeSalida grabador)
{
    /// <summary>How many times each case runs unless told otherwise.</summary>
    public const int RepeticionesPorDefecto = 3;

    /// <summary>Runs every case <paramref name="repeticiones"/> times.</summary>
    /// <param name="dataset">The faithfulness subset.</param>
    /// <param name="modelo">Identifier of the chat model, recorded in every row.</param>
    /// <param name="repeticiones">Runs per case; at least one.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<IReadOnlyList<FilaDeHoja>> CorrerAsync(
        DatasetDeDetalle dataset, string modelo, int repeticiones, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelo);
        ArgumentOutOfRangeException.ThrowIfLessThan(repeticiones, 1);

        var sello = new SelloDeHoja(
            SelloDeAyuda.HuellaDeLasInstrucciones(),
            SelloDeAyuda.HuellaDelRenderizado(fuentes.Snapshot),
            dataset.Huella);

        var filas = new List<FilaDeHoja>(dataset.Items.Count * repeticiones);

        foreach (var item in dataset.Items)
        {
            var articulo = fuentes.Articulo(item.Articulo)
                ?? throw new InvalidOperationException($"El caso '{item.Id}' nombra el artículo '{item.Articulo}', que no existe.");
            var modulo = fuentes.Modulo(articulo.ModuloSlug)!;
            var servido = new ArticuloDeAyudaServido(
                articulo.Referencia, articulo.Titulo, modulo.Titulo, null, $"{articulo.Referencia}#articulo");

            for (var repeticion = 1; repeticion <= repeticiones; repeticion++)
            {
                grabador.Reiniciar();

                // The question is the user's original one, and the list is the one the help lane would
                // have served had it offered this article: «Más detalle» only reads it.
                var resultado = await carrilPorCaso().ResolverAsync(
                    actores.Resolver(item.Actor),
                    new ListaDeAyudaServida(item.Pregunta, [servido]),
                    item.Articulo,
                    ct);

                var salida = grabador.UltimaSalida ?? string.Empty;

                filas.Add(new FilaDeHoja(
                    item.Id,
                    item.Caso,
                    repeticion,
                    item.Pregunta,
                    item.Articulo,
                    item.ArticuloEsperado ?? string.Empty,
                    salida,
                    resultado.Desenlace.ToString(),
                    AbstencionDetectada: DetectorDeAbstencionDelDetalle.EsAbstencion(salida),
                    ChequeosDelDetalle.Evaluar(salida, articulo, modulo),
                    Veredicto: string.Empty,
                    Nota: string.Empty,
                    Revisor: string.Empty,
                    sello.HuellaInstrucciones,
                    sello.HuellaRenderizado,
                    sello.HuellaDataset,
                    modelo));
            }
        }

        return filas;
    }
}
