namespace Modules.Asistente.Application;

/// <summary>The four kinds of fragment the help index stores.</summary>
internal enum TipoDeFragmento
{
    /// <summary>The whole article: summary, introduction and the numbered step titles.</summary>
    Articulo,

    /// <summary>One step.</summary>
    Paso,

    /// <summary>One frequently asked question and its answer.</summary>
    Pregunta,

    /// <summary>The «what next» section.</summary>
    Despues,
}

/// <summary>A piece of an article that gets one embedding. <see cref="Texto"/> is what is embedded.</summary>
internal sealed record FragmentoDeAyuda(
    string Id,
    string ModuloSlug,
    string ArticuloSlug,
    TipoDeFragmento Tipo,
    int Posicion,
    IReadOnlyList<string> PermisosModulo,
    IReadOnlyList<string> PermisosArticulo,
    string Texto)
{
    /// <summary>The value of the <c>tipo</c> column.</summary>
    public string TipoEnBase => Tipo switch
    {
        TipoDeFragmento.Articulo => "articulo",
        TipoDeFragmento.Paso => "paso",
        TipoDeFragmento.Pregunta => "pregunta",
        TipoDeFragmento.Despues => "despues",
        _ => throw new InvalidOperationException($"Tipo de fragmento desconocido: {Tipo}."),
    };
}

/// <summary>
/// Chunk rule v1 (design D6): one fragment for the article, one per step, one per FAQ entry and one
/// for the «after» section. Every fragment is embedded as
/// <c>"{title}\n{keywords joined with ', '}\n{body}"</c>. Changing anything here means bumping
/// <see cref="Version"/>, which re-embeds the whole corpus.
/// </summary>
internal static class ReglaDeFragmentos
{
    /// <summary>The version stored in <c>ayuda_indice.regla_de_fragmentos</c>.</summary>
    public const int Version = 1;

    /// <summary>Builds every fragment of the snapshot, in a stable order.</summary>
    public static IReadOnlyList<FragmentoDeAyuda> Construir(SnapshotDeAyuda snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var permisosDelModulo = snapshot.Modulos.ToDictionary(m => m.Slug, m => m.Permisos, StringComparer.Ordinal);
        var fragmentos = new List<FragmentoDeAyuda>();

        foreach (var articulo in snapshot.Articulos)
        {
            var palabras = string.Join(", ", articulo.PalabrasClave);

            void Agregar(string id, TipoDeFragmento tipo, int posicion, string cuerpo) =>
                fragmentos.Add(new FragmentoDeAyuda(
                    $"{articulo.Referencia}#{id}",
                    articulo.ModuloSlug,
                    articulo.Slug,
                    tipo,
                    posicion,
                    permisosDelModulo[articulo.ModuloSlug],
                    articulo.Permisos,
                    $"{articulo.Titulo}\n{palabras}\n{cuerpo}"));

            var titulosDePasos = string.Join(" ", articulo.Pasos.Select((p, i) => $"{i + 1}. {p.Titulo}"));
            Agregar("articulo", TipoDeFragmento.Articulo, 0,
                string.Join("\n", [articulo.Resumen, articulo.Introduccion, $"Pasos: {titulosDePasos}"]));

            for (var i = 0; i < articulo.Pasos.Count; i++)
            {
                var paso = articulo.Pasos[i];
                var nota = paso.Nota is null
                    ? string.Empty
                    : $"{paso.Nota.Titulo ?? string.Empty} {paso.Nota.Cuerpo}".Trim();

                Agregar(paso.Ancla, TipoDeFragmento.Paso, i + 1,
                    string.Join("\n", new[] { paso.Titulo, paso.Cuerpo, nota }.Where(t => t.Length > 0)));
            }

            for (var i = 0; i < articulo.Preguntas.Count; i++)
            {
                Agregar($"pregunta-{i + 1}", TipoDeFragmento.Pregunta, i + 1,
                    $"{articulo.Preguntas[i].Pregunta}\n{articulo.Preguntas[i].Respuesta}");
            }

            if (articulo.Despues is { } despues)
            {
                var terminos = string.Join(", ", despues.Vinetas.Select(v => v.Termino));
                Agregar("despues", TipoDeFragmento.Despues, 0,
                    string.Join("\n", new[] { despues.Titulo, despues.Cuerpo, terminos }.Where(t => t.Length > 0)));
            }
        }

        return fragmentos;
    }
}

/// <summary>
/// The SQL pieces every reader of the help index shares, so that the readiness check of the
/// indexer and the retrieval query of a later work unit cannot disagree about what is visible.
/// </summary>
internal static class SqlDelIndiceDeAyuda
{
    /// <summary>
    /// A fragment is visible when one of its module's permissions or the article's permissions is
    /// held, an empty list meaning no restriction. <c>@permisos</c> is a <c>text[]</c>.
    /// </summary>
    public const string PredicadoDePermisos =
        "(cardinality(permisos_modulo) = 0 OR permisos_modulo && @permisos) "
        + "AND (cardinality(permisos_articulo) = 0 OR permisos_articulo && @permisos)";

    /// <summary>
    /// The fragments of the active generation that were produced by the active model and dimension,
    /// aliased <c>f</c>. The column is dimensionless, so a query that compares vectors of two
    /// dimensions fails: every similarity query must read from here and add
    /// <c>WHERE f.modelo = @modelo AND f.dimension = @dimension</c>.
    /// </summary>
    public const string FragmentosActivos =
        "asistente.ayuda_fragmento f "
        + "JOIN asistente.ayuda_indice i ON i.unica AND i.generacion = f.generacion "
        + "AND f.modelo = i.modelo AND f.dimension = i.dimension";
}
