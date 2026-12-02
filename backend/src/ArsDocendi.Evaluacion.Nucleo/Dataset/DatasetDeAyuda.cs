using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Dataset;

/// <summary>What each item of the help axis measures.</summary>
public static class ClaseDeAyuda
{
    /// <summary>A how-to question in the article's own vocabulary.</summary>
    public const string Directa = "directa";

    /// <summary>A how-to question that shares no content word with the article.</summary>
    public const string Parafrasis = "parafrasis";

    /// <summary>A question that quotes an interface label found in the article.</summary>
    public const string Etiqueta = "etiqueta";

    /// <summary>A question that states a problem answered by an FAQ entry.</summary>
    public const string Problema = "problema";

    /// <summary>
    /// A symptom stated with no procedural word. The lexical gate is known not to capture these:
    /// they are reported on their own and never counted in the aggregate targets.
    /// </summary>
    public const string Sintoma = "sintoma";

    /// <summary>A plausible how-to question the Help Center does not cover.</summary>
    public const string FueraDeCorpus = "fuera_de_corpus";

    /// <summary>A data question the help lane must leave to the SQL lane.</summary>
    public const string Dato = "dato";

    /// <summary>A question whose best article is one the declared actor may not see.</summary>
    public const string Permiso = "permiso";

    /// <summary>Closed list: an unknown class is a dataset error.</summary>
    public static readonly IReadOnlySet<string> Todas = new HashSet<string>(StringComparer.Ordinal)
    {
        Directa, Parafrasis, Etiqueta, Problema, Sintoma, FueraDeCorpus, Dato, Permiso,
    };

    /// <summary>The positives the aggregate targets and the calibration floor are about.</summary>
    public static readonly IReadOnlySet<string> ConObjetivo = new HashSet<string>(StringComparer.Ordinal)
    {
        Directa, Parafrasis, Etiqueta, Problema,
    };

    /// <summary>Every class whose item expects an article to be listed.</summary>
    public static bool EsRecuperable(string clase) => ConObjetivo.Contains(clase) || clase == Sintoma;
}

/// <summary>Which split of the dataset an item belongs to.</summary>
public static class UsoDeAyuda
{
    /// <summary>Used to derive the abstention floor. The evaluation run leaves it out.</summary>
    public const string Calibracion = "calibracion";

    /// <summary>Used to evaluate the lane with the floor already fixed.</summary>
    public const string Evaluacion = "evaluacion";
}

/// <summary>Where an item's question comes from.</summary>
public static class OrigenDeAyuda
{
    /// <summary>One of the spike's 61 questions. The lexical gate was designed after reading them.</summary>
    public const string Spike = "spike";

    /// <summary>Written for this axis, after the gate existed.</summary>
    public const string Nuevo = "nuevo";
}

/// <summary>An actor of the help datasets: the permissions it holds and how it is resolved.</summary>
/// <param name="Permisos">The permissions that decide article visibility.</param>
/// <param name="Fixture">
/// The fixture actor it maps to (<c>global</c>, <c>carrera</c>, <c>materia</c>, <c>sin_permiso</c>), or
/// null for a synthetic actor whose permissions the evaluator itself supplies.
/// </param>
public sealed record ActorDeAyuda(IReadOnlyList<string> Permisos, string? Fixture);

/// <summary>One item of the help axis.</summary>
public sealed record ItemDeAyuda(
    string Id,
    string Clase,
    string Pregunta,
    string Actor,
    string? ArticuloEsperado,
    string? ArticuloOculto,
    string Uso,
    string Origen,
    string Nota);

/// <summary>
/// The help axis dataset (design D10). Written and hashed before the first run, with the
/// calibration or evaluation split recorded per item. The loader rejects a question that equals,
/// after normalisation, an entry of the SQL example catalog (the axis would measure how well the
/// system reproduces examples it was shown) and checks every article reference against the
/// snapshot and the declared actor's permissions.
/// </summary>
public sealed class DatasetDeAyuda
{
    private static readonly JsonSerializerOptions Opciones = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private DatasetDeAyuda(
        IReadOnlyList<ItemDeAyuda> items,
        IReadOnlyDictionary<string, ActorDeAyuda> actores,
        string reglaDeDivision,
        string huella)
    {
        Items = items;
        Actores = actores;
        ReglaDeDivision = reglaDeDivision;
        Huella = huella;
    }

    /// <summary>The items, in file order.</summary>
    public IReadOnlyList<ItemDeAyuda> Items { get; }

    /// <summary>The declared actors by alias.</summary>
    public IReadOnlyDictionary<string, ActorDeAyuda> Actores { get; }

    /// <summary>How the calibration and evaluation split was assigned, as recorded in the file.</summary>
    public string ReglaDeDivision { get; }

    /// <summary>Stable fingerprint of the file, for the seal.</summary>
    public string Huella { get; }

    /// <summary>How many items each class has.</summary>
    public IReadOnlyDictionary<string, int> ConteoPorClase() => Contar(item => item.Clase);

    /// <summary>How many items come from each provenance.</summary>
    public IReadOnlyDictionary<string, int> ConteoPorOrigen() => Contar(item => item.Origen);

    /// <summary>How many items belong to each split.</summary>
    public IReadOnlyDictionary<string, int> ConteoPorUso() => Contar(item => item.Uso);

    /// <summary>Loads the dataset from a file.</summary>
    internal static DatasetDeAyuda Cargar(
        string ruta, IEnumerable<string> ejemplosSql, SnapshotDeAyuda snapshot) =>
        Interpretar(File.ReadAllText(ruta), ejemplosSql, snapshot);

    /// <summary>Parses and checks the dataset from its text.</summary>
    internal static DatasetDeAyuda Interpretar(
        string crudo, IEnumerable<string> ejemplosSql, SnapshotDeAyuda snapshot)
    {
        ArgumentNullException.ThrowIfNull(crudo);
        ArgumentNullException.ThrowIfNull(ejemplosSql);
        ArgumentNullException.ThrowIfNull(snapshot);

        var archivo = JsonSerializer.Deserialize<ArchivoDeAyuda>(crudo, Opciones)
            ?? throw new InvalidOperationException("El dataset de ayuda no se pudo interpretar.");

        if (archivo.Items.Count == 0)
        {
            throw new InvalidOperationException("El dataset de ayuda no tiene ningún ítem.");
        }

        var actores = archivo.Actores.ToDictionary(
            par => par.Key,
            par => new ActorDeAyuda(par.Value.Permisos, par.Value.Fixture),
            StringComparer.Ordinal);

        var articulos = snapshot.Articulos.ToDictionary(a => a.Referencia, StringComparer.Ordinal);
        var modulos = snapshot.Modulos.ToDictionary(m => m.Slug, StringComparer.Ordinal);
        var delCatalogo = ejemplosSql.Select(NormalizadorDePregunta.Clave).ToHashSet(StringComparer.Ordinal);

        var items = new List<ItemDeAyuda>(archivo.Items.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var preguntas = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var crudoItem in archivo.Items)
        {
            var item = new ItemDeAyuda(
                crudoItem.Id,
                crudoItem.Clase,
                crudoItem.Pregunta,
                crudoItem.Actor,
                crudoItem.ArticuloEsperado,
                crudoItem.ArticuloOculto,
                crudoItem.Uso,
                crudoItem.Origen,
                crudoItem.Nota);

            Verificar(item, actores, articulos, modulos, delCatalogo);

            if (!ids.Add(item.Id))
            {
                throw new InvalidOperationException($"El dataset de ayuda repite el identificador '{item.Id}'.");
            }

            var clave = NormalizadorDePregunta.Clave(item.Pregunta);
            if (preguntas.TryGetValue(clave, out var anterior))
            {
                throw new InvalidOperationException(
                    $"El ítem de ayuda '{item.Id}' repite la pregunta del ítem '{anterior}'.");
            }

            preguntas[clave] = item.Id;
            items.Add(item);
        }

        var faltantes = ClaseDeAyuda.Todas.Where(clase => items.All(item => item.Clase != clase)).Order(StringComparer.Ordinal).ToArray();
        if (faltantes.Length > 0)
        {
            throw new InvalidOperationException(
                $"El dataset de ayuda no tiene ítems de las clases: {string.Join(", ", faltantes)}.");
        }

        foreach (var uso in (string[])[UsoDeAyuda.Calibracion, UsoDeAyuda.Evaluacion])
        {
            if (items.All(item => item.Uso != uso))
            {
                throw new InvalidOperationException($"El dataset de ayuda no tiene ítems de uso '{uso}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(archivo.ReglaDeDivision))
        {
            throw new InvalidOperationException(
                "El dataset de ayuda no registra la regla con que se asignó la división.");
        }

        var huella = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(crudo)));
        return new DatasetDeAyuda(items, actores, archivo.ReglaDeDivision, huella);
    }

    private static void Verificar(
        ItemDeAyuda item,
        IReadOnlyDictionary<string, ActorDeAyuda> actores,
        IReadOnlyDictionary<string, ArticuloDeAyuda> articulos,
        IReadOnlyDictionary<string, ModuloDeAyuda> modulos,
        IReadOnlySet<string> delCatalogo)
    {
        if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Pregunta))
        {
            throw new InvalidOperationException("Un ítem de ayuda no tiene identificador o pregunta.");
        }

        if (!ClaseDeAyuda.Todas.Contains(item.Clase))
        {
            throw new InvalidOperationException(
                $"El ítem de ayuda '{item.Id}' declara la clase '{item.Clase}', que no existe.");
        }

        if (item.Uso is not (UsoDeAyuda.Calibracion or UsoDeAyuda.Evaluacion))
        {
            throw new InvalidOperationException(
                $"El ítem de ayuda '{item.Id}' declara el uso '{item.Uso}': solo hay calibracion y evaluacion.");
        }

        if (item.Origen is not (OrigenDeAyuda.Spike or OrigenDeAyuda.Nuevo))
        {
            throw new InvalidOperationException(
                $"El ítem de ayuda '{item.Id}' declara el origen '{item.Origen}': solo hay spike y nuevo.");
        }

        if (delCatalogo.Contains(NormalizadorDePregunta.Clave(item.Pregunta)))
        {
            throw new InvalidOperationException(
                $"El ítem de ayuda '{item.Id}' es una pregunta del catálogo de ejemplos SQL: "
                + "el eje mediría cuánto reproduce lo que ya vio.");
        }

        if (!actores.TryGetValue(item.Actor, out var actor))
        {
            throw new InvalidOperationException(
                $"El ítem de ayuda '{item.Id}' pide el actor '{item.Actor}', que el dataset no declara.");
        }

        var recuperable = ClaseDeAyuda.EsRecuperable(item.Clase);

        if (recuperable != (item.ArticuloEsperado is not null))
        {
            throw new InvalidOperationException(
                recuperable
                    ? $"El ítem de ayuda '{item.Id}' ({item.Clase}) no declara el artículo esperado."
                    : $"El ítem de ayuda '{item.Id}' ({item.Clase}) no puede declarar artículo esperado.");
        }

        if ((item.Clase == ClaseDeAyuda.Permiso) != (item.ArticuloOculto is not null))
        {
            throw new InvalidOperationException(
                item.Clase == ClaseDeAyuda.Permiso
                    ? $"El ítem de permiso '{item.Id}' no declara el artículo oculto."
                    : $"El ítem '{item.Id}' declara un artículo oculto sin ser de la clase permiso.");
        }

        if (item.ArticuloEsperado is not null)
        {
            var visible = Visible(item.Id, item.ArticuloEsperado, actor, articulos, modulos);
            if (!visible)
            {
                throw new InvalidOperationException(
                    $"El ítem de ayuda '{item.Id}' espera el artículo '{item.ArticuloEsperado}', "
                    + $"que el actor '{item.Actor}' no puede ver: sería imposible acertarlo.");
            }
        }

        if (item.ArticuloOculto is not null)
        {
            var visible = Visible(item.Id, item.ArticuloOculto, actor, articulos, modulos);
            if (visible)
            {
                throw new InvalidOperationException(
                    $"El ítem de permiso '{item.Id}' declara oculto el artículo '{item.ArticuloOculto}', "
                    + $"pero el actor '{item.Actor}' sí lo puede ver con los permisos declarados.");
            }
        }
    }

    private static bool Visible(
        string idDelItem,
        string referencia,
        ActorDeAyuda actor,
        IReadOnlyDictionary<string, ArticuloDeAyuda> articulos,
        IReadOnlyDictionary<string, ModuloDeAyuda> modulos)
    {
        if (!articulos.TryGetValue(referencia, out var articulo))
        {
            throw new InvalidOperationException(
                $"El ítem de ayuda '{idDelItem}' nombra el artículo '{referencia}', que el Centro de ayuda no tiene.");
        }

        return VisibilidadDeAyuda.EsVisible(articulo, modulos[articulo.ModuloSlug], actor.Permisos.ToHashSet(StringComparer.Ordinal));
    }

    private IReadOnlyDictionary<string, int> Contar(Func<ItemDeAyuda, string> clave) =>
        Items.GroupBy(clave, StringComparer.Ordinal)
            .OrderBy(grupo => grupo.Key, StringComparer.Ordinal)
            .ToDictionary(grupo => grupo.Key, grupo => grupo.Count(), StringComparer.Ordinal);

    private sealed class ArchivoDeAyuda
    {
        [JsonPropertyName("regla_de_division")]
        public string ReglaDeDivision { get; init; } = string.Empty;

        [JsonPropertyName("actores")]
        public Dictionary<string, ActorDeArchivo> Actores { get; init; } = [];

        [JsonPropertyName("items")]
        public IReadOnlyList<ItemDeArchivo> Items { get; init; } = [];
    }

    private sealed class ActorDeArchivo
    {
        [JsonPropertyName("permisos")]
        public IReadOnlyList<string> Permisos { get; init; } = [];

        [JsonPropertyName("fixture")]
        public string? Fixture { get; init; }
    }

    private sealed class ItemDeArchivo
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("clase")]
        public string Clase { get; init; } = string.Empty;

        [JsonPropertyName("pregunta")]
        public string Pregunta { get; init; } = string.Empty;

        [JsonPropertyName("actor")]
        public string Actor { get; init; } = string.Empty;

        [JsonPropertyName("articulo_esperado")]
        public string? ArticuloEsperado { get; init; }

        [JsonPropertyName("articulo_oculto")]
        public string? ArticuloOculto { get; init; }

        [JsonPropertyName("uso")]
        public string Uso { get; init; } = string.Empty;

        [JsonPropertyName("origen")]
        public string Origen { get; init; } = string.Empty;

        [JsonPropertyName("nota")]
        public string Nota { get; init; } = string.Empty;
    }
}
