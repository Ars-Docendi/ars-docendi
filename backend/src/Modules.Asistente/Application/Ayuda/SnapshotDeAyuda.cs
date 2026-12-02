using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Modules.Asistente.Application;

/// <summary>A Help Center module as exported by the frontend (<c>centro-de-ayuda.json</c>).</summary>
internal sealed record ModuloDeAyuda(string Slug, string Titulo, IReadOnlyList<string> Permisos);

/// <summary>A note attached to a step.</summary>
internal sealed record NotaDeAyuda(string Tipo, string Cuerpo, string? Titulo = null);

/// <summary>One numbered step of an article. <see cref="Ancla"/> is its deep-link anchor.</summary>
internal sealed record PasoDeAyuda(string Ancla, string Titulo, string Cuerpo, NotaDeAyuda? Nota = null);

/// <summary>A term of the «after» section.</summary>
internal sealed record VinetaDeAyuda(string Termino, string Descripcion);

/// <summary>The article's «what next» section.</summary>
internal sealed record DespuesDeAyuda(string Titulo, string Cuerpo, IReadOnlyList<VinetaDeAyuda> Vinetas);

/// <summary>A frequently asked question of an article.</summary>
internal sealed record PreguntaDeAyuda(string Pregunta, string Respuesta);

/// <summary>A Help Center article as exported by the frontend.</summary>
internal sealed record ArticuloDeAyuda(
    string Slug,
    string ModuloSlug,
    string Titulo,
    string Ruta,
    string Resumen,
    string Introduccion,
    IReadOnlyList<string> Permisos,
    IReadOnlyList<string> PalabrasClave,
    IReadOnlyList<PasoDeAyuda> Pasos,
    IReadOnlyList<PreguntaDeAyuda> Preguntas,
    DespuesDeAyuda? Despues = null)
{
    /// <summary>Public reference <c>modulo/articulo</c>, the prefix of every fragment id.</summary>
    public string Referencia => $"{ModuloSlug}/{Slug}";
}

/// <summary>
/// The embedded copy of the Help Center articles. Generated from the TypeScript source by the
/// frontend drift test, never edited by hand.
/// </summary>
internal sealed record SnapshotDeAyuda(
    IReadOnlyList<ModuloDeAyuda> Modulos, IReadOnlyList<ArticuloDeAyuda> Articulos)
{
    private static readonly JsonSerializerOptions Lectura = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>
    /// SHA-256 of the canonical serialisation of the parsed snapshot, so reformatting the file
    /// does not count as a change but any edit of its content does.
    /// </summary>
    public string Huella { get; } = CalcularHuella(Modulos, Articulos);

    /// <summary>Parses and checks the snapshot. Throws with the reason when it is malformed.</summary>
    public static SnapshotDeAyuda Interpretar(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        SnapshotDeAyuda? snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<SnapshotDeAyuda>(json, Lectura);
        }
        catch (JsonException excepcion)
        {
            throw new InvalidOperationException(
                $"El snapshot del Centro de ayuda no se pudo interpretar: {excepcion.Message}", excepcion);
        }

        if (snapshot is null)
        {
            throw new InvalidOperationException("El snapshot del Centro de ayuda está vacío.");
        }

        snapshot.Verificar();
        return snapshot;
    }

    private void Verificar()
    {
        if (Articulos.Count == 0)
        {
            throw new InvalidOperationException("El snapshot del Centro de ayuda no tiene ningún artículo.");
        }

        var modulos = Modulos.Select(m => m.Slug).ToHashSet(StringComparer.Ordinal);
        if (modulos.Count != Modulos.Count)
        {
            throw new InvalidOperationException("El snapshot del Centro de ayuda repite un módulo.");
        }

        var referencias = new HashSet<string>(StringComparer.Ordinal);
        foreach (var articulo in Articulos)
        {
            if (!modulos.Contains(articulo.ModuloSlug))
            {
                throw new InvalidOperationException(
                    $"El artículo '{articulo.Referencia}' nombra un módulo que el snapshot no declara.");
            }

            if (!referencias.Add(articulo.Referencia))
            {
                throw new InvalidOperationException(
                    $"El snapshot del Centro de ayuda repite el artículo '{articulo.Referencia}'.");
            }

            if (articulo.Pasos.Select(p => p.Ancla).Distinct(StringComparer.Ordinal).Count() != articulo.Pasos.Count)
            {
                throw new InvalidOperationException(
                    $"El artículo '{articulo.Referencia}' repite el ancla de un paso.");
            }
        }
    }

    private static string CalcularHuella(
        IReadOnlyList<ModuloDeAyuda> modulos, IReadOnlyList<ArticuloDeAyuda> articulos)
    {
        var canonico = JsonSerializer.Serialize(new { modulos, articulos }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonico)));
    }
}
