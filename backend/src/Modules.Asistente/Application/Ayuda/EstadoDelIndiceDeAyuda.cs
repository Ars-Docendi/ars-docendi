namespace Modules.Asistente.Application;

/// <summary>Why the help index cannot be used right now. <see cref="Ninguno"/> means it can.</summary>
internal enum MotivoDeIndisponibilidad
{
    /// <summary>Nothing prevents the help lane from running.</summary>
    Ninguno,

    /// <summary>The indexer has not finished its first attempt.</summary>
    Iniciando,

    /// <summary>No embedding runtime URL is configured.</summary>
    SinRuntime,

    /// <summary>The runtime did not answer, or answered an error.</summary>
    RuntimeInalcanzable,

    /// <summary>The runtime serves a model other than the configured one.</summary>
    ModeloDistinto,

    /// <summary>The runtime reports a model revision other than the pinned one.</summary>
    RevisionDistinta,

    /// <summary>The runtime returns vectors of another dimension than the configured one.</summary>
    DimensionDistinta,

    /// <summary>The help tables do not exist (the vector extension is not installed).</summary>
    SinEsquema,

    /// <summary>A generation is being built, or another process is building it.</summary>
    Construyendo,

    /// <summary>A database failure interrupted the attempt.</summary>
    Base,

    /// <summary>The index is ready but the calibration file has no entry for it.</summary>
    SinCalibracion,

    /// <summary>An embedded resource (snapshot or calibration) cannot be parsed.</summary>
    RecursoInvalido,
}

/// <summary>An immutable reading of the help index state.</summary>
/// <param name="IndiceListo">A complete generation of the active model and chunk rule is stored.</param>
/// <param name="Generacion">The active generation, when the index is ready.</param>
/// <param name="Modelo">The model that produced the active generation.</param>
/// <param name="Dimension">The dimension of the active generation's vectors.</param>
/// <param name="HuellaDelCorpus">SHA-256 of the snapshot the generation was built from.</param>
/// <param name="ReglaDeFragmentos">The chunk rule version of the generation.</param>
/// <param name="Fragmentos">How many fragments the active generation holds.</param>
/// <param name="Calibracion">The calibration entry for this model, dimension and rule, if any.</param>
/// <param name="MotivoDelIndice">Why the index is not ready (ignored once it is).</param>
internal sealed record InstantaneaDelIndiceDeAyuda(
    bool IndiceListo,
    Guid? Generacion,
    string? Modelo,
    int? Dimension,
    string? HuellaDelCorpus,
    int? ReglaDeFragmentos,
    int Fragmentos,
    EntradaDeCalibracionDeAyuda? Calibracion,
    MotivoDeIndisponibilidad MotivoDelIndice)
{
    /// <summary>The help lane may run: a complete index and a calibration to apply.</summary>
    public bool Disponible => IndiceListo && Calibracion is not null;

    /// <summary>Why the lane is skipped, or <see cref="MotivoDeIndisponibilidad.Ninguno"/>.</summary>
    public MotivoDeIndisponibilidad Motivo =>
        !IndiceListo ? MotivoDelIndice
        : Calibracion is null ? MotivoDeIndisponibilidad.SinCalibracion
        : MotivoDeIndisponibilidad.Ninguno;

    /// <summary>The state before the first attempt.</summary>
    public static InstantaneaDelIndiceDeAyuda Inicial { get; } = new(
        false, null, null, null, null, null, 0, null, MotivoDeIndisponibilidad.Iniciando);
}

/// <summary>
/// What the help index looks like right now, published by the indexer and read per turn. A
/// singleton: it is state of the process. Reading never blocks and never touches the database.
/// </summary>
internal sealed class EstadoDelIndiceDeAyuda
{
    private InstantaneaDelIndiceDeAyuda _actual = InstantaneaDelIndiceDeAyuda.Inicial;
    private TaskCompletionSource _cambio = NuevoAviso();

    /// <summary>The current reading.</summary>
    public InstantaneaDelIndiceDeAyuda Actual => Volatile.Read(ref _actual);

    /// <summary>Shortcut for <c>Actual.Disponible</c>.</summary>
    public bool Disponible => Actual.Disponible;

    /// <summary>Replaces the reading and wakes whoever waits for a change.</summary>
    public void Publicar(InstantaneaDelIndiceDeAyuda nueva)
    {
        ArgumentNullException.ThrowIfNull(nueva);

        Volatile.Write(ref _actual, nueva);
        Interlocked.Exchange(ref _cambio, NuevoAviso()).TrySetResult();
    }

    /// <summary>Waits until the reading satisfies the condition (used by tests and diagnostics).</summary>
    public async Task<InstantaneaDelIndiceDeAyuda> EsperarAsync(
        Func<InstantaneaDelIndiceDeAyuda, bool> condicion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(condicion);

        while (true)
        {
            // The notice is read BEFORE the state: a publication in between completes this very
            // notice, so no change can be missed.
            var aviso = Volatile.Read(ref _cambio).Task;
            var actual = Actual;
            if (condicion(actual))
            {
                return actual;
            }

            await aviso.WaitAsync(ct);
        }
    }

    private static TaskCompletionSource NuevoAviso() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
