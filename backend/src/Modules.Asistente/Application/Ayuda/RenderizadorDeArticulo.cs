namespace Modules.Asistente.Application;

/// <summary>
/// Renders one Help Center article as the plain text the «Más detalle» call is grounded on (design
/// D9). Deterministic and never a raw structure: the first spike harness serialised notes as
/// dictionaries and one answer degraded because of it. The note type is not rendered.
/// </summary>
internal static class RenderizadorDeArticulo
{
    /// <summary>The article as plain text with <c>\n</c> line endings, trimmed.</summary>
    public static string Renderizar(ArticuloDeAyuda articulo, ModuloDeAyuda modulo)
    {
        ArgumentNullException.ThrowIfNull(articulo);
        ArgumentNullException.ThrowIfNull(modulo);

        var lineas = new List<string>
        {
            $"Título: {articulo.Titulo}",
            $"Módulo: {modulo.Titulo}",
            $"Resumen: {articulo.Resumen}",
            string.Empty,
            articulo.Introduccion,
            string.Empty,
        };

        for (var i = 0; i < articulo.Pasos.Count; i++)
        {
            var paso = articulo.Pasos[i];
            lineas.Add($"Paso {i + 1}: {paso.Titulo}");
            lineas.Add(paso.Cuerpo);

            if (paso.Nota is { } nota)
            {
                lineas.Add(nota.Titulo is { Length: > 0 } titulo
                    ? $"Nota: {titulo}. {nota.Cuerpo}"
                    : $"Nota: {nota.Cuerpo}");
            }

            lineas.Add(string.Empty);
        }

        if (articulo.Despues is { } despues)
        {
            lineas.Add(despues.Titulo);
            lineas.Add(despues.Cuerpo);
            lineas.AddRange(despues.Vinetas.Select(v => $"- {v.Termino}: {v.Descripcion}"));
            lineas.Add(string.Empty);
        }

        if (articulo.Preguntas.Count > 0)
        {
            lineas.Add("Preguntas frecuentes:");
            foreach (var pregunta in articulo.Preguntas)
            {
                lineas.Add($"P: {pregunta.Pregunta}");
                lineas.Add($"R: {pregunta.Respuesta}");
            }
        }

        return string.Join('\n', lineas).Trim();
    }
}
