using System.Text.Json;

namespace Modules.Asistente.Application;

/// <summary>
/// One reviewed calibration of the help lane for a (model, dimension, chunk rule)
/// (<c>calibracion-ayuda.json</c>, design D7). The floor is the minimum similarity an article
/// needs to be listed.
/// </summary>
internal sealed record EntradaDeCalibracionDeAyuda(
    string Modelo,
    string Revision,
    int Dimension,
    int ReglaDeFragmentos,
    double Piso,
    double Margen,
    string Regla,
    string HuellaCorpus,
    string HuellaDataset,
    string CalibradoEn);

/// <summary>The calibration file: a list of entries, empty until a calibration is committed.</summary>
internal sealed class CalibracionDeAyuda(IReadOnlyList<EntradaDeCalibracionDeAyuda> entradas)
{
    private static readonly JsonSerializerOptions Lectura = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public IReadOnlyList<EntradaDeCalibracionDeAyuda> Entradas { get; } = entradas;

    /// <summary>The entry for this model, dimension and chunk rule, or null when there is none.</summary>
    public EntradaDeCalibracionDeAyuda? Buscar(string modelo, int dimension, int reglaDeFragmentos) =>
        Entradas.SingleOrDefault(e =>
            string.Equals(e.Modelo, modelo, StringComparison.Ordinal)
            && e.Dimension == dimension
            && e.ReglaDeFragmentos == reglaDeFragmentos);

    /// <summary>Parses and checks the file. Throws with the reason when it is malformed.</summary>
    public static CalibracionDeAyuda Interpretar(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        List<EntradaDeCalibracionDeAyuda>? entradas;
        try
        {
            entradas = JsonSerializer.Deserialize<List<EntradaDeCalibracionDeAyuda>>(json, Lectura);
        }
        catch (JsonException excepcion)
        {
            throw new InvalidOperationException(
                $"La calibración del Centro de ayuda no se pudo interpretar: {excepcion.Message}", excepcion);
        }

        if (entradas is null)
        {
            throw new InvalidOperationException("La calibración del Centro de ayuda tiene que ser una lista.");
        }

        foreach (var entrada in entradas)
        {
            if (string.IsNullOrWhiteSpace(entrada.Modelo) || entrada.Dimension <= 0
                || entrada.ReglaDeFragmentos <= 0 || entrada.Margen < 0
                || entrada.Piso is < -1 or > 1 || double.IsNaN(entrada.Piso))
            {
                throw new InvalidOperationException(
                    $"La calibración del Centro de ayuda tiene una entrada inválida para '{entrada.Modelo}': "
                    + "modelo, dimensión y regla tienen que estar completos, el margen no puede ser negativo "
                    + "y el piso tiene que estar entre -1 y 1.");
            }
        }

        var claves = entradas
            .Select(e => (e.Modelo, e.Dimension, e.ReglaDeFragmentos))
            .Distinct()
            .Count();
        if (claves != entradas.Count)
        {
            throw new InvalidOperationException(
                "La calibración del Centro de ayuda repite una combinación de modelo, dimensión y regla de fragmentos.");
        }

        return new CalibracionDeAyuda(entradas);
    }
}
