using System.Text;

namespace Modules.Asistente.Application;

/// <summary>
/// The user-visible text of a help list: a fixed frame around the first candidate's verbatim text
/// (design D6).
/// </summary>
internal static class TextoDeAyuda
{
    /// <summary>The anchor of the frequently asked questions section of an article.</summary>
    public const string AnclaDePreguntas = "preguntas-frecuentes";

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
                return articulo.Pasos.Count == 0
                    ? articulo.Resumen
                    : string.Join("\n", articulo.Pasos.Select((p, i) => $"{i + 1}. {p.Titulo}"));
        }
    }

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

        return texto.ToString();
    }

    private static string Unir(params string[] partes) =>
        string.Join("\n", partes.Where(parte => parte.Length > 0));
}
