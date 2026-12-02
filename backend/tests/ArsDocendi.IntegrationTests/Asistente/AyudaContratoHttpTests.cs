using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ArsDocendi.IntegrationTests.Infraestructura;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Asistente;
using Modules.Asistente.Api;
using Modules.Asistente.Application;

namespace ArsDocendi.IntegrationTests.Asistente;

/// <summary>
/// The wire contract of the help lane through the real host: the response carries a dedicated
/// <c>ayuda</c> part with no retrieval internals, offers are derived from <c>resultado</c> (no
/// boolean fields) and the malformed requests are refused before anything is charged.
/// </summary>
public sealed class AyudaContratoHttpTests(PostgresFixture postgres)
    : AsistenteHttpBase(postgres, "asistente_ayuda_contrato", sembrada: true)
{
    private static readonly Guid Secretaria = Guid.Parse("a0000000-0000-4000-8000-000000000004");

    [Fact]
    public async Task A_list_a_miss_and_the_exit_have_the_documented_shape_and_no_retrieval_internals()
    {
        var ct = TestContext.Current.CancellationToken;
        var ayuda = new AyudaDePrueba();
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f), (4, 0.9f));
        var fuera = ayuda.Pregunta("cómo hago para encontrar la opción beta", (AyudaDePrueba.EjeSinArticulo, 1.0f));

        using var host = await CrearHostConAyudaAsync(ayuda);
        using var cliente = host.CreateClient();
        Autenticar(cliente, Secretaria, "secretaria");

        var lista = await ConsultarAsync(cliente, new ConsultaDelAsistente(pregunta, null));
        Assert.Equal(HttpStatusCode.OK, lista.Estado);
        var cuerpo = lista.Cuerpo;

        Assert.Equal("respondida", cuerpo.GetProperty("estado").GetString());
        Assert.Equal(0, cuerpo.GetProperty("metricas").GetProperty("llamadasAlModelo").GetInt32());
        Assert.Equal("ayuda", cuerpo.GetProperty("metricas").GetProperty("categoria").GetString());
        Assert.NotEqual(JsonValueKind.Null, cuerpo.GetProperty("claveDeRetroalimentacion").ValueKind);
        Assert.Equal(0, cuerpo.GetProperty("opciones").GetArrayLength());

        var bloque = cuerpo.GetProperty("ayuda");
        Assert.Equal("articulos", bloque.GetProperty("resultado").GetString());
        Assert.Equal(
            ["general/abierto", "general/otro-abierto"],
            bloque.GetProperty("articulos").EnumerateArray().Select(a => a.GetProperty("id").GetString()));
        Assert.Equal("General", bloque.GetProperty("articulos")[0].GetProperty("modulo").GetString());
        // All fragments of the article tie on this question and the tie breaks on the fragment id, so the
        // best one is the whole-article fragment, which has no anchor.
        Assert.Equal(JsonValueKind.Null, bloque.GetProperty("articulos")[0].GetProperty("ancla").ValueKind);
        Assert.False(bloque.GetProperty("enlaceAlCentro").GetBoolean());
        Assert.Equal(JsonValueKind.Null, bloque.GetProperty("textoDelArticulo").ValueKind);

        // The part has exactly these fields: no score, vector, permission or unlisted candidate, and
        // no boolean that says an offer is available.
        Assert.Equal(
            ["articulos", "enlaceAlCentro", "resultado", "textoDelArticulo"],
            bloque.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["ancla", "id", "modulo", "titulo"],
            bloque.GetProperty("articulos")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));

        var miss = await ConsultarAsync(cliente, new ConsultaDelAsistente(fuera, null));
        Assert.Equal("no_contestable", miss.Cuerpo.GetProperty("estado").GetString());
        Assert.Equal("No encontré un artículo de ayuda sobre eso", miss.Cuerpo.GetProperty("respuesta").GetString());
        Assert.Equal(JsonValueKind.Null, miss.Cuerpo.GetProperty("claveDeRetroalimentacion").ValueKind);
        Assert.Equal("sin_articulo", miss.Cuerpo.GetProperty("ayuda").GetProperty("resultado").GetString());
        Assert.True(miss.Cuerpo.GetProperty("ayuda").GetProperty("enlaceAlCentro").GetBoolean());
        Assert.Equal(0, miss.Cuerpo.GetProperty("ayuda").GetProperty("articulos").GetArrayLength());

        // The exit with nothing held in the thread (as after it expired) is the fixed answer. With a held
        // question it re-asks it as data, which the lane tests pin; here no provider is scripted.
        var salida = await ConsultarAsync(cliente, new ConsultaDelAsistente(
            "Ninguno me sirve", null, Ayuda: new AccionDeAyudaDto("ninguno_me_sirve")));
        Assert.Equal("descartada", salida.Cuerpo.GetProperty("ayuda").GetProperty("resultado").GetString());
        Assert.True(salida.Cuerpo.GetProperty("ayuda").GetProperty("enlaceAlCentro").GetBoolean());
        Assert.Equal("No encontré un artículo de ayuda sobre eso", salida.Cuerpo.GetProperty("respuesta").GetString());

        // Every other turn has no help part at all.
        var saludo = await ConsultarAsync(cliente, new ConsultaDelAsistente("hola", null));
        Assert.Equal(JsonValueKind.Null, saludo.Cuerpo.GetProperty("ayuda").ValueKind);
    }

    [Theory]
    [InlineData("desconocida", null, null, false)]
    [InlineData("mas_detalle", null, null, false)]
    [InlineData("mas_detalle", "sin-barra", null, false)]
    [InlineData("mas_detalle", "General/Abierto", null, false)]
    [InlineData("ninguno_me_sirve", "general/abierto", null, false)]
    [InlineData("ninguno_me_sirve", null, "reemplaza", false)]
    [InlineData("ninguno_me_sirve", null, null, true)]
    public async Task A_malformed_help_action_is_a_400_before_anything_is_charged_or_written(
        string accion, string? articulo, string? reemplaza, bool conReferencia)
    {
        var ayuda = new AyudaDePrueba();
        using var host = await CrearHostConAyudaAsync(ayuda);
        using var cliente = host.CreateClient();
        Autenticar(cliente, Secretaria, "secretaria");

        var referencias = conReferencia ? new[] { new ReferenciaDto("materia", Guid.NewGuid()) } : null;
        var respuesta = await ConsultarAsync(cliente, new ConsultaDelAsistente(
            "Ninguno me sirve", null, reemplaza, referencias, new AccionDeAyudaDto(accion, articulo)));

        Assert.Equal(HttpStatusCode.BadRequest, respuesta.Estado);
        Assert.Equal(0, ayuda.Generador.Consultas);

        // Nothing was charged or written: the daily quota counts operational rows, and neither the
        // registries nor the history hold a row for the refused request.
        await using var conexion = await AbrirConexionAsync();
        foreach (var tabla in (string[])["registro_operativo", "registro_analitico", "hilo_historico", "turno_historico"])
        {
            await using var contar = new Npgsql.NpgsqlCommand($"SELECT count(*) FROM asistente.{tabla}", conexion);
            Assert.Equal(0L, await contar.ExecuteScalarAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task A_more_detail_request_for_an_article_never_listed_in_the_thread_answers_the_miss_text()
    {
        var ayuda = new AyudaDePrueba();
        using var host = await CrearHostConAyudaAsync(ayuda);
        using var cliente = host.CreateClient();
        Autenticar(cliente, Secretaria, "secretaria");

        var respuesta = await ConsultarAsync(cliente, new ConsultaDelAsistente(
            "Más detalle: Open article", null, Ayuda: new AccionDeAyudaDto("mas_detalle", "general/abierto")));

        Assert.Equal(HttpStatusCode.OK, respuesta.Estado);
        Assert.Equal("detalle_no_disponible", respuesta.Cuerpo.GetProperty("ayuda").GetProperty("resultado").GetString());
        Assert.Equal("No encontré un artículo de ayuda sobre eso", respuesta.Cuerpo.GetProperty("respuesta").GetString());
        Assert.Equal(0, respuesta.Cuerpo.GetProperty("metricas").GetProperty("llamadasAlModelo").GetInt32());
    }

    // ---------------------------------------------------------------------------------- support

    private async Task<Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>> CrearHostConAyudaAsync(
        AyudaDePrueba ayuda)
    {
        var host = CrearHostAsistente(configurar: builder =>
        {
            builder.UseSetting($"{OpcionesAsistente.Seccion}:{OpcionesDeAyuda.Seccion}:UrlDeEmbeddings", "http://127.0.0.1:1");
            builder.UseSetting($"{OpcionesAsistente.Seccion}:{OpcionesDeAyuda.Seccion}:ModeloDeEmbeddings", AyudaDePrueba.Modelo);
            builder.UseSetting($"{OpcionesAsistente.Seccion}:{OpcionesDeAyuda.Seccion}:RevisionDelModelo", "revision-de-prueba");
            builder.UseSetting(
                $"{OpcionesAsistente.Seccion}:{OpcionesDeAyuda.Seccion}:DimensionDeEmbeddings",
                AyudaDePrueba.Dimension.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.ConfigureTestServices(servicios =>
            {
                servicios.AddSingleton<IGeneradorDeEmbeddings>(ayuda.Generador);
                servicios.AddSingleton(ayuda.Fuentes);
            });
        });

        // The hosted indexer builds the index in the background: wait until the lane can run.
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limite.CancelAfter(TimeSpan.FromSeconds(60));
        await host.Services.GetRequiredService<EstadoDelIndiceDeAyuda>().EsperarAsync(s => s.Disponible, limite.Token);

        return host;
    }

    private static async Task<(HttpStatusCode Estado, JsonElement Cuerpo)> ConsultarAsync(
        HttpClient cliente, ConsultaDelAsistente consulta)
    {
        var ct = TestContext.Current.CancellationToken;
        using var pedido = new HttpRequestMessage(HttpMethod.Post, "/api/asistente/consultas")
        {
            Content = JsonContent.Create(consulta),
        };
        pedido.Headers.TryAddWithoutValidation(AsistenteController.CabeceraDeIdempotencia, Guid.NewGuid().ToString());

        using var respuesta = await cliente.SendAsync(pedido, ct);
        var texto = await respuesta.Content.ReadAsStringAsync(ct);

        return (respuesta.StatusCode, JsonDocument.Parse(texto).RootElement.Clone());
    }
}
