using ArsDocendi.Evaluacion.Nucleo.Dataset;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Runner;

/// <summary>Wraps the chat provider and keeps the raw text of the last answer.</summary>
public sealed class GrabadorDeSalida(IProveedorDeModelo interno) : IProveedorDeModelo
{
    private readonly Lock _candado = new();

    /// <inheritdoc />
    public string Nombre => interno.Nombre;

    /// <inheritdoc />
    public bool EsSimulado => interno.EsSimulado;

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
/// Runs the «Más detalle» faithfulness subset through the real detail lane and produces the rows of the
/// scoring sheet, with the verdict, note and reviewer columns empty for a person to fill.
/// </summary>
internal sealed class RunnerDeDetalle(
    Func<CarrilDeDetalle> carrilPorCaso,
    IResolutorDeActores actores,
    FuentesDeAyuda fuentes,
    GrabadorDeSalida grabador)
{
    /// <summary>How many times each case runs unless told otherwise.</summary>
    public const int RepeticionesPorDefecto = 3;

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
