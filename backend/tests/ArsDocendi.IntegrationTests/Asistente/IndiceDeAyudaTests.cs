using ArsDocendi.IntegrationTests.Infraestructura;
using ArsDocendi.Shared.Persistencia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Asistente;
using Modules.Asistente.Api;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;
using Npgsql;

namespace ArsDocendi.IntegrationTests.Asistente;

/// <summary>
/// The help index keeps itself in step with the snapshot, the model and the chunk rule without
/// ever stopping the application (spec asistente-indice-de-ayuda). Embeddings come from a fake
/// generator, so no model is downloaded and no network is touched.
/// </summary>
public sealed class IndiceDeAyudaTests(PostgresFixture postgres)
    : AsistenteHttpBase(postgres, "asistente_indice_ayuda", sembrada: true)
{
    private const int Dimension = 8;

    private static readonly Guid Secretaria = Guid.Parse("a0000000-0000-4000-8000-000000000004");

    private static readonly TimeSpan Limite = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task A_model_change_re_embeds_the_whole_corpus_and_leaves_no_row_of_the_old_model()
    {
        var anterior = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a");
        await IndexarAsync(anterior, Opciones("modelo-a"));
        var fragmentos = await ContarAsync("SELECT count(*) FROM asistente.ayuda_fragmento WHERE modelo = 'modelo-a'");
        Assert.True(fragmentos > 0);

        // Same dimension on purpose: only the model differs, so nothing but the model tells them apart.
        var nuevo = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-b");
        var estado = await IndexarAsync(nuevo, Opciones("modelo-b"));

        Assert.True(estado.IndiceListo);
        Assert.Equal("modelo-b", estado.Modelo);
        Assert.Equal(0, await ContarAsync("SELECT count(*) FROM asistente.ayuda_fragmento WHERE modelo = 'modelo-a'"));
        Assert.Equal(fragmentos, await ContarAsync("SELECT count(*) FROM asistente.ayuda_fragmento WHERE modelo = 'modelo-b'"));
        Assert.Equal(1, await ContarAsync("SELECT count(DISTINCT generacion) FROM asistente.ayuda_fragmento"));
    }

    [Fact]
    public async Task A_failure_in_the_middle_of_indexing_keeps_the_previous_generation_and_the_indexer_retries()
    {
        var anterior = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a");
        var listo = await IndexarAsync(anterior, Opciones("modelo-a"));
        var fragmentos = await ContarAsync("SELECT count(*) FROM asistente.ayuda_fragmento");

        // The third batch of the new model fails; later ones work.
        var nuevo = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-b") { FallarEnElLote = lote => lote == 3 };
        var reloj = new RelojFijo(DateTimeOffset.Parse("2026-12-02T10:00:00Z"));
        var estado = new EstadoDelIndiceDeAyuda();
        var indexador = Indexador(nuevo, Opciones("modelo-b", lote: 50), estado, reloj);

        await indexador.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var fallida = await estado.EsperarAsync(
                s => s.Motivo == MotivoDeIndisponibilidad.RuntimeInalcanzable, Cancelacion());

            Assert.False(fallida.IndiceListo);

            // Nothing of the new model was written and the previous generation is whole.
            Assert.Equal(0, await ContarAsync("SELECT count(*) FROM asistente.ayuda_fragmento WHERE modelo = 'modelo-b'"));
            Assert.Equal(fragmentos, await ContarAsync(
                "SELECT count(*) FROM asistente.ayuda_fragmento WHERE modelo = 'modelo-a'"));
            Assert.Equal(listo.Generacion, await GeneracionActivaAsync());

            // After the first backoff it tries again and this time converges.
            reloj.Avanzar(IndexadorDeAyuda.Esperas[0]);
            var convergida = await estado.EsperarAsync(s => s.IndiceListo, Cancelacion());

            Assert.Equal("modelo-b", convergida.Modelo);
        }
        finally
        {
            await indexador.StopAsync(CancellationToken.None);
        }

        Assert.Equal(0, await ContarAsync("SELECT count(*) FROM asistente.ayuda_fragmento WHERE modelo = 'modelo-a'"));
        Assert.Equal(1, await ContarAsync("SELECT count(DISTINCT generacion) FROM asistente.ayuda_fragmento"));
    }

    [Fact]
    public async Task The_host_starts_and_serves_turns_with_the_runtime_unreachable_and_the_indexer_retries()
    {
        var ct = TestContext.Current.CancellationToken;
        var reloj = new RelojFijo(DateTimeOffset.Parse("2026-12-02T10:00:00Z"));
        var guion = Enumerable.Range(0, 4).SelectMany(_ => new[]
        {
            ProveedorGuionado.Generacion("SELECT count(*) AS cantidad FROM designaciones.designaciones"),
            "Hay 4 docentes designados.",
        }).ToArray();

        // Port 1: nothing listens there, so the connection is refused at once.
        using var host = CrearHostAsistente(new ProveedorGuionado(guion), reloj, builder =>
            builder.UseSetting(
                $"{OpcionesAsistente.Seccion}:{OpcionesDeAyuda.Seccion}:{nameof(OpcionesDeAyuda.UrlDeEmbeddings)}",
                "http://127.0.0.1:1"));
        using var cliente = host.CreateClient();
        Autenticar(cliente, Secretaria, "secretaria");

        // The host answers although the index cannot be built.
        using var ping = await cliente.GetAsync("/api/asistente/ping", ct);
        Assert.True(ping.IsSuccessStatusCode);

        using var pedido = new HttpRequestMessage(HttpMethod.Post, "/api/asistente/consultas")
        {
            Content = System.Net.Http.Json.JsonContent.Create(
                new ConsultaDelAsistente("¿cuántos docentes hay?", null, null, null)),
        };
        pedido.Headers.TryAddWithoutValidation(AsistenteController.CabeceraDeIdempotencia, Guid.NewGuid().ToString());
        var turno = await LeerAsync<RespuestaDelAsistente>(await cliente.SendAsync(pedido, ct));
        Assert.Equal("respondida", turno.Estado);

        var estado = host.Services.GetRequiredService<EstadoDelIndiceDeAyuda>();
        var indexador = host.Services.GetServices<IHostedService>().OfType<IndexadorDeAyuda>().Single();

        var fallida = await estado.EsperarAsync(
            s => s.Motivo == MotivoDeIndisponibilidad.RuntimeInalcanzable, Cancelacion());
        Assert.False(fallida.Disponible);

        // The indexer keeps trying: one more attempt after the first backoff.
        var intentos = indexador.Intentos;
        reloj.Avanzar(IndexadorDeAyuda.Esperas[0]);
        await EsperarAsync(() => indexador.Intentos > intentos);
    }

    [Fact]
    public async Task An_unchanged_start_makes_no_embedding_call()
    {
        var primero = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a");
        var construido = await IndexarAsync(primero, Opciones("modelo-a"));
        Assert.True(primero.LotesDePasajes > 0);

        var segundo = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a");
        var estado = await IndexarAsync(segundo, Opciones("modelo-a"));

        Assert.True(estado.IndiceListo);
        Assert.Equal(construido.Generacion, estado.Generacion);
        Assert.Equal(0, segundo.LotesDePasajes);
        Assert.Equal(0, segundo.Consultas);
    }

    [Fact]
    public async Task A_change_of_model_revision_or_passage_prefix_re_embeds_although_model_and_corpus_are_the_same()
    {
        var primero = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a");
        var construido = await IndexarAsync(primero, Opciones("modelo-a", revision: "r1"));

        // Both are stored in their own columns, apart from the corpus fingerprint.
        Assert.Equal(1, await ContarAsync(
            "SELECT count(*) FROM asistente.ayuda_indice WHERE revision_del_modelo = 'r1' AND prefijo_de_pasaje = ''"));

        var otraRevision = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a");
        var conRevision = await IndexarAsync(otraRevision, Opciones("modelo-a", revision: "r2"));
        Assert.NotEqual(construido.Generacion, conRevision.Generacion);
        Assert.True(otraRevision.LotesDePasajes > 0);

        var otroPrefijo = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a");
        var opciones = Opciones("modelo-a", revision: "r2");
        opciones.Ayuda.PrefijoDePasaje = "passage: ";
        var conPrefijo = await IndexarAsync(otroPrefijo, opciones);
        Assert.NotEqual(conRevision.Generacion, conPrefijo.Generacion);
        Assert.True(otroPrefijo.LotesDePasajes > 0);
    }

    [Fact]
    public async Task The_text_sent_to_the_generator_contains_title_keywords_and_body()
    {
        var generador = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a");
        await IndexarAsync(generador, Opciones("modelo-a"));

        var articulo = RecursosDeAyuda.LeerSnapshot().Articulos.First(a => a.PalabrasClave.Count > 0 && a.Pasos.Count > 0);
        var paso = articulo.Pasos[0];
        var palabras = string.Join(", ", articulo.PalabrasClave);

        Assert.Contains(
            generador.TextosDePasajes,
            texto => texto.Contains(articulo.Titulo, StringComparison.Ordinal)
                && texto.Contains(palabras, StringComparison.Ordinal)
                && texto.Contains(paso.Cuerpo, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Leftover_rows_of_another_model_and_dimension_do_not_interfere_and_a_partial_index_is_unavailable()
    {
        var ct = TestContext.Current.CancellationToken;
        var generador = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a");
        var listo = await IndexarAsync(generador, Opciones("modelo-a"));
        var esperados = await ContarAsync("SELECT count(*) FROM asistente.ayuda_fragmento");

        // Leftovers: another model and dimension inside the active generation, and a stale generation.
        await EjecutarAsync(
            "INSERT INTO asistente.ayuda_fragmento (generacion, id, modulo_slug, articulo_slug, tipo, posicion, "
            + "permisos_modulo, permisos_articulo, modelo, dimension, embedding) VALUES "
            + "(@activa, 'sobrante-1', 'm', 'a', 'articulo', 0, '{}', '{}', 'modelo-viejo', 3, '[1,2,3]'), "
            + "(gen_random_uuid(), 'sobrante-2', 'm', 'a', 'articulo', 0, '{}', '{}', 'modelo-viejo', 3, '[1,2,3]')",
            ("activa", listo.Generacion!.Value));

        // A similarity query that reads through the shared filter only sees the active model.
        await using (var conexion = await AbrirConexionAsync())
        await using (var consulta = Preparar(
            conexion,
            $"SELECT f.id FROM {SqlDelIndiceDeAyuda.FragmentosActivos} "
            + "WHERE f.modelo = @modelo AND f.dimension = @dimension "
            + "ORDER BY f.embedding <=> @q::real[]::public.vector LIMIT 3",
            ("modelo", "modelo-a"),
            ("dimension", Dimension),
            ("q", GeneradorDeEmbeddingsDePrueba.Derivar("pregunta", Dimension))))
        await using (var lector = await consulta.ExecuteReaderAsync(ct))
        {
            var ids = new List<string>();
            while (await lector.ReadAsync(ct))
            {
                ids.Add(lector.GetString(0));
            }

            Assert.Equal(3, ids.Count);
            Assert.DoesNotContain(ids, id => id.StartsWith("sobrante", StringComparison.Ordinal));
        }

        // Without the filter the very same leftovers would break the query: that is why it exists.
        await using (var conexion = await AbrirConexionAsync())
        await using (var sinFiltro = Preparar(
            conexion,
            "SELECT id FROM asistente.ayuda_fragmento ORDER BY embedding <=> @q::real[]::public.vector LIMIT 3",
            ("q", GeneradorDeEmbeddingsDePrueba.Derivar("pregunta", Dimension))))
        {
            await Assert.ThrowsAsync<PostgresException>(() => sinFiltro.ExecuteScalarAsync(ct));
        }

        // The leftovers do not make the index look more (or less) complete than it is.
        var siguiente = await IndexarAsync(new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a"), Opciones("modelo-a"));
        Assert.True(siguiente.IndiceListo);
        Assert.Equal(listo.Generacion, siguiente.Generacion);
        Assert.Equal((int)esperados, siguiente.Fragmentos);

        // Drop one fragment of the active generation: the index is partial. While it cannot be
        // rebuilt it is reported unavailable, never queried half-way.
        await EjecutarAsync(
            "DELETE FROM asistente.ayuda_fragmento WHERE ctid IN (SELECT ctid FROM asistente.ayuda_fragmento "
            + "WHERE generacion = @activa AND modelo = 'modelo-a' LIMIT 1)",
            ("activa", listo.Generacion!.Value));

        var sinRuntime = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a") { FallarEnElLote = _ => true };
        var estado = new EstadoDelIndiceDeAyuda();
        var indexador = Indexador(sinRuntime, Opciones("modelo-a"), estado, new RelojFijo(DateTimeOffset.UtcNow));
        await indexador.StartAsync(ct);
        try
        {
            var parcial = await estado.EsperarAsync(
                s => s.Motivo == MotivoDeIndisponibilidad.RuntimeInalcanzable, Cancelacion());

            Assert.False(parcial.IndiceListo);
            Assert.False(parcial.Disponible);
        }
        finally
        {
            await indexador.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_model_revision_other_than_the_pinned_one_leaves_the_index_unavailable()
    {
        var generador = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a", revision: "otra-revision");
        var estado = new EstadoDelIndiceDeAyuda();
        var indexador = Indexador(
            generador, Opciones("modelo-a", revision: "revision-fijada"), estado, new RelojFijo(DateTimeOffset.UtcNow));

        await indexador.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var estadoFinal = await estado.EsperarAsync(
                s => s.Motivo == MotivoDeIndisponibilidad.RevisionDistinta, Cancelacion());

            Assert.False(estadoFinal.IndiceListo);
            Assert.Equal(0, generador.LotesDePasajes);
        }
        finally
        {
            await indexador.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Without_a_runtime_or_without_the_help_tables_the_index_is_unavailable_and_nothing_throws()
    {
        // No runtime URL: terminal, and the fake generator is never asked for anything.
        var generador = new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a");
        var sinUrl = new EstadoDelIndiceDeAyuda();
        var indexadorSinUrl = Indexador(generador, Opciones("modelo-a", url: string.Empty), sinUrl, TimeProvider.System);

        await indexadorSinUrl.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var estado = await sinUrl.EsperarAsync(s => s.Motivo == MotivoDeIndisponibilidad.SinRuntime, Cancelacion());
            Assert.False(estado.Disponible);
        }
        finally
        {
            await indexadorSinUrl.StopAsync(CancellationToken.None);
        }

        Assert.Equal(0, generador.LotesDePasajes);

        // Help tables absent (no vector extension): unavailable, retried, never an exception.
        await EjecutarAsync("DROP TABLE asistente.ayuda_fragmento");
        await EjecutarAsync("DROP TABLE asistente.ayuda_indice");

        var sinTablas = new EstadoDelIndiceDeAyuda();
        var indexadorSinTablas = Indexador(generador, Opciones("modelo-a"), sinTablas, new RelojFijo(DateTimeOffset.UtcNow));
        await indexadorSinTablas.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var estado = await sinTablas.EsperarAsync(s => s.Motivo == MotivoDeIndisponibilidad.SinEsquema, Cancelacion());
            Assert.False(estado.Disponible);
        }
        finally
        {
            await indexadorSinTablas.StopAsync(CancellationToken.None);
        }

        Assert.Equal(0, generador.LotesDePasajes);
    }

    [Fact]
    public async Task A_ready_index_without_a_calibration_entry_leaves_the_lane_unavailable_with_that_reason()
    {
        // The file only carries the entry of the real model: nothing matches this test model, so the lane does not run.
        var estado = await IndexarAsync(new GeneradorDeEmbeddingsDePrueba(Dimension, "modelo-a"), Opciones("modelo-a"));

        Assert.True(estado.IndiceListo);
        Assert.False(estado.Disponible);
        Assert.Equal(MotivoDeIndisponibilidad.SinCalibracion, estado.Motivo);
    }

    // ------------------------------------------------------------------------ apoyo

    private OpcionesAsistente Opciones(
        string modelo, string url = "http://embeddings.prueba", int lote = 16, string revision = "") =>
        new()
        {
            Ayuda = new OpcionesDeAyuda
            {
                UrlDeEmbeddings = url,
                ModeloDeEmbeddings = modelo,
                RevisionDelModelo = revision,
                DimensionDeEmbeddings = Dimension,
                TamanoDeLoteDeIndexacion = lote,
            },
        };

    private IndexadorDeAyuda Indexador(
        GeneradorDeEmbeddingsDePrueba generador,
        OpcionesAsistente opciones,
        EstadoDelIndiceDeAyuda estado,
        TimeProvider reloj) =>
        new(
            generador,
            Options.Create(opciones),
            new CadenaDuena(Cadena),
            estado,
            new FuentesDeAyuda(RecursosDeAyuda.LeerSnapshot, RecursosDeAyuda.LeerCalibracion),
            reloj,
            NullLogger<IndexadorDeAyuda>.Instance);

    /// <summary>Runs one indexer until the index is ready, then stops it.</summary>
    private async Task<InstantaneaDelIndiceDeAyuda> IndexarAsync(
        GeneradorDeEmbeddingsDePrueba generador, OpcionesAsistente opciones)
    {
        var estado = new EstadoDelIndiceDeAyuda();
        var indexador = Indexador(generador, opciones, estado, new RelojFijo(DateTimeOffset.UtcNow));

        await indexador.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            return await estado.EsperarAsync(s => s.IndiceListo, Cancelacion());
        }
        finally
        {
            await indexador.StopAsync(CancellationToken.None);
        }
    }

    private static CancellationToken Cancelacion() =>
        CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken,
            new CancellationTokenSource(Limite).Token).Token;

    private static async Task EsperarAsync(Func<bool> condicion)
    {
        var ct = Cancelacion();
        while (!condicion())
        {
            await Task.Delay(20, ct);
        }
    }

    private async Task<long> ContarAsync(string sql)
    {
        await using var conexion = await AbrirConexionAsync();
        await using var comando = Preparar(conexion, sql);
        return (long)(await comando.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private async Task<Guid> GeneracionActivaAsync()
    {
        await using var conexion = await AbrirConexionAsync();
        await using var comando = Preparar(conexion, "SELECT generacion FROM asistente.ayuda_indice");
        return (Guid)(await comando.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }
}
