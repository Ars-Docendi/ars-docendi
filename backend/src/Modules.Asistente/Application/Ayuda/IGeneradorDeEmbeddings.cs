namespace Modules.Asistente.Application;

/// <summary>
/// Why an embedding could not be produced. Every value means the help lane is skipped, never that
/// the user's question has no answer (spec asistente-degradacion).
/// </summary>
internal enum MotivoDeFalloDeEmbeddings
{
    /// <summary>No runtime URL is configured.</summary>
    SinRuntime,

    /// <summary>The runtime refused the connection, answered an error status or could not be reached.</summary>
    Runtime,

    /// <summary>The runtime did not answer within the configured timeout.</summary>
    Timeout,

    /// <summary>The breaker is open after consecutive failures: no call was made.</summary>
    Breaker,

    /// <summary>A returned vector does not have the configured dimension.</summary>
    Dimension,

    /// <summary>The answer is not the shape the runtime documents (count, missing or null vector).</summary>
    RespuestaInvalida,
}

/// <summary>An embedding that could not be produced. The caller skips the lane and keeps going.</summary>
internal sealed class FalloDeEmbeddingsException(
    MotivoDeFalloDeEmbeddings motivo, string mensaje, Exception? causa = null)
    : Exception(mensaje, causa)
{
    public MotivoDeFalloDeEmbeddings Motivo { get; } = motivo;
}

/// <summary>What the runtime says about itself on its info route.</summary>
/// <param name="IdDelModelo">The model identifier it serves.</param>
/// <param name="RevisionDelModelo">The model revision, or null when it was started without a pinned one.</param>
internal sealed record InfoDelRuntimeDeEmbeddings(string? IdDelModelo, string? RevisionDelModelo);

/// <summary>
/// Turns text into vectors. Vectors come back L2-normalised and with the configured dimension, or
/// the call throws <see cref="FalloDeEmbeddingsException"/>: a wrong vector never reaches a
/// similarity comparison.
/// </summary>
internal interface IGeneradorDeEmbeddings
{
    /// <summary>Embeds one question (per turn: short timeout, circuit breaker).</summary>
    Task<float[]> GenerarConsultaAsync(string texto, CancellationToken ct);

    /// <summary>Embeds passages in input order (indexer: long timeout, no breaker).</summary>
    Task<IReadOnlyList<float[]>> GenerarPasajesAsync(IReadOnlyList<string> textos, CancellationToken ct);

    /// <summary>Reads the model identifier and, when pinned, the revision the runtime serves.</summary>
    Task<InfoDelRuntimeDeEmbeddings> ConsultarInfoAsync(CancellationToken ct);
}
