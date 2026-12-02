namespace Modules.Asistente.Application;

/// <summary>
/// The two embedded resources the help lane works from, loaded on first use and shared by the
/// indexer and the lane: the article snapshot and the calibration list. Loading is lazy so that a
/// malformed resource never stops the host from starting (the indexer reports it and the lane is
/// skipped); <c>--validar-recursos</c> catches it before a deploy.
/// </summary>
internal sealed class FuentesDeAyuda
{
    private readonly Lazy<SnapshotDeAyuda> _snapshot;
    private readonly Lazy<CalibracionDeAyuda> _calibracion;
    private readonly Lazy<Indices> _indices;

    public FuentesDeAyuda(Func<SnapshotDeAyuda> snapshot, Func<CalibracionDeAyuda> calibracion)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(calibracion);

        _snapshot = new Lazy<SnapshotDeAyuda>(snapshot);
        _calibracion = new Lazy<CalibracionDeAyuda>(calibracion);
        _indices = new Lazy<Indices>(() => new Indices(Snapshot));
    }

    public FuentesDeAyuda(SnapshotDeAyuda snapshot, CalibracionDeAyuda calibracion)
        : this(() => snapshot, () => calibracion)
    {
    }

    /// <summary>The article snapshot. Throws <see cref="InvalidOperationException"/> when malformed.</summary>
    public SnapshotDeAyuda Snapshot => _snapshot.Value;

    /// <summary>The calibration list. Throws <see cref="InvalidOperationException"/> when malformed.</summary>
    public CalibracionDeAyuda Calibracion => _calibracion.Value;

    /// <summary>Every fragment of the snapshot under the current chunk rule.</summary>
    public IReadOnlyList<FragmentoDeAyuda> Fragmentos => _indices.Value.Fragmentos;

    /// <summary>The fragment with this id, or null.</summary>
    public FragmentoDeAyuda? Fragmento(string id) =>
        _indices.Value.PorId.GetValueOrDefault(id);

    /// <summary>The article with this public reference <c>modulo/articulo</c>, or null.</summary>
    public ArticuloDeAyuda? Articulo(string referencia) =>
        _indices.Value.Articulos.GetValueOrDefault(referencia);

    /// <summary>The module with this slug, or null.</summary>
    public ModuloDeAyuda? Modulo(string slug) =>
        _indices.Value.Modulos.GetValueOrDefault(slug);

    private sealed class Indices
    {
        public Indices(SnapshotDeAyuda snapshot)
        {
            Fragmentos = ReglaDeFragmentos.Construir(snapshot);
            PorId = Fragmentos.ToDictionary(f => f.Id, StringComparer.Ordinal);
            Articulos = snapshot.Articulos.ToDictionary(a => a.Referencia, StringComparer.Ordinal);
            Modulos = snapshot.Modulos.ToDictionary(m => m.Slug, StringComparer.Ordinal);
        }

        public IReadOnlyList<FragmentoDeAyuda> Fragmentos { get; }

        public Dictionary<string, FragmentoDeAyuda> PorId { get; }

        public Dictionary<string, ArticuloDeAyuda> Articulos { get; }

        public Dictionary<string, ModuloDeAyuda> Modulos { get; }
    }
}
