using Modules.Asistente;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Runner;

/// <summary>
/// The preflight of the help axis: the embedding runtime answers with the configured model and
/// revision and returns a real vector, and the index is built for it. With the runtime down the
/// lane is skipped, and a report would be the lane's absence measured as a result, so the run
/// refuses to start instead.
/// </summary>
public static class PreflightDeAyuda
{
    /// <summary>Checks the runtime and the index.</summary>
    /// <param name="estado">The index state the indexer publishes.</param>
    /// <param name="generador">The embeddings client the lane uses.</param>
    /// <param name="opciones">The configured model, revision and dimension.</param>
    /// <param name="exigirCalibracion">
    /// Whether a calibration entry for this model must already exist. The axis needs it (the lane is
    /// skipped without one); the calibration run is what produces it.
    /// </param>
    /// <param name="ct">Cancellation.</param>
    internal static async Task<ResultadoDePreflight> VerificarAsync(
        EstadoDelIndiceDeAyuda estado,
        IGeneradorDeEmbeddings generador,
        OpcionesDeAyuda opciones,
        bool exigirCalibracion,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(estado);
        ArgumentNullException.ThrowIfNull(generador);
        ArgumentNullException.ThrowIfNull(opciones);

        try
        {
            var info = await generador.ConsultarInfoAsync(ct);

            if (!string.Equals(info.IdDelModelo, opciones.ModeloDeEmbeddings, StringComparison.Ordinal))
            {
                return ResultadoDePreflight.Rechaza(
                    $"El runtime de embeddings sirve '{info.IdDelModelo}' y la configuración pide '{opciones.ModeloDeEmbeddings}'.");
            }

            if (info.RevisionDelModelo is { } revision
                && !string.Equals(revision, opciones.RevisionDelModelo, StringComparison.Ordinal))
            {
                return ResultadoDePreflight.Rechaza(
                    $"El runtime reporta la revisión '{revision}' y la configuración fija '{opciones.RevisionDelModelo}'.");
            }

            // A real vector, with the dimension the generator itself checks.
            await generador.GenerarConsultaAsync("prueba de conectividad del evaluador", ct);
        }
        catch (FalloDeEmbeddingsException falla)
        {
            return ResultadoDePreflight.Rechaza(
                $"El runtime de embeddings no está disponible ({falla.Motivo}): {falla.Message}");
        }

        var actual = estado.Actual;

        if (!actual.IndiceListo)
        {
            return ResultadoDePreflight.Rechaza(
                $"El índice de ayuda no está listo ({actual.MotivoDelIndice}). Sin índice el carril se omite y el eje no mide nada.");
        }

        if (exigirCalibracion && actual.Calibracion is null)
        {
            return ResultadoDePreflight.Rechaza(
                "No hay una entrada de calibración para este modelo, dimensión y regla de fragmentos: el carril se omite. "
                + "Corré --calibrar-ayuda y cargá la entrada en calibracion-ayuda.json antes del eje.");
        }

        return ResultadoDePreflight.Aprueba;
    }
}
