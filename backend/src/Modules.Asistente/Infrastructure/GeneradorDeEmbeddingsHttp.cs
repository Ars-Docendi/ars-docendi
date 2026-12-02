using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Asistente.Application;

namespace Modules.Asistente.Infrastructure;

/// <summary>
/// Embeddings from a Text Embeddings Inference runtime (design D2): the OpenAI-compatible
/// <c>/v1/embeddings</c> route for vectors and <c>/info</c> for the model identity. A named
/// client, no retries (same stance as <see cref="TelemetriaDelServidorLocal"/>), the configured
/// prefixes applied, the dimension checked and the vectors normalised here whatever the runtime
/// does.
/// </summary>
/// <remarks>
/// Singleton: the breaker is state of the process. The per-turn query path trips it; the indexer
/// path neither trips it nor is stopped by it, because it has its own retry policy.
/// </remarks>
internal sealed class GeneradorDeEmbeddingsHttp(
    IHttpClientFactory clientes,
    IOptions<OpcionesAsistente> opciones,
    TimeProvider reloj,
    ILogger<GeneradorDeEmbeddingsHttp> log) : IGeneradorDeEmbeddings
{
    /// <summary>Named HTTP client; its own timeout is infinite because each call sets its own.</summary>
    public const string Cliente = "asistente-embeddings";

    /// <summary>Consecutive failures that open the breaker.</summary>
    internal const int FallosParaAbrirElBreaker = 3;

    /// <summary>How long the breaker stays open.</summary>
    internal static readonly TimeSpan EsperaDelBreaker = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Timeout of a passage batch. Indexing is background work on a CPU runtime (about five seconds
    /// per batch of sixteen on the spike hardware), so it cannot use the per-turn timeout.
    /// </summary>
    internal static readonly TimeSpan TimeoutDePasajes = TimeSpan.FromSeconds(120);

    /// <summary>Timeout of the info route.</summary>
    internal static readonly TimeSpan TimeoutDeInfo = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Lock _candado = new();
    private int _fallosSeguidos;
    private DateTimeOffset? _abiertoHasta;

    public async Task<float[]> GenerarConsultaAsync(string texto, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(texto);

        var valores = opciones.Value.Ayuda;

        if (BreakerAbierto())
        {
            throw new FalloDeEmbeddingsException(
                MotivoDeFalloDeEmbeddings.Breaker,
                "El breaker de embeddings está abierto: no se llamó al runtime.");
        }

        try
        {
            var vectores = await EmbeberAsync(
                [valores.PrefijoDeConsulta + texto],
                TimeSpan.FromMilliseconds(valores.TimeoutDeEmbeddingMs),
                ct);
            RegistrarExito();

            return vectores[0];
        }
        catch (FalloDeEmbeddingsException falla)
            when (!ct.IsCancellationRequested && falla.Motivo != MotivoDeFalloDeEmbeddings.SinRuntime)
        {
            RegistrarFallo();
            throw;
        }
    }

    public async Task<IReadOnlyList<float[]>> GenerarPasajesAsync(
        IReadOnlyList<string> textos, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(textos);

        var prefijo = opciones.Value.Ayuda.PrefijoDePasaje;

        return await EmbeberAsync([.. textos.Select(t => prefijo + t)], TimeoutDePasajes, ct);
    }

    public async Task<InfoDelRuntimeDeEmbeddings> ConsultarInfoAsync(CancellationToken ct)
    {
        var url = UrlBase();

        return await LlamarAsync(TimeoutDeInfo, ct, async (http, token) =>
        {
            using var respuesta = await http.GetAsync(new Uri(url, "info"), token);
            ExigirExito(respuesta);

            var info = await respuesta.Content.ReadFromJsonAsync<InfoDeTei>(Json, token)
                ?? throw RespuestaInvalida("La ruta de información vino vacía.");

            return new InfoDelRuntimeDeEmbeddings(
                string.IsNullOrWhiteSpace(info.ModelId) ? null : info.ModelId,
                string.IsNullOrWhiteSpace(info.ModelSha) ? null : info.ModelSha);
        });
    }

    private async Task<IReadOnlyList<float[]>> EmbeberAsync(
        string[] entradas, TimeSpan timeout, CancellationToken ct)
    {
        var valores = opciones.Value.Ayuda;
        var url = UrlBase();

        return await LlamarAsync(timeout, ct, async (http, token) =>
        {
            using var respuesta = await http.PostAsJsonAsync(
                new Uri(url, "v1/embeddings"),
                new PedidoDeEmbeddings(entradas, valores.ModeloDeEmbeddings),
                Json,
                token);
            ExigirExito(respuesta);

            var cuerpo = await respuesta.Content.ReadFromJsonAsync<RespuestaDeEmbeddings>(Json, token);
            if (cuerpo?.Data is not { } datos || datos.Count != entradas.Length)
            {
                throw RespuestaInvalida(
                    $"El runtime devolvió {cuerpo?.Data?.Count ?? 0} vectores para {entradas.Length} textos.");
            }

            var vectores = new float[entradas.Length][];
            foreach (var dato in datos)
            {
                if (dato.Index < 0 || dato.Index >= entradas.Length
                    || vectores[dato.Index] is not null || dato.Embedding is null)
                {
                    throw RespuestaInvalida("Un vector falta, está repetido o no tiene índice válido.");
                }

                vectores[dato.Index] = Normalizar(dato.Embedding, valores.DimensionDeEmbeddings);
            }

            return (IReadOnlyList<float[]>)vectores;
        });
    }

    /// <summary>
    /// One HTTP exchange with its own timeout. Anything that goes wrong becomes a
    /// <see cref="FalloDeEmbeddingsException"/>; a cancellation requested by the caller stays one.
    /// </summary>
    private async Task<T> LlamarAsync<T>(
        TimeSpan timeout, CancellationToken ct, Func<HttpClient, CancellationToken, Task<T>> operacion)
    {
        var reloj_ = Stopwatch.StartNew();
        using var limite = new CancellationTokenSource(timeout);
        using var enlazado = CancellationTokenSource.CreateLinkedTokenSource(ct, limite.Token);

        try
        {
            return await operacion(clientes.CreateClient(Cliente), enlazado.Token);
        }
        catch (FalloDeEmbeddingsException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log.LogInformation(
                "El runtime de embeddings no respondió en {Timeout} ms.", (int)timeout.TotalMilliseconds);
            throw new FalloDeEmbeddingsException(
                MotivoDeFalloDeEmbeddings.Timeout,
                $"El runtime de embeddings no respondió en {(int)timeout.TotalMilliseconds} ms.");
        }
        catch (Exception excepcion) when (excepcion is HttpRequestException or JsonException
            or NotSupportedException or InvalidOperationException)
        {
            log.LogInformation(
                "El runtime de embeddings falló tras {Transcurrido} ms: {Motivo}",
                reloj_.ElapsedMilliseconds,
                excepcion.GetType().Name);
            throw new FalloDeEmbeddingsException(
                excepcion is JsonException ? MotivoDeFalloDeEmbeddings.RespuestaInvalida : MotivoDeFalloDeEmbeddings.Runtime,
                "El runtime de embeddings no se pudo consultar.",
                excepcion);
        }
    }

    private Uri UrlBase()
    {
        var configurada = opciones.Value.Ayuda.UrlDeEmbeddings;
        if (string.IsNullOrWhiteSpace(configurada)
            || !Uri.TryCreate(configurada.TrimEnd('/') + "/", UriKind.Absolute, out var url))
        {
            throw new FalloDeEmbeddingsException(
                MotivoDeFalloDeEmbeddings.SinRuntime, "No hay un runtime de embeddings configurado.");
        }

        return url;
    }

    private static void ExigirExito(HttpResponseMessage respuesta)
    {
        if (!respuesta.IsSuccessStatusCode)
        {
            throw new FalloDeEmbeddingsException(
                MotivoDeFalloDeEmbeddings.Runtime,
                $"El runtime de embeddings respondió {(int)respuesta.StatusCode}.");
        }
    }

    private static FalloDeEmbeddingsException RespuestaInvalida(string mensaje) =>
        new(MotivoDeFalloDeEmbeddings.RespuestaInvalida, mensaje);

    /// <summary>Checks the dimension and scales the vector to unit length.</summary>
    internal static float[] Normalizar(IReadOnlyList<float> crudo, int dimension)
    {
        if (crudo.Count != dimension)
        {
            throw new FalloDeEmbeddingsException(
                MotivoDeFalloDeEmbeddings.Dimension,
                $"El runtime devolvió un vector de {crudo.Count} dimensiones y se esperaban {dimension}.");
        }

        double suma = 0;
        foreach (var componente in crudo)
        {
            if (!float.IsFinite(componente))
            {
                throw RespuestaInvalida("Un vector trae componentes no finitos.");
            }

            suma += (double)componente * componente;
        }

        if (suma == 0)
        {
            throw RespuestaInvalida("Un vector tiene norma cero.");
        }

        var norma = Math.Sqrt(suma);
        var vector = new float[dimension];
        for (var i = 0; i < dimension; i++)
        {
            vector[i] = (float)(crudo[i] / norma);
        }

        return vector;
    }

    private bool BreakerAbierto()
    {
        lock (_candado)
        {
            return _abiertoHasta is { } hasta && reloj.GetUtcNow() < hasta;
        }
    }

    private void RegistrarExito()
    {
        lock (_candado)
        {
            _fallosSeguidos = 0;
            _abiertoHasta = null;
        }
    }

    private void RegistrarFallo()
    {
        bool seAbrio;
        lock (_candado)
        {
            _fallosSeguidos++;
            seAbrio = _fallosSeguidos >= FallosParaAbrirElBreaker;
            if (seAbrio)
            {
                _abiertoHasta = reloj.GetUtcNow() + EsperaDelBreaker;
            }
        }

        if (seAbrio)
        {
            log.LogWarning(
                "Breaker de embeddings abierto {Segundos} s tras {Fallos} fallos seguidos.",
                (int)EsperaDelBreaker.TotalSeconds,
                FallosParaAbrirElBreaker);
        }
    }

    private sealed record PedidoDeEmbeddings(
        [property: JsonPropertyName("input")] string[] Input,
        [property: JsonPropertyName("model")] string Model);

    private sealed record RespuestaDeEmbeddings(
        [property: JsonPropertyName("data")] List<DatoDeEmbedding>? Data);

    private sealed record DatoDeEmbedding(
        [property: JsonPropertyName("index")] int Index,
        [property: JsonPropertyName("embedding")] float[]? Embedding);

    private sealed record InfoDeTei(
        [property: JsonPropertyName("model_id")] string? ModelId,
        [property: JsonPropertyName("model_sha")] string? ModelSha);
}
