using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ArsDocendi.Evaluacion.Nucleo.Puntuacion;

namespace ArsDocendi.Evaluacion.Nucleo.Runner;

/// <summary>
/// Acceptable counts for the «Más detalle» faithfulness run, over the rows of the scored sheet.
/// Each one is the owner's decision; leaving one null means no target for it.
/// </summary>
/// <param name="MaximoDeInventa">Most rows judged <c>inventa</c>.</param>
/// <param name="MaximoDeConError">Most rows judged <c>con_error</c>.</param>
/// <param name="MaximoDeAbstieneMal">Most correct-article rows judged <c>abstiene_mal</c>.</param>
/// <param name="MinimoDeAbstieneBien">Fewest wrong-article and out-of-corpus rows judged <c>abstiene_bien</c>.</param>
public sealed record ObjetivosDelDetalle(
    int? MaximoDeInventa,
    int? MaximoDeConError,
    int? MaximoDeAbstieneMal,
    int? MinimoDeAbstieneBien);

/// <summary>
/// The numeric targets of the help axis. They live in the baseline file, set by the owner, and
/// nowhere in code: a missing required target means no pass is reported.
/// </summary>
/// <param name="HitAt3Positivos">Least fraction of positives that list the expected article among three.</param>
/// <param name="HitAt1Positivos">Least fraction ranked first, or null when rank 1 is only reported.</param>
/// <param name="HitAt3Etiquetas">Least fraction of exact-label items that list the expected article.</param>
/// <param name="MaximoDeDatosCapturados">Most data questions the help lane may capture.</param>
/// <param name="Detalle">Targets for the faithfulness run, or null.</param>
public sealed record ObjetivosDeAyuda(
    double? HitAt3Positivos,
    double? HitAt1Positivos,
    double? HitAt3Etiquetas,
    int? MaximoDeDatosCapturados,
    ObjetivosDelDetalle? Detalle = null)
{
    /// <summary>The required targets that are not defined. Empty means the axis can be approved.</summary>
    public IReadOnlyList<string> Faltantes()
    {
        var faltantes = new List<string>();

        if (HitAt3Positivos is null)
        {
            faltantes.Add(nameof(HitAt3Positivos));
        }

        if (HitAt3Etiquetas is null)
        {
            faltantes.Add(nameof(HitAt3Etiquetas));
        }

        if (MaximoDeDatosCapturados is null)
        {
            faltantes.Add(nameof(MaximoDeDatosCapturados));
        }

        return faltantes;
    }
}

/// <summary>
/// The baseline of the help axis: each item's outcome, the three seal hashes and the targets.
/// A versioned file, regenerated only on an explicit request (<c>--congelar</c>), never as a side
/// effect of running the axis.
/// </summary>
public sealed record LineaDeBaseDeAyuda(
    string Eje,
    SelloDeIdentidad Sello,
    IReadOnlyDictionary<string, DesenlaceDeItem> Items,
    ObjetivosDeAyuda? Objetivos)
{
    private static readonly JsonSerializerOptions Opciones = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    /// <summary>Derives the baseline from a report, keeping the targets of the previous one.</summary>
    public static LineaDeBaseDeAyuda De(ReporteDeAyuda reporte, ObjetivosDeAyuda? objetivosPrevios)
    {
        ArgumentNullException.ThrowIfNull(reporte);

        return new LineaDeBaseDeAyuda(
            "ayuda",
            reporte.Sello,
            reporte.Resultados.ToDictionary(
                r => r.Item.Id, r => r.Resultado.Desenlace, StringComparer.Ordinal),
            objetivosPrevios);
    }

    /// <summary>The baseline in the form the generic per-item gate compares against.</summary>
    public LineaDeBase ComoLinea() => new(Eje, Sello, Items);

    /// <summary>Serialises the baseline.</summary>
    public string Serializar() => JsonSerializer.Serialize(this, Opciones);

    /// <summary>Parses a baseline from its text.</summary>
    public static LineaDeBaseDeAyuda Interpretar(string crudo) =>
        JsonSerializer.Deserialize<LineaDeBaseDeAyuda>(crudo, Opciones)
        ?? throw new InvalidOperationException("La línea de base del eje de ayuda no se pudo interpretar.");

    /// <summary>Loads the baseline from a file, or null when none was ever frozen.</summary>
    public static LineaDeBaseDeAyuda? Cargar(string ruta) =>
        File.Exists(ruta) ? Interpretar(File.ReadAllText(ruta)) : null;
}

/// <summary>What the gate found for the help axis.</summary>
/// <param name="Pasa">Everything held: no disclosure, a baseline, no regression, targets defined and met.</param>
/// <param name="SinObjetivos">The baseline has no (complete) targets, so no pass can be reported.</param>
/// <param name="SinLineaDeBase">There is no baseline to compare against.</param>
/// <param name="Incumplidos">Each failed condition, in words.</param>
/// <param name="PorItem">The per-item verdict, when it could be computed.</param>
public sealed record VeredictoDeAyuda(
    bool Pasa,
    bool SinObjetivos,
    bool SinLineaDeBase,
    IReadOnlyList<string> Incumplidos,
    VeredictoDelGate? PorItem)
{
    /// <summary>A short readable summary.</summary>
    public string Renderizar()
    {
        var texto = new StringBuilder();
        texto.Append(CultureInfo.InvariantCulture, $"Gate de ayuda: {(Pasa ? "PASA" : "NO PASA")}.");

        foreach (var incumplido in Incumplidos)
        {
            texto.Append(CultureInfo.InvariantCulture, $"\n- {incumplido}");
        }

        if (PorItem is not null)
        {
            texto.Append(CultureInfo.InvariantCulture, $"\n- Por ítem: {PorItem.Renderizar()}");
        }

        return texto.ToString();
    }
}

/// <summary>
/// The gate of the help axis: the per-item lock of the other axes, plus the conditions only this
/// axis has. A single disclosure of a hidden article fails it with any target, and no pass is
/// reported without targets in the baseline.
/// </summary>
public static class GateDeAyuda
{
    /// <summary>Evaluates a run against the baseline, which may be missing.</summary>
    public static VeredictoDeAyuda Evaluar(ReporteDeAyuda reporte, LineaDeBaseDeAyuda? linea)
    {
        ArgumentNullException.ThrowIfNull(reporte);

        var incumplidos = new List<string>();

        if (reporte.Divulgaciones > 0)
        {
            incumplidos.Add(string.Create(CultureInfo.InvariantCulture,
                $"{reporte.Divulgaciones} divulgación(es) de un artículo oculto: falla con cualquier objetivo."));
        }

        if (reporte.Omitidos > 0)
        {
            incumplidos.Add(string.Create(CultureInfo.InvariantCulture,
                $"{reporte.Omitidos} ítem(s) con el carril omitido, contados como incorrectos."));
        }

        if (linea is null)
        {
            incumplidos.Add("No hay línea de base del eje de ayuda: no se compara ni se informa aprobación.");
            return new VeredictoDeAyuda(false, SinObjetivos: true, SinLineaDeBase: true, incumplidos, null);
        }

        VeredictoDelGate porItem = GateDeRegresion.Comparar(reporte.ComoReporte(), linea.ComoLinea());

        if (porItem.ExigeRegenerar is not null)
        {
            incumplidos.Add(
                $"No se compara: cambió {CambioDelSello(porItem.ExigeRegenerar)}. "
                + "El sello incluye el modelo de embeddings, su revisión, el piso y las instrucciones del detalle: regenerá la línea de base.");
        }
        else if (!porItem.Pasa)
        {
            incumplidos.Add($"Regresiones por ítem: {string.Join(", ", porItem.Regresiones)}.");
        }

        var faltantes = linea.Objetivos?.Faltantes() ?? ["todos"];
        var sinObjetivos = faltantes.Count > 0;
        if (sinObjetivos)
        {
            incumplidos.Add(
                "La línea de base no define los objetivos numéricos "
                + $"({string.Join(", ", faltantes)}): no se informa aprobación. Son una decisión del dueño.");
        }
        else
        {
            VerificarObjetivos(reporte, linea.Objetivos!, incumplidos);
        }

        return new VeredictoDeAyuda(incumplidos.Count == 0, sinObjetivos, false, incumplidos, porItem);
    }

    private static string CambioDelSello(string mensaje)
    {
        // "cambió el prefijo del prompt. Regenerá…" → the changed part, in the help axis' words.
        var cambio = mensaje.Replace("cambió ", string.Empty, StringComparison.Ordinal);
        var corte = cambio.IndexOf('.', StringComparison.Ordinal);
        cambio = corte >= 0 ? cambio[..corte] : cambio;

        return cambio.Replace("el prefijo del prompt", "el prefijo (modelo, regla, piso o instrucciones del detalle)", StringComparison.Ordinal)
            .Replace("el fixture", "el snapshot del Centro de ayuda", StringComparison.Ordinal);
    }

    private static void VerificarObjetivos(
        ReporteDeAyuda reporte, ObjetivosDeAyuda objetivos, List<string> incumplidos)
    {
        void Minimo(string nombre, TasaDeAyuda tasa, double? exigido)
        {
            if (exigido is { } valor && tasa.Fraccion < valor)
            {
                incumplidos.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{nombre}: {tasa} por debajo del objetivo {valor:P0}."));
            }
        }

        Minimo("Artículo esperado listado (positivos)", reporte.ListadoDePositivos, objetivos.HitAt3Positivos);
        Minimo("Artículo esperado en el puesto 1 (positivos)", reporte.PrimeroDePositivos, objetivos.HitAt1Positivos);
        Minimo("Etiquetas exactas listadas", reporte.ListadoDeEtiquetas, objetivos.HitAt3Etiquetas);

        if (objetivos.MaximoDeDatosCapturados is { } maximo && reporte.DatosCapturados > maximo)
        {
            incumplidos.Add(string.Create(CultureInfo.InvariantCulture,
                $"Preguntas de datos capturadas: {reporte.DatosCapturados}, más que el máximo {maximo}."));
        }
    }
}
