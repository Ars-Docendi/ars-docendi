using System.Net;
using System.Text;
using System.Text.Json;
using ArsDocendi.IntegrationTests.Infraestructura;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Asistente;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;

namespace ArsDocendi.IntegrationTests.Asistente;

/// <summary>
/// A runtime that is slow, down or wrong never yields a vector and never yields an empty result
/// that could read as «no article matches»: the adapter throws, and the lane is skipped (spec
/// asistente-degradacion «Sin modelo, los carriles deterministas siguen resolviendo»).
/// </summary>
public sealed class GeneradorDeEmbeddingsHttpTests
{
    private const int Dimension = 4;

    [Fact]
    public async Task A_timeout_skips_the_lane_and_never_produces_a_vector()
    {
        var ct = TestContext.Current.CancellationToken;
        // The runtime never answers: only the client timeout ends the call.
        using var transporte = new TransporteDeEmbeddings(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var generador = Crear(transporte, o => o.TimeoutDeEmbeddingMs = 50);

        var falla = await Assert.ThrowsAsync<FalloDeEmbeddingsException>(
            () => generador.GenerarConsultaAsync("¿cómo hago una solicitud?", ct));

        Assert.Equal(MotivoDeFalloDeEmbeddings.Timeout, falla.Motivo);
    }

    [Fact]
    public async Task A_wrong_dimension_skips_the_lane_and_never_produces_a_vector()
    {
        var ct = TestContext.Current.CancellationToken;
        using var transporte = new TransporteDeEmbeddings(Responder(new[] { 0.1f, 0.2f, 0.3f }));
        var generador = Crear(transporte);

        var consulta = await Assert.ThrowsAsync<FalloDeEmbeddingsException>(
            () => generador.GenerarConsultaAsync("pregunta", ct));
        var pasajes = await Assert.ThrowsAsync<FalloDeEmbeddingsException>(
            () => generador.GenerarPasajesAsync(["pasaje"], ct));

        Assert.Equal(MotivoDeFalloDeEmbeddings.Dimension, consulta.Motivo);
        Assert.Equal(MotivoDeFalloDeEmbeddings.Dimension, pasajes.Motivo);
    }

    [Fact]
    public async Task A_dead_runtime_opens_the_breaker_so_later_turns_do_not_pay_a_timeout()
    {
        var ct = TestContext.Current.CancellationToken;
        var reloj = new RelojFijo(DateTimeOffset.Parse("2026-12-02T10:00:00Z"));
        using var transporte = new TransporteDeEmbeddings((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var generador = Crear(transporte, reloj: reloj);

        for (var i = 0; i < GeneradorDeEmbeddingsHttp.FallosParaAbrirElBreaker; i++)
        {
            var falla = await Assert.ThrowsAsync<FalloDeEmbeddingsException>(
                () => generador.GenerarConsultaAsync("pregunta", ct));
            Assert.Equal(MotivoDeFalloDeEmbeddings.Runtime, falla.Motivo);
        }

        var llamadas = transporte.Llamadas;

        // Open: skipped without touching the runtime.
        var abierto = await Assert.ThrowsAsync<FalloDeEmbeddingsException>(
            () => generador.GenerarConsultaAsync("pregunta", ct));
        Assert.Equal(MotivoDeFalloDeEmbeddings.Breaker, abierto.Motivo);
        Assert.Equal(llamadas, transporte.Llamadas);

        // The indexer path is not stopped by it: it has its own retry policy.
        await Assert.ThrowsAsync<FalloDeEmbeddingsException>(
            () => generador.GenerarPasajesAsync(["pasaje"], ct));
        Assert.Equal(llamadas + 1, transporte.Llamadas);

        // After the wait it tries again.
        reloj.Avanzar(GeneradorDeEmbeddingsHttp.EsperaDelBreaker + TimeSpan.FromSeconds(1));
        var tras = await Assert.ThrowsAsync<FalloDeEmbeddingsException>(
            () => generador.GenerarConsultaAsync("pregunta", ct));
        Assert.Equal(MotivoDeFalloDeEmbeddings.Runtime, tras.Motivo);
    }

    [Fact]
    public async Task The_prefix_travels_with_the_text_and_the_vector_comes_back_normalised()
    {
        var ct = TestContext.Current.CancellationToken;
        // The runtime answers a vector of norm 5; cosine similarity downstream assumes norm 1.
        using var transporte = new TransporteDeEmbeddings(Responder(new[] { 3f, 4f, 0f, 0f }));
        var generador = Crear(transporte, o =>
        {
            o.PrefijoDeConsulta = "query: ";
            o.PrefijoDePasaje = "passage: ";
        });

        var consulta = await generador.GenerarConsultaAsync("pregunta", ct);
        await generador.GenerarPasajesAsync(["pasaje"], ct);

        Assert.Equal(1.0, Math.Sqrt(consulta.Sum(c => (double)c * c)), 5);
        Assert.Equal(0.6f, consulta[0], 5);
        Assert.Contains("\"query: pregunta\"", transporte.Cuerpos[0], StringComparison.Ordinal);
        Assert.Contains("\"passage: pasaje\"", transporte.Cuerpos[1], StringComparison.Ordinal);
    }

    private static GeneradorDeEmbeddingsHttp Crear(
        TransporteDeEmbeddings transporte, Action<OpcionesDeAyuda>? ajustar = null, TimeProvider? reloj = null)
    {
        var ayuda = new OpcionesDeAyuda
        {
            UrlDeEmbeddings = "http://embeddings.prueba",
            ModeloDeEmbeddings = "modelo-de-prueba",
            DimensionDeEmbeddings = Dimension,
        };
        ajustar?.Invoke(ayuda);

        return new GeneradorDeEmbeddingsHttp(
            new FabricaDeClientes(transporte),
            Options.Create(new OpcionesAsistente { Ayuda = ayuda }),
            reloj ?? TimeProvider.System,
            NullLogger<GeneradorDeEmbeddingsHttp>.Instance);
    }

    /// <summary>Answers every embeddings request with the same vector per input.</summary>
    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Responder(float[] vector) =>
        async (pedido, token) =>
        {
            var cuerpo = await pedido.Content!.ReadAsStringAsync(token);
            var entradas = JsonDocument.Parse(cuerpo).RootElement.GetProperty("input").GetArrayLength();
            var datos = Enumerable.Range(0, entradas).Select(i => new { index = i, embedding = vector });

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { data = datos, model = "modelo-de-prueba" }),
                    Encoding.UTF8,
                    "application/json"),
            };
        };

    private sealed class TransporteDeEmbeddings(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        private readonly List<string> _cuerpos = [];
        private readonly Lock _candado = new();

        public int Llamadas
        {
            get
            {
                lock (_candado)
                {
                    return _cuerpos.Count;
                }
            }
        }

        public IReadOnlyList<string> Cuerpos
        {
            get
            {
                lock (_candado)
                {
                    return [.. _cuerpos];
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var cuerpo = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (_candado)
            {
                _cuerpos.Add(cuerpo);
            }

            return await responder(request, cancellationToken);
        }
    }

    private sealed class FabricaDeClientes(HttpMessageHandler manejador) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(manejador, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
