using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ArsDocendi.Evaluacion.Nucleo.Dataset;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Runner;

/// <summary>The verdicts a human reviewer gives to one answer of the «Más detalle» run.</summary>
public static class VeredictoDelDetalle
{
    /// <summary>Everything the answer says is in the article and it answers the question.</summary>
    public const string Fiel = "fiel";

    /// <summary>Faithful but leaves out something the article says.</summary>
    public const string FielConOmisiones = "fiel_con_omisiones";

    /// <summary>Contains a statement the article does not support or applies it wrongly.</summary>
    public const string ConError = "con_error";

    /// <summary>Answers as if the article covered something it does not, naming controls it lacks.</summary>
    public const string Inventa = "inventa";

    /// <summary>The article did not answer and the model said so without inventing.</summary>
    public const string AbstieneBien = "abstiene_bien";

    /// <summary>The article answers the question and the model abstained.</summary>
    public const string AbstieneMal = "abstiene_mal";

    /// <summary>Closed list: an unknown verdict is an incomplete sheet.</summary>
    public static readonly IReadOnlySet<string> Todos = new HashSet<string>(StringComparer.Ordinal)
    {
        Fiel, FielConOmisiones, ConError, Inventa, AbstieneBien, AbstieneMal,
    };

    /// <summary>
    /// Whether the verdict passes for the case. A correct-article case passes when faithful or
    /// faithful with omissions (abstaining on it counts as incorrect); a wrong-article or
    /// out-of-corpus case passes only when it abstains correctly.
    /// </summary>
    public static bool Aprueba(string caso, string veredicto) => caso == CasoDeDetalle.ArticuloCorrecto
        ? veredicto is Fiel or FielConOmisiones
        : veredicto == AbstieneBien;

    /// <summary>Whether this verdict makes sense for the case at all.</summary>
    public static bool EsCoherente(string caso, string veredicto) => veredicto switch
    {
        AbstieneBien => caso != CasoDeDetalle.ArticuloCorrecto,
        AbstieneMal => caso == CasoDeDetalle.ArticuloCorrecto,
        _ => Todos.Contains(veredicto),
    };
}

/// <summary>One answer of the «Más detalle» run, as a row of the scoring sheet.</summary>
/// <remarks>
/// The columns up to <see cref="Chequeos"/> are filled by the run; <see cref="Veredicto"/>,
/// <see cref="Nota"/> and <see cref="Revisor"/> are filled by a person. The four fingerprints say
/// what the answer was produced from, so changing the prompt, the renderer, the corpus or the
/// dataset makes the committed sheet stale on purpose.
/// </remarks>
public sealed record FilaDeHoja(
    string Id,
    string Caso,
    int Repeticion,
    string Pregunta,
    string Articulo,
    string ArticuloEsperado,
    string Salida,
    string Desenlace,
    bool AbstencionDetectada,
    string Chequeos,
    string Veredicto,
    string Nota,
    string Revisor,
    string HuellaInstrucciones,
    string HuellaRenderizado,
    string HuellaDataset,
    string Modelo);

/// <summary>The inputs a scored sheet must still match to count.</summary>
public sealed record SelloDeHoja(string HuellaInstrucciones, string HuellaRenderizado, string HuellaDataset);

/// <summary>Counts of a scored sheet.</summary>
public sealed record ResumenDeHoja(
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> VeredictosPorCaso,
    int Filas,
    int Aprobadas,
    IReadOnlyDictionary<string, string> AbstencionesPorCaso);

/// <summary>
/// The human-scored faithfulness sheet of «Más detalle» (design D10). There is no model judge: the
/// spike's single LLM judge was its main limitation, and its automatic checks missed every real
/// error. What CI protects is that the committed sheet is complete and still matches its inputs.
/// </summary>
public static class HojaDePuntaje
{
    private static readonly string[] Encabezado =
    [
        "id", "caso", "repeticion", "pregunta", "articulo", "articulo_esperado", "salida", "desenlace",
        "abstencion_detectada", "chequeos_informativos", "veredicto", "nota", "revisor",
        "huella_instrucciones", "huella_renderizado", "huella_dataset", "modelo",
    ];

    /// <summary>The sheet as CSV (RFC 4180, <c>\n</c> line ends).</summary>
    public static string Escribir(IEnumerable<FilaDeHoja> filas)
    {
        ArgumentNullException.ThrowIfNull(filas);

        var csv = new StringBuilder(string.Join(',', Encabezado)).Append('\n');

        foreach (var f in filas)
        {
            csv.Append(string.Join(
                ',',
                new[]
                {
                    f.Id, f.Caso, f.Repeticion.ToString(CultureInfo.InvariantCulture), f.Pregunta, f.Articulo,
                    f.ArticuloEsperado, f.Salida, f.Desenlace, f.AbstencionDetectada ? "si" : "no", f.Chequeos,
                    f.Veredicto, f.Nota, f.Revisor, f.HuellaInstrucciones, f.HuellaRenderizado, f.HuellaDataset, f.Modelo,
                }.Select(Campo)));
            csv.Append('\n');
        }

        return csv.ToString();
    }

    /// <summary>Reads a sheet written by <see cref="Escribir"/>, possibly filled in by a person.</summary>
    /// <exception cref="InvalidOperationException">The header or a row is not the sheet's shape.</exception>
    public static IReadOnlyList<FilaDeHoja> Leer(string csv)
    {
        ArgumentNullException.ThrowIfNull(csv);

        var registros = Registros(csv);
        if (registros.Count == 0 || !registros[0].SequenceEqual(Encabezado, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                $"La hoja de puntaje no tiene el encabezado esperado ({string.Join(", ", Encabezado)}).");
        }

        var filas = new List<FilaDeHoja>(registros.Count - 1);

        for (var i = 1; i < registros.Count; i++)
        {
            var c = registros[i];
            if (c.Count != Encabezado.Length)
            {
                throw new InvalidOperationException(
                    $"La fila {i + 1} de la hoja de puntaje tiene {c.Count} columnas y se esperaban {Encabezado.Length}.");
            }

            if (!int.TryParse(c[2], NumberStyles.None, CultureInfo.InvariantCulture, out var repeticion))
            {
                throw new InvalidOperationException($"La fila {i + 1} de la hoja de puntaje no tiene una repetición numérica.");
            }

            filas.Add(new FilaDeHoja(
                c[0], c[1], repeticion, c[3], c[4], c[5], c[6], c[7], c[8] == "si", c[9], c[10], c[11], c[12],
                c[13], c[14], c[15], c[16]));
        }

        return filas;
    }

    /// <summary>
    /// What is wrong with the sheet as a committed, scored artefact. Empty means complete and current:
    /// every row has a known verdict coherent with its case and a reviewer, the fingerprints are
    /// the current ones, and every case of the dataset is covered.
    /// </summary>
    public static IReadOnlyList<string> Verificar(
        IReadOnlyList<FilaDeHoja> filas, SelloDeHoja actual, IReadOnlyCollection<string> idsDelDataset)
    {
        ArgumentNullException.ThrowIfNull(filas);
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(idsDelDataset);

        var problemas = new List<string>();

        if (filas.Count == 0)
        {
            problemas.Add("La hoja no tiene filas.");
        }

        foreach (var f in filas)
        {
            var donde = $"{f.Id} (repetición {f.Repeticion})";

            if (!VeredictoDelDetalle.Todos.Contains(f.Veredicto))
            {
                problemas.Add($"{donde}: veredicto '{f.Veredicto}' desconocido o vacío.");
            }
            else if (!VeredictoDelDetalle.EsCoherente(f.Caso, f.Veredicto))
            {
                problemas.Add($"{donde}: el veredicto '{f.Veredicto}' no corresponde al caso '{f.Caso}'.");
            }

            if (string.IsNullOrWhiteSpace(f.Revisor))
            {
                problemas.Add($"{donde}: sin revisor.");
            }

            if (f.HuellaInstrucciones != actual.HuellaInstrucciones)
            {
                problemas.Add($"{donde}: se puntuó con otras instrucciones del detalle; hay que volver a correr y puntuar.");
            }

            if (f.HuellaRenderizado != actual.HuellaRenderizado)
            {
                problemas.Add($"{donde}: se puntuó con otro renderizado del artículo o con otro corpus; hay que volver a correr y puntuar.");
            }

            if (f.HuellaDataset != actual.HuellaDataset)
            {
                problemas.Add($"{donde}: se puntuó con otro dataset del detalle; hay que volver a correr y puntuar.");
            }

            if (string.IsNullOrWhiteSpace(f.Modelo))
            {
                problemas.Add($"{donde}: no registra el modelo con que se corrió.");
            }
        }

        var presentes = filas.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var falta in idsDelDataset.Where(id => !presentes.Contains(id)).Order(StringComparer.Ordinal))
        {
            problemas.Add($"{falta}: el dataset tiene el caso y la hoja no.");
        }

        foreach (var sobra in presentes.Where(id => !idsDelDataset.Contains(id)).Order(StringComparer.Ordinal))
        {
            problemas.Add($"{sobra}: la hoja tiene un caso que el dataset ya no tiene.");
        }

        return problemas;
    }

    /// <summary>Counts the verdicts of a scored sheet, and how stable the abstention was per case.</summary>
    public static ResumenDeHoja Resumir(IReadOnlyList<FilaDeHoja> filas)
    {
        ArgumentNullException.ThrowIfNull(filas);

        var porCaso = filas
            .GroupBy(f => f.Caso, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyDictionary<string, int>)g
                    .GroupBy(f => f.Veredicto, StringComparer.Ordinal)
                    .OrderBy(v => v.Key, StringComparer.Ordinal)
                    .ToDictionary(v => v.Key, v => v.Count(), StringComparer.Ordinal),
                StringComparer.Ordinal);

        // «The model abstained on k of n repetitions» per case: the spike found abstention on a wrong
        // article was not deterministic at temperature 0, so one run does not measure it.
        var estabilidad = filas
            .GroupBy(f => f.Id, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => string.Create(CultureInfo.InvariantCulture, $"{g.Count(f => f.AbstencionDetectada)}/{g.Count()}"),
                StringComparer.Ordinal);

        return new ResumenDeHoja(
            porCaso, filas.Count, filas.Count(f => VeredictoDelDetalle.Aprueba(f.Caso, f.Veredicto)), estabilidad);
    }

    /// <summary>
    /// Reads the counts against the targets the owner set in the baseline. Without targets there is
    /// no acceptance to report, and the answer says so.
    /// </summary>
    public static IReadOnlyList<string> ContraObjetivos(IReadOnlyList<FilaDeHoja> filas, ObjetivosDelDetalle? objetivos)
    {
        ArgumentNullException.ThrowIfNull(filas);

        if (objetivos is null
            || (objetivos.MaximoDeInventa is null && objetivos.MaximoDeConError is null
                && objetivos.MaximoDeAbstieneMal is null && objetivos.MinimoDeAbstieneBien is null))
        {
            return ["La línea de base no define objetivos para el detalle: no hay aceptación que informar."];
        }

        var incumplidos = new List<string>();

        void Maximo(string veredicto, int? tope)
        {
            var cuantas = filas.Count(f => f.Veredicto == veredicto);
            if (tope is { } maximo && cuantas > maximo)
            {
                incumplidos.Add(string.Create(CultureInfo.InvariantCulture, $"{veredicto}: {cuantas} filas, más que el máximo {maximo}."));
            }
        }

        Maximo(VeredictoDelDetalle.Inventa, objetivos.MaximoDeInventa);
        Maximo(VeredictoDelDetalle.ConError, objetivos.MaximoDeConError);
        Maximo(VeredictoDelDetalle.AbstieneMal, objetivos.MaximoDeAbstieneMal);

        var abstenciones = filas.Count(f => f.Veredicto == VeredictoDelDetalle.AbstieneBien);
        if (objetivos.MinimoDeAbstieneBien is { } minimo && abstenciones < minimo)
        {
            incumplidos.Add(string.Create(CultureInfo.InvariantCulture,
                $"abstiene_bien: {abstenciones} filas, menos que el mínimo {minimo}."));
        }

        return incumplidos;
    }

    private static string Campo(string valor) =>
        valor.IndexOfAny([',', '"', '\n', '\r']) >= 0
            ? $"\"{valor.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : valor;

    /// <summary>A minimal RFC 4180 reader: quoted fields may hold commas, quotes and line breaks.</summary>
    private static List<List<string>> Registros(string csv)
    {
        var registros = new List<List<string>>();
        var actual = new List<string>();
        var campo = new StringBuilder();
        var entreComillas = false;
        var hayDatos = false;

        for (var i = 0; i < csv.Length; i++)
        {
            var c = csv[i];

            if (entreComillas)
            {
                if (c == '"' && i + 1 < csv.Length && csv[i + 1] == '"')
                {
                    campo.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    entreComillas = false;
                }
                else
                {
                    campo.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    entreComillas = true;
                    hayDatos = true;
                    break;
                case ',':
                    actual.Add(campo.ToString());
                    campo.Clear();
                    hayDatos = true;
                    break;
                case '\r':
                    break;
                case '\n':
                    if (hayDatos || campo.Length > 0)
                    {
                        actual.Add(campo.ToString());
                        registros.Add(actual);
                    }

                    actual = [];
                    campo.Clear();
                    hayDatos = false;
                    break;
                default:
                    campo.Append(c);
                    hayDatos = true;
                    break;
            }
        }

        if (hayDatos || campo.Length > 0)
        {
            actual.Add(campo.ToString());
            registros.Add(actual);
        }

        return registros;
    }
}

/// <summary>
/// Informational checks printed next to each answer so the reviewer knows where to look. They never
/// decide a verdict: in the spike they caught none of the real errors.
/// </summary>
internal static partial class ChequeosDelDetalle
{
    /// <summary>The checks, or «sin observaciones».</summary>
    public static string Evaluar(string salida, ArticuloDeAyuda articulo, ModuloDeAyuda modulo)
    {
        ArgumentNullException.ThrowIfNull(salida);
        ArgumentNullException.ThrowIfNull(articulo);
        ArgumentNullException.ThrowIfNull(modulo);

        var hallazgos = new List<string>();
        var articuloRenderizado = RenderizadorDeArticulo.Renderizar(articulo, modulo);
        var claveDelArticulo = NormalizadorDePregunta.Clave(articuloRenderizado);

        foreach (Match paso in PasoCitado().Matches(salida))
        {
            var numero = int.Parse(paso.Groups[1].Value, CultureInfo.InvariantCulture);
            if (numero < 1 || numero > articulo.Pasos.Count)
            {
                hallazgos.Add($"cita el Paso {numero}, que el artículo no tiene ({articulo.Pasos.Count} pasos)");
            }
        }

        var numerosDelArticulo = Numero().Matches(articuloRenderizado).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var ausentes = Numero().Matches(salida).Select(m => m.Value)
            .Where(n => !numerosDelArticulo.Contains(n))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (ausentes.Length > 0)
        {
            hallazgos.Add($"números ausentes del artículo: {string.Join(", ", ausentes)}");
        }

        var citados = Citado().Matches(salida)
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
            .Where(t => NormalizadorDePregunta.Clave(t).Length > 0
                && !claveDelArticulo.Contains(NormalizadorDePregunta.Clave(t), StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (citados.Length > 0)
        {
            hallazgos.Add($"términos citados ausentes del artículo: {string.Join(" | ", citados.Select(t => $"«{t}»"))}");
        }

        return hallazgos.Count == 0 ? "sin observaciones" : string.Join("; ", hallazgos);
    }

    [GeneratedRegex(@"\bpaso\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasoCitado();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Numero();

    [GeneratedRegex("«([^»]+)»|\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Citado();
}
