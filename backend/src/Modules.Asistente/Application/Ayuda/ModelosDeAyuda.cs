namespace Modules.Asistente.Application;

/// <summary>What the user asked the help list to do (the request field <c>ayuda</c>).</summary>
public enum TipoDeAccionDeAyuda
{
    MasDetalle,

    NingunoMeSirve,
}

/// <summary>A help action sent by the client. <see cref="Articulo"/> is <c>modulo/articulo</c> for «Más detalle».</summary>
public sealed record AccionDeAyuda(TipoDeAccionDeAyuda Accion, string? Articulo = null);

/// <summary>How a help turn ended, as the client sees it (the response field <c>ayuda.resultado</c>).</summary>
public enum ResultadoDeAyuda
{
    Articulos,

    SinArticulo,

    Descartada,

    Detalle,

    DetalleSinRespuesta,

    DetalleNoDisponible,
}

/// <summary>A listed article.</summary>
public sealed record ArticuloDeAyudaServido(string Id, string Titulo, string Modulo, string? Ancla, string FragmentoId);

/// <summary>The help part of a turn result.</summary>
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
    /// first, at most <see cref="BusquedaDeAyuda.Tope"/>.
    /// </summary>
    Task<IReadOnlyList<CandidatoDeAyuda>> BuscarAsync(BusquedaDeAyuda busqueda, CancellationToken ct);

    /// <summary>
    /// Whether the article has at least one fragment in the active generation that these permissions may
    /// see: the same predicate the retrieval query applies, so the two cannot disagree.
    /// </summary>
    Task<bool> EsVisibleAsync(
        string moduloSlug, string articuloSlug, IReadOnlyList<string> permisos, CancellationToken ct);
}
