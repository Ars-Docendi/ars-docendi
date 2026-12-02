using System.Text;

namespace Modules.Asistente.Application;

/// <summary>
/// The user-visible text of a help list: a fixed frame around the first candidate's verbatim text
/// and the titles of the others (design D6). No model writes any of it.
/// </summary>
internal static class TextoDeAyuda
{
    /// <summary>The anchor of the frequently asked questions section of an article.</summary>
    public const string AnclaDePreguntas = "preguntas-frecuentes";

    /// <summary>The text of the first candidate, copied from its best fragment, by fragment type.</summary>
    public static string Literal(ArticuloDeAyuda articulo, FragmentoDeAyuda fragmento)
    {
        ArgumentNullException.ThrowIfNull(articulo);
        ArgumentNullException.ThrowIfNull(fragmento);

        switch (fragmento.Tipo)
        {
            case TipoDeFragmento.Paso when fragmento.Posicion is > 0 && fragmento.Posicion <= articulo.Pasos.Count:
                var paso = articulo.Pasos[fragmento.Posicion - 1];
                var nota = paso.Nota is null
                    ? string.Empty
                    : paso.Nota.Titulo is { Length: > 0 } titulo ? $"{titulo}: {paso.Nota.Cuerpo}" : paso.Nota.Cuerpo;

                return Unir($"{fragmento.Posicion}. {paso.Titulo}", paso.Cuerpo, nota);

            case TipoDeFragmento.Pregunta when fragmento.Posicion is > 0 && fragmento.Posicion <= articulo.Preguntas.Count:
                var pregunta = articulo.Preguntas[fragmento.Posicion - 1];
                return Unir(pregunta.Pregunta, pregunta.Respuesta);

            case TipoDeFragmento.Despues when articulo.Despues is { } despues:
                return Unir(
                    despues.Titulo,
                    despues.Cuerpo,
                    string.Join("\n", despues.Vinetas.Select(v => $"- {v.Termino}: {v.Descripcion}")));

            default:
                // The whole article (and the fallback when a fragment cannot be located): its numbered
                // step titles, or the summary when it has none.
                return articulo.Pasos.Count == 0
                    ? articulo.Resumen
                    : string.Join("\n", articulo.Pasos.Select((p, i) => $"{i + 1}. {p.Titulo}"));
        }
    }

    /// <summary>The deep-link anchor of the fragment, or null for the article and «after» fragments.</summary>
    public static string? Ancla(ArticuloDeAyuda articulo, FragmentoDeAyuda fragmento)
    {
        ArgumentNullException.ThrowIfNull(articulo);
        ArgumentNullException.ThrowIfNull(fragmento);

        return fragmento.Tipo switch
        {
            TipoDeFragmento.Paso when fragmento.Posicion is > 0 && fragmento.Posicion <= articulo.Pasos.Count =>
                articulo.Pasos[fragmento.Posicion - 1].Ancla,
            TipoDeFragmento.Pregunta => AnclaDePreguntas,
            _ => null,
        };
    }

    /// <summary>The answer text: the frame, the first candidate's literal text and the others' titles.</summary>
    public static string Respuesta(string literalDelPrimero, IReadOnlyList<ArticuloDeAyudaServido> articulos)
    {
        ArgumentNullException.ThrowIfNull(literalDelPrimero);
        ArgumentNullException.ThrowIfNull(articulos);

        var texto = new StringBuilder();
        texto.Append(articulos.Count == 1
            ? "Encontré un artículo del Centro de ayuda que puede servirte."
            : $"Encontré {articulos.Count} artículos del Centro de ayuda que pueden servirte.");

        var primero = articulos[0];
        texto.Append($"\n\n«{primero.Titulo}» — {primero.Modulo}\n{literalDelPrimero}");

        if (articulos.Count > 1)
        {
            texto.Append("\n\nTambién podrían servirte:");
            foreach (var otro in articulos.Skip(1))
            {
                texto.Append($"\n- «{otro.Titulo}» — {otro.Modulo}");
            }
        }

        return texto.ToString();
    }

    private static string Unir(params string[] partes) =>
        string.Join("\n", partes.Where(parte => parte.Length > 0));
}
