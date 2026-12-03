namespace Modules.Asistente.Application;

/// <summary>Why an embedding could not be produced.</summary>
internal enum MotivoDeFalloDeEmbeddings
{
    SinRuntime,

    Runtime,

    /// <summary>The runtime did not answer within the configured timeout.</summary>
    Timeout,

    /// <summary>The breaker is open after consecutive failures: no call was made.</summary>
    Breaker,

    Dimension,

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
internal sealed record InfoDelRuntimeDeEmbeddings(string? IdDelModelo, string? RevisionDelModelo);

/// <summary>Turns text into vectors.</summary>
internal interface IGeneradorDeEmbeddings
{
    /// <summary>Embeds one question (per turn: short timeout, circuit breaker).</summary>
    Task<float[]> GenerarConsultaAsync(string texto, CancellationToken ct);

    /// <summary>Embeds passages in input order (indexer: long timeout, no breaker).</summary>
    Task<IReadOnlyList<float[]>> GenerarPasajesAsync(IReadOnlyList<string> textos, CancellationToken ct);

    /// <summary>Reads the model identifier and, when pinned, the revision the runtime serves.</summary>
    Task<InfoDelRuntimeDeEmbeddings> ConsultarInfoAsync(CancellationToken ct);
}
