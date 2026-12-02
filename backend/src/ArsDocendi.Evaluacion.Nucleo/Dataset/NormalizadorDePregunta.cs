using System.Globalization;
using System.Text;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Dataset;

/// <summary>
/// The comparison key of a question: lower case, no accents, punctuation reduced to single spaces.
/// Two questions that differ only in case, accents, signs or spacing are the same question for the
/// disjointness checks of the help datasets.
/// </summary>
public static class NormalizadorDePregunta
{
    /// <summary>The key of <paramref name="pregunta"/>.</summary>
    public static string Clave(string pregunta)
    {
        ArgumentNullException.ThrowIfNull(pregunta);

        var descompuesta = pregunta.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var texto = new StringBuilder(descompuesta.Length);
        var separador = false;

        foreach (var caracter in descompuesta)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(caracter) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(caracter))
            {
                if (separador && texto.Length > 0)
                {
                    texto.Append(' ');
                }

                separador = false;
                texto.Append(caracter);
            }
            else
            {
                separador = true;
            }
        }

        return texto.ToString();
    }
}

/// <summary>
/// Whether an actor holding a set of permissions may see an article. It mirrors the retrieval
/// query's predicate (a module permission and an article permission, each satisfied by holding any
/// one of them, an empty list meaning no restriction): the dataset loader uses it to check that a
/// permission item really targets a hidden article, and that a positive item's article is visible.
/// The SQL predicate stays the authority; the run itself measures what the lane does.
/// </summary>
internal static class VisibilidadDeAyuda
{
    /// <summary>Whether the article is visible with these permissions.</summary>
    public static bool EsVisible(
        ArticuloDeAyuda articulo, ModuloDeAyuda modulo, IReadOnlyCollection<string> permisos)
    {
        ArgumentNullException.ThrowIfNull(articulo);
        ArgumentNullException.ThrowIfNull(modulo);
        ArgumentNullException.ThrowIfNull(permisos);

        return Satisface(modulo.Permisos, permisos) && Satisface(articulo.Permisos, permisos);
    }

    /// <summary>Every permission code that restricts any module or article of the snapshot.</summary>
    public static IReadOnlySet<string> Universo(SnapshotDeAyuda snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Modulos.SelectMany(m => m.Permisos)
            .Concat(snapshot.Articulos.SelectMany(a => a.Permisos))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static bool Satisface(IReadOnlyList<string> exigidos, IReadOnlyCollection<string> tenidos) =>
        exigidos.Count == 0 || exigidos.Any(tenidos.Contains);
}
