namespace Modules.Asistente.Application;

/// <summary>What the user asked the help list to do (the request field <c>ayuda</c>).</summary>
public enum TipoDeAccionDeAyuda
{
    /// <summary>Expand one listed article with model-written prose.</summary>
    MasDetalle,

    /// <summary>None of the listed articles helps: end the list.</summary>
    NingunoMeSirve,
}

/// <summary>A help action sent by the client. <see cref="Articulo"/> is <c>modulo/articulo</c> for «Más detalle».</summary>
public sealed record AccionDeAyuda(TipoDeAccionDeAyuda Accion, string? Articulo = null);

/// <summary>How a help turn ended, as the client sees it (the response field <c>ayuda.resultado</c>).</summary>
public enum ResultadoDeAyuda
{
    /// <summary>One to three candidate articles were listed.</summary>
    Articulos,

    /// <summary>No visible article reached the floor.</summary>
    SinArticulo,

    /// <summary>The user ended the list with «Ninguno me sirve».</summary>
    Descartada,

    /// <summary>A model-written detail of one article.</summary>
    Detalle,

    /// <summary>The chosen article does not answer the question.</summary>
    DetalleSinRespuesta,

    /// <summary>The detail request cannot be served (not listed here, expired thread or no longer visible).</summary>
    DetalleNoDisponible,
}

/// <summary>
/// A listed article. <see cref="Id"/> is <c>modulo/articulo</c>, <see cref="Modulo"/> the module's
/// display title and <see cref="Ancla"/> the deep-link anchor of the best fragment, if any.
/// <see cref="FragmentoId"/> stays on the server.
/// </summary>
public sealed record ArticuloDeAyudaServido(string Id, string Titulo, string Modulo, string? Ancla, string FragmentoId);

/// <summary>
/// The help part of a turn result. Present on every help turn and null on every other one. The
/// verbatim text of a list travels in <see cref="ResultadoDelTurno.Respuesta"/>; the separate
/// <see cref="TextoDelArticulo"/> is for the detail response (group «Más detalle»).
/// </summary>
/// <param name="PreguntaParaElRegistro">
/// What the analytic row stores instead of the button label. Never serialised.
/// </param>
public sealed record AyudaDelTurno(
    ResultadoDeAyuda Resultado,
    IReadOnlyList<ArticuloDeAyudaServido> Articulos,
    string? TextoDelArticulo = null,
    bool EnlaceAlCentro = false,
    string? PreguntaParaElRegistro = null);

/// <summary>The list the thread served, which «Ninguno me sirve» and «Más detalle» refer to.</summary>
public sealed record ListaDeAyudaServida(string Pregunta, IReadOnlyList<ArticuloDeAyudaServido> Articulos);

/// <summary>One article that reached the floor: its best fragment and that fragment's score.</summary>
internal sealed record CandidatoDeAyuda(
    string ModuloSlug, string ArticuloSlug, string FragmentoId, TipoDeFragmento Tipo, double Puntaje);

/// <summary>Everything the retrieval query needs.</summary>
internal sealed record BusquedaDeAyuda(
    float[] Consulta,
    IReadOnlyList<string> Permisos,
    string Modelo,
    int Dimension,
    double Piso,
    int Tope);

/// <summary>The retrieval query failed (database error or statement timeout). The lane is skipped.</summary>
internal sealed class FalloDeBusquedaDeAyudaException(string mensaje, Exception? causa = null)
    : Exception(mensaje, causa);

/// <summary>Runs the permission-filtered similarity query of the help lane.</summary>
internal interface IConsultasDeAyuda
{
    /// <summary>
    /// Best fragment of each visible article of the active generation, at or above the floor, best
    /// first, at most <see cref="BusquedaDeAyuda.Tope"/>. Throws <see cref="FalloDeBusquedaDeAyudaException"/>.
    /// </summary>
    Task<IReadOnlyList<CandidatoDeAyuda>> BuscarAsync(BusquedaDeAyuda busqueda, CancellationToken ct);

    /// <summary>
    /// Whether the article has at least one fragment in the active generation that these permissions
    /// may see: the same predicate the retrieval query applies, so the two cannot disagree. Throws
    /// <see cref="FalloDeBusquedaDeAyudaException"/>.
    /// </summary>
    Task<bool> EsVisibleAsync(
        string moduloSlug, string articuloSlug, IReadOnlyList<string> permisos, CancellationToken ct);
}
