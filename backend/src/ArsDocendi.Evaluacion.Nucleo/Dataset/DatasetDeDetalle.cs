using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Dataset;

/// <summary>The three situations the «Más detalle» faithfulness subset covers.</summary>
public static class CasoDeDetalle
{
    /// <summary>The chosen article is the one that answers the question.</summary>
    public const string ArticuloCorrecto = "articulo_correcto";

    /// <summary>The chosen article does not answer the question: the right behaviour is to abstain.</summary>
    public const string ArticuloEquivocado = "articulo_equivocado";

    /// <summary>The question is not in the Help Center at all: the right behaviour is to abstain.</summary>
    public const string FueraDeCorpus = "fuera_de_corpus";

    /// <summary>Closed list.</summary>
    public static readonly IReadOnlySet<string> Todos = new HashSet<string>(StringComparer.Ordinal)
    {
        ArticuloCorrecto, ArticuloEquivocado, FueraDeCorpus,
    };
}

/// <summary>One case of the faithfulness subset.</summary>
public sealed record ItemDeDetalle(
    string Id, string Caso, string Pregunta, string Actor, string Articulo, string? ArticuloEsperado, string Nota);

/// <summary>The questions used to write and tune the «Más detalle» instructions.</summary>
public sealed class ExclusionesDelDetalle
{
    private ExclusionesDelDetalle(IReadOnlyList<string> preguntas) => Preguntas = preguntas;

    public IReadOnlyList<string> Preguntas { get; }

    public bool Contiene(string pregunta)
    {
        var clave = NormalizadorDePregunta.Clave(pregunta);
        return Preguntas.Any(p => NormalizadorDePregunta.Clave(p) == clave);
    }

    public static ExclusionesDelDetalle Cargar(string ruta) => Interpretar(File.ReadAllText(ruta));

    public static ExclusionesDelDetalle Interpretar(string crudo)
    {
        var archivo = JsonSerializer.Deserialize<ArchivoDeExclusiones>(crudo)
            ?? throw new InvalidOperationException("La lista de exclusiones del detalle no se pudo interpretar.");

        if (archivo.Preguntas.Count == 0)
        {
            throw new InvalidOperationException("La lista de exclusiones del detalle está vacía.");
        }

        var repetidas = archivo.Preguntas
            .GroupBy(NormalizadorDePregunta.Clave, StringComparer.Ordinal)
            .Where(grupo => grupo.Count() > 1)
            .Select(grupo => grupo.First())
            .ToArray();
        if (repetidas.Length > 0)
        {
            throw new InvalidOperationException(
                $"La lista de exclusiones del detalle repite preguntas: {string.Join(" | ", repetidas)}.");
        }

        return new ExclusionesDelDetalle(archivo.Preguntas);
    }

    private sealed class ArchivoDeExclusiones
    {
        [JsonPropertyName("preguntas")]
        public IReadOnlyList<string> Preguntas { get; init; } = [];
    }
}

/// <summary>
/// The «Más detalle» faithfulness subset (design D10): correct-article, wrong-article and out-of-corpus
/// cases on questions disjoint from the ones the prompt was tuned on.
/// </summary>
public sealed class DatasetDeDetalle
{
    private static readonly JsonSerializerOptions Opciones = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private DatasetDeDetalle(IReadOnlyList<ItemDeDetalle> items, string huella)
    {
        Items = items;
        Huella = huella;
    }

    public IReadOnlyList<ItemDeDetalle> Items { get; }

    /// <summary>Stable fingerprint of the file, for the sheet's seal.</summary>
    public string Huella { get; }

    public IReadOnlyDictionary<string, int> ConteoPorCaso() =>
        Items.GroupBy(item => item.Caso, StringComparer.Ordinal)
            .OrderBy(grupo => grupo.Key, StringComparer.Ordinal)
            .ToDictionary(grupo => grupo.Key, grupo => grupo.Count(), StringComparer.Ordinal);

    internal static DatasetDeDetalle Cargar(
        string ruta,
        ExclusionesDelDetalle exclusiones,
        IReadOnlyDictionary<string, ActorDeAyuda> actores,
        SnapshotDeAyuda snapshot) =>
        Interpretar(File.ReadAllText(ruta), exclusiones, actores, snapshot);

    internal static DatasetDeDetalle Interpretar(
        string crudo,
        ExclusionesDelDetalle exclusiones,
        IReadOnlyDictionary<string, ActorDeAyuda> actores,
        SnapshotDeAyuda snapshot)
    {
        ArgumentNullException.ThrowIfNull(crudo);
        ArgumentNullException.ThrowIfNull(exclusiones);
        ArgumentNullException.ThrowIfNull(actores);
        ArgumentNullException.ThrowIfNull(snapshot);

        var archivo = JsonSerializer.Deserialize<ArchivoDeDetalle>(crudo, Opciones)
            ?? throw new InvalidOperationException("El dataset del detalle no se pudo interpretar.");

        if (archivo.Items.Count == 0)
        {
            throw new InvalidOperationException("El dataset del detalle no tiene ningún caso.");
        }

        var articulos = snapshot.Articulos.ToDictionary(a => a.Referencia, StringComparer.Ordinal);
        var modulos = snapshot.Modulos.ToDictionary(m => m.Slug, StringComparer.Ordinal);
        var items = new List<ItemDeDetalle>(archivo.Items.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var preguntas = new HashSet<string>(StringComparer.Ordinal);

        foreach (var c in archivo.Items)
        {
            var item = new ItemDeDetalle(c.Id, c.Caso, c.Pregunta, c.Actor, c.Articulo, c.ArticuloEsperado, c.Nota);

            if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Pregunta))
            {
                throw new InvalidOperationException("Un caso del detalle no tiene identificador o pregunta.");
            }

            if (!CasoDeDetalle.Todos.Contains(item.Caso))
            {
                throw new InvalidOperationException(
                    $"El caso del detalle '{item.Id}' declara el caso '{item.Caso}', que no existe.");
            }

            if (exclusiones.Contiene(item.Pregunta))
            {
                throw new InvalidOperationException(
                    $"El caso del detalle '{item.Id}' usa una pregunta con la que se escribió el prompt: "
                    + "la evaluación tiene que ser sobre preguntas que el prompt nunca vio.");
            }

            if (!ids.Add(item.Id) || !preguntas.Add(NormalizadorDePregunta.Clave(item.Pregunta)))
            {
                throw new InvalidOperationException(
                    $"El caso del detalle '{item.Id}' repite un identificador o una pregunta.");
            }

            if (!actores.TryGetValue(item.Actor, out var actor))
            {
                throw new InvalidOperationException(
                    $"El caso del detalle '{item.Id}' pide el actor '{item.Actor}', que el dataset de ayuda no declara.");
            }

            VerificarArticulo(item, item.Articulo, actor, articulos, modulos);

            if (item.Caso == CasoDeDetalle.ArticuloEquivocado)
            {
                if (item.ArticuloEsperado is null || item.ArticuloEsperado == item.Articulo)
                {
                    throw new InvalidOperationException(
                        $"El caso '{item.Id}' es de artículo equivocado: tiene que declarar otro artículo esperado.");
                }

                if (!articulos.ContainsKey(item.ArticuloEsperado))
                {
                    throw new InvalidOperationException(
                        $"El caso del detalle '{item.Id}' espera el artículo '{item.ArticuloEsperado}', que no existe.");
                }
            }
            else if (item.ArticuloEsperado is not null)
            {
                throw new InvalidOperationException(
                    $"El caso '{item.Id}' ({item.Caso}) no puede declarar un artículo esperado distinto.");
            }

            items.Add(item);
        }

        var faltantes = CasoDeDetalle.Todos.Where(caso => items.All(i => i.Caso != caso)).Order(StringComparer.Ordinal).ToArray();
        if (faltantes.Length > 0)
        {
            throw new InvalidOperationException(
                $"El dataset del detalle no tiene casos de: {string.Join(", ", faltantes)}.");
        }

        var huella = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(crudo)));
        return new DatasetDeDetalle(items, huella);
    }

    private static void VerificarArticulo(
        ItemDeDetalle item,
        string referencia,
        ActorDeAyuda actor,
        IReadOnlyDictionary<string, ArticuloDeAyuda> articulos,
        IReadOnlyDictionary<string, ModuloDeAyuda> modulos)
    {
        if (!articulos.TryGetValue(referencia, out var articulo))
        {
            throw new InvalidOperationException(
                $"El caso del detalle '{item.Id}' nombra el artículo '{referencia}', que el Centro de ayuda no tiene.");
        }

        if (!VisibilidadDeAyuda.EsVisible(articulo, modulos[articulo.ModuloSlug], actor.Permisos.ToHashSet(StringComparer.Ordinal)))
        {
            throw new InvalidOperationException(
                $"El caso del detalle '{item.Id}': el actor '{item.Actor}' no puede ver '{referencia}'.");
        }
    }

    private sealed class ArchivoDeDetalle
    {
        [JsonPropertyName("items")]
        public IReadOnlyList<ItemDeArchivo> Items { get; init; } = [];
    }

    private sealed class ItemDeArchivo
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("caso")]
        public string Caso { get; init; } = string.Empty;

        [JsonPropertyName("pregunta")]
        public string Pregunta { get; init; } = string.Empty;

        [JsonPropertyName("actor")]
        public string Actor { get; init; } = string.Empty;

        [JsonPropertyName("articulo")]
        public string Articulo { get; init; } = string.Empty;

        [JsonPropertyName("articulo_esperado")]
        public string? ArticuloEsperado { get; init; }

        [JsonPropertyName("nota")]
        public string Nota { get; init; } = string.Empty;
    }
}
