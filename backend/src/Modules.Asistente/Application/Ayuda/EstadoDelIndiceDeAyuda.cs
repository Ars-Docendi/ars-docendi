namespace Modules.Asistente.Application;

/// <summary>Why the help index cannot be used right now. <see cref="Ninguno"/> means it can.</summary>
internal enum MotivoDeIndisponibilidad
{
    Ninguno,

    Iniciando,

    SinRuntime,

    RuntimeInalcanzable,

    ModeloDistinto,

    RevisionDistinta,

    DimensionDistinta,

    SinEsquema,

    Construyendo,

    Base,

    SinCalibracion,

    RecursoInvalido,
}

/// <summary>An immutable reading of the help index state.</summary>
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
    public bool Disponible => IndiceListo && Calibracion is not null;

    public MotivoDeIndisponibilidad Motivo =>
        !IndiceListo ? MotivoDelIndice
        : Calibracion is null ? MotivoDeIndisponibilidad.SinCalibracion
        : MotivoDeIndisponibilidad.Ninguno;

    /// <summary>The state before the first attempt.</summary>
    public static InstantaneaDelIndiceDeAyuda Inicial { get; } = new(
        false, null, null, null, null, null, 0, null, MotivoDeIndisponibilidad.Iniciando);
}

/// <summary>What the help index looks like right now, published by the indexer and read per turn.</summary>
internal sealed class EstadoDelIndiceDeAyuda
{
    private InstantaneaDelIndiceDeAyuda _actual = InstantaneaDelIndiceDeAyuda.Inicial;
    private TaskCompletionSource _cambio = NuevoAviso();

    public InstantaneaDelIndiceDeAyuda Actual => Volatile.Read(ref _actual);

    public bool Disponible => Actual.Disponible;

    public void Publicar(InstantaneaDelIndiceDeAyuda nueva)
    {
        ArgumentNullException.ThrowIfNull(nueva);

        Volatile.Write(ref _actual, nueva);
        Interlocked.Exchange(ref _cambio, NuevoAviso()).TrySetResult();
    }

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
