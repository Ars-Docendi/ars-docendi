using ArsDocendi.IntegrationTests.Infraestructura;
using Modules.Asistente;
using Modules.Asistente.Application;

namespace ArsDocendi.IntegrationTests.Asistente;

/// <summary>
/// «Más detalle» (specs asistente-ayuda-del-sistema, asistente-cuota, asistente-degradacion,
/// asistente-contrato-de-respuesta): one model call grounded on the article the user chose, served only
/// for an article this conversation listed and that the actor can still see; everything else is the
/// same answer with no call. Real PostgreSQL with pgvector and a scripted chat provider: no real model.
/// </summary>
public sealed class MasDetalleTests(PostgresFixture postgres)
    : ClasePostgresAislada(postgres, "asistente_mas_detalle", sembrada: true)
{
    private static readonly DateTimeOffset Ancla = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("a0000000-0000-4000-8000-000000000004");

    private const string PreguntaDeAyuda = "cómo hago para encontrar la opción alfa";
    private const string Prosa = "Para encontrar la opción alfa seguí el Paso 1 del artículo.";

    // ------------------------------------------------------------------ the served article

    [Fact]
    public async Task One_call_is_made_for_a_served_article_grounded_on_it_alone_and_it_costs_one_unit()
    {
        var (ayuda, banco, _) = await PrepararAsync(cupoDiario: 5, guion: [Prosa]);
        var lista = await ListarAsync(ayuda, banco, (0, 1.0f), (4, 0.9f));
        var cupoAntes = await banco.Cuota.CupoRestanteAsync(Actor, TestContext.Current.CancellationToken);

        var turno = await DetallarAsync(banco, lista, "general/abierto");

        Assert.Equal(1, banco.Proveedor.Llamadas);
        Assert.Equal(1, turno.LlamadasAlModelo);
        Assert.Equal(cupoAntes - 1, await banco.Cuota.CupoRestanteAsync(Actor, TestContext.Current.CancellationToken));

        // The prose is the answer; the verbatim text and the card travel apart so the client can tell
        // them apart.
        Assert.Equal(EstadoDelTurno.Respondida, turno.Estado);
        Assert.Equal(Prosa, turno.Respuesta);
        Assert.NotNull(turno.ClaveDeRetroalimentacion);
        Assert.Equal(ResultadoDeAyuda.Detalle, turno.Ayuda!.Resultado);
        Assert.Equal(["general/abierto"], turno.Ayuda.Articulos.Select(a => a.Id));
        Assert.Contains("Open article", turno.Ayuda.TextoDelArticulo);
        Assert.False(turno.Ayuda.EnlaceAlCentro);

        // The grounding holds that article and no other, and the question is the listed one, not the
        // button label.
        var solicitud = banco.Proveedor.Recibidas.Single();
        Assert.Equal(InstruccionesDelDetalle.Texto, solicitud.PrefijoEstable);
        Assert.Contains("Open article", solicitud.Mensaje);
        Assert.DoesNotContain("Another open article", solicitud.Mensaje);
        Assert.Contains($"Pregunta del usuario:\n{PreguntaDeAyuda}\n", solicitud.Mensaje);
        Assert.DoesNotContain("Más detalle", solicitud.Mensaje);
        Assert.Equal(0m, solicitud.Temperatura);
        Assert.Equal(new OpcionesDeAyuda().TopeDeTokensDelDetalle, solicitud.MaximoDeTokens);

        var fila = ((RegistroEnMemoria)banco.Registro).Turnos[^1];
        Assert.Equal("ayuda_detalle", fila.Categoria);
    }

    [Fact]
    public async Task The_detail_of_the_second_article_is_grounded_on_the_second_only()
    {
        var (ayuda, banco, _) = await PrepararAsync(cupoDiario: 5, guion: ["Prosa uno.", "Prosa dos."]);
        var lista = await ListarAsync(ayuda, banco, (0, 1.0f), (4, 0.9f));

        var segundo = await DetallarAsync(banco, lista, "general/otro-abierto");
        var primero = await DetallarAsync(banco, lista, "general/abierto");

        Assert.Equal(["general/otro-abierto"], segundo.Ayuda!.Articulos.Select(a => a.Id));
        Assert.Contains("Another open article", segundo.Ayuda.TextoDelArticulo);
        var alSegundo = banco.Proveedor.Recibidas[0].Mensaje;
        Assert.Contains("Título: Another open article", alSegundo);
        Assert.DoesNotContain("Título: Open article", alSegundo);

        // Detailing one article does not use up the list: the first can still be detailed.
        Assert.Equal(ResultadoDeAyuda.Detalle, primero.Ayuda!.Resultado);
        Assert.Contains("Título: Open article", banco.Proveedor.Recibidas[1].Mensaje);
        Assert.DoesNotContain("Título: Another open article", banco.Proveedor.Recibidas[1].Mensaje);
    }

    // ------------------------------------------------------- one identical answer, no call

    [Fact]
    public async Task Never_served_expired_and_unknown_articles_give_the_identical_zero_call_answer()
    {
        var (ayuda, banco, _) = await PrepararAsync(cupoDiario: 5, guion: [Prosa]);
        var lista = await ListarAsync(ayuda, banco, (0, 1.0f));
        var cupoAntes = await banco.Cuota.CupoRestanteAsync(Actor, TestContext.Current.CancellationToken);

        var respuestas = new[]
        {
            // In the corpus and visible, but this conversation never listed it.
            await DetallarAsync(banco, lista, "general/abierto-tres"),

            // In the corpus but hidden from the actor, and never listed: forging an id gains nothing.
            await DetallarAsync(banco, lista, "general/solo-roles"),

            // Not in the corpus at all.
            await DetallarAsync(banco, lista, "general/no-existe"),

            // A thread that never served a list, which is what an expired one looks like.
            await DetallarAsync(banco, null, "general/abierto"),
        };

        Assert.Equal(0, banco.Proveedor.Llamadas);
        Assert.Equal(cupoAntes, await banco.Cuota.CupoRestanteAsync(Actor, TestContext.Current.CancellationToken));
        Assert.Equal(PoliticaDeAbstencion.TextoSinArticuloDeAyuda, respuestas[0].Respuesta);
        Assert.Equal(ResultadoDeAyuda.DetalleNoDisponible, respuestas[0].Ayuda!.Resultado);
        Assert.True(respuestas[0].Ayuda!.EnlaceAlCentro);
        Assert.All(respuestas, r => Assert.Equal(Forma(respuestas[0]), Forma(r)));
    }

    [Theory]
    [InlineData("general/solo-roles", "roles.ver")]
    [InlineData("restringido/en-el-modulo", "sistema.estado.ver")]
    public async Task Permissions_are_rechecked_when_the_detail_is_requested(string articulo, string permiso)
    {
        var (ayuda, banco, identidad) = await PrepararAsync(cupoDiario: 5, guion: [Prosa], permisos: ["roles.ver", "sistema.estado.ver"]);
        var indice = Array.IndexOf(AyudaDePrueba.Articulos, articulo);
        var lista = await ListarAsync(ayuda, banco, (indice, 1.0f));
        Assert.Equal([articulo], lista.Ayuda!.Articulos.Select(a => a.Id));

        // The permission is taken away after the list was served.
        identidad.FijarPermisos(
            Actor, new[] { "asistente.consultar", "roles.ver", "sistema.estado.ver" }.Where(p => p != permiso).ToArray());
        var sinPermiso = await DetallarAsync(banco, lista, articulo);

        Assert.Equal(0, banco.Proveedor.Llamadas);
        Assert.Equal(PoliticaDeAbstencion.TextoSinArticuloDeAyuda, sinPermiso.Respuesta);
        Assert.Equal(ResultadoDeAyuda.DetalleNoDisponible, sinPermiso.Ayuda!.Resultado);
        Assert.Empty(sinPermiso.Ayuda.Articulos);
        Assert.Null(sinPermiso.Ayuda.TextoDelArticulo);

        // Given back, the same request is served: the refusal came from the check, not from the list.
        identidad.FijarPermisos(Actor, "asistente.consultar", "roles.ver", "sistema.estado.ver");
        var conPermiso = await DetallarAsync(banco, lista, articulo);

        Assert.Equal(ResultadoDeAyuda.Detalle, conPermiso.Ayuda!.Resultado);
        Assert.Equal(1, banco.Proveedor.Llamadas);
    }

    // ------------------------------------------------------------------------ abstention

    [Theory]
    [InlineData("Este artículo no responde esa pregunta.")]
    [InlineData("«Este artículo no responde esa pregunta.»")]
    [InlineData("El artículo no responde esa pregunta.")]
    [InlineData("Para subir el CV hay que ir a Mi portal.\n\nEste artículo no responde esa pregunta.")]
    [InlineData("Lo siento. El articulo no responde esa pregunta, así que no puedo explicarla.")]
    public async Task Any_wording_of_the_refusal_yields_only_the_canonical_sentence_and_charges_the_call(string salida)
    {
        var (ayuda, banco, _) = await PrepararAsync(cupoDiario: 5, guion: [salida]);
        var lista = await ListarAsync(ayuda, banco, (0, 1.0f));
        var cupoAntes = await banco.Cuota.CupoRestanteAsync(Actor, TestContext.Current.CancellationToken);

        var turno = await DetallarAsync(banco, lista, "general/abierto");

        Assert.Equal(EstadoDelTurno.NoContestable, turno.Estado);
        Assert.Equal(PoliticaDeAbstencion.TextoDetalleSinRespuesta, turno.Respuesta);
        Assert.Equal(ResultadoDeAyuda.DetalleSinRespuesta, turno.Ayuda!.Resultado);
        Assert.Null(turno.ClaveDeRetroalimentacion);
        Assert.Contains("Open article", turno.Ayuda.TextoDelArticulo);
        Assert.Equal(1, turno.LlamadasAlModelo);
        Assert.Equal(cupoAntes - 1, await banco.Cuota.CupoRestanteAsync(Actor, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Output_cut_at_the_ceiling_is_never_shown_and_records_the_cause()
    {
        var proveedor = new ProveedorGuionado("Para encontrar la opción alfa primero") { SeQuedaSinTokens = true };
        var (ayuda, banco, _) = await PrepararAsync(cupoDiario: 5, proveedor: proveedor);
        var lista = await ListarAsync(ayuda, banco, (0, 1.0f));

        var turno = await DetallarAsync(banco, lista, "general/abierto");

        Assert.Equal(EstadoDelTurno.NoContestable, turno.Estado);
        Assert.Equal(CausaDelTurno.GeneracionCortada, turno.Causa);
        Assert.Equal(PoliticaDeAbstencion.TextoDetalleSinRespuesta, turno.Respuesta);
        Assert.DoesNotContain("primero", turno.Respuesta);
        Assert.Equal(1, turno.LlamadasAlModelo);
    }

    [Fact]
    public async Task Empty_model_output_gives_the_fixed_sentence_and_records_the_cause()
    {
        var (ayuda, banco, _) = await PrepararAsync(cupoDiario: 5, proveedor: new ProveedorGuionado(""));
        var lista = await ListarAsync(ayuda, banco, (0, 1.0f));

        var turno = await DetallarAsync(banco, lista, "general/abierto");

        Assert.Equal(EstadoDelTurno.NoContestable, turno.Estado);
        Assert.Equal(CausaDelTurno.RespuestaIninteligible, turno.Causa);
        Assert.Equal(PoliticaDeAbstencion.TextoDetalleSinRespuesta, turno.Respuesta);
        Assert.Equal(1, turno.LlamadasAlModelo);
    }

    [Fact]
    public async Task An_article_of_an_earlier_list_of_the_thread_is_not_served()
    {
        var (ayuda, banco, _) = await PrepararAsync(cupoDiario: 5, guion: [Prosa]);
        var ct = TestContext.Current.CancellationToken;
        var primera = await banco.Capa().ResponderAsync(
            Actor, null, ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f), (4, 0.9f)), ct);
        var segunda = await banco.Capa().ResponderAsync(
            Actor, primera.Hilo, ayuda.Pregunta("cómo hago para encontrar la opción gamma", (0, 1.0f)), ct);
        Assert.Equal(["general/abierto"], segunda.Ayuda!.Articulos.Select(a => a.Id));

        // «general/otro-abierto» was in the first list only: the later list replaced it.
        var turno = await DetallarAsync(banco, segunda, "general/otro-abierto");

        Assert.Equal(ResultadoDeAyuda.DetalleNoDisponible, turno.Ayuda!.Resultado);
        Assert.Equal(0, banco.Proveedor.Llamadas);
    }

    // ------------------------------------------------------------------------ degradation

    [Theory]
    [InlineData("quota")]
    [InlineData("breaker")]
    [InlineData("provider-failure")]
    public async Task Without_a_model_the_turn_is_degraded_and_the_list_remains(string situacion)
    {
        var proveedor = situacion == "provider-failure"
            ? new ProveedorGuionado("x") { Falla = new HttpRequestException("caído", null, System.Net.HttpStatusCode.ServiceUnavailable) }
            : new ProveedorGuionado(Prosa);
        var (ayuda, banco, _) = await PrepararAsync(
            cupoDiario: situacion == "quota" ? 1 : 5,
            opciones: new OpcionesAsistente { FallosParaAbrirElBreaker = 1 },
            proveedor: proveedor);
        var lista = await ListarAsync(ayuda, banco, (0, 1.0f));

        if (situacion == "quota")
        {
            await banco.Cuota.AnotarAsync(Actor, TestContext.Current.CancellationToken);
        }
        else if (situacion == "breaker")
        {
            banco.Breaker.Fallo();
        }

        var turno = await DetallarAsync(banco, lista, "general/abierto");

        Assert.Equal(EstadoDelTurno.ServicioDegradado, turno.Estado);
        Assert.Null(turno.Ayuda);
        Assert.NotNull(turno.Causa);

        // No call was made without a model; a provider that failed was asked once.
        Assert.Equal(situacion == "provider-failure" ? 1 : 0, banco.Proveedor.Llamadas);

        // The list the thread served is untouched: once the model is back the same request is served.
        Assert.NotNull(banco.Hilos.Resolver(lista.Hilo, Actor).UltimaListaDeAyuda);
        Assert.Equal(["general/abierto"], lista.Ayuda!.Articulos.Select(a => a.Id));
    }

    // ---------------------------------------------------------------------------- support

    /// <summary>What an identical answer means: everything the client could tell two answers apart by.</summary>
    private static string Forma(ResultadoDelTurno t) => string.Join(
        "|",
        t.Estado, t.Respuesta, t.Categoria, t.LlamadasAlModelo, t.Causa, t.ClaveDeRetroalimentacion is null,
        t.Ayuda!.Resultado, t.Ayuda.EnlaceAlCentro, t.Ayuda.Articulos.Count, t.Ayuda.TextoDelArticulo is null);

    private async Task<ResultadoDelTurno> ListarAsync(
        AyudaDePrueba ayuda, BancoDelAsistente banco, params (int Eje, float Peso)[] pesos)
    {
        var pregunta = ayuda.Pregunta(PreguntaDeAyuda, pesos);
        var lista = await banco.Capa().ResponderAsync(Actor, null, pregunta, TestContext.Current.CancellationToken);
        Assert.Equal(ResultadoDeAyuda.Articulos, lista.Ayuda!.Resultado);
        return lista;
    }

    private static Task<ResultadoDelTurno> DetallarAsync(BancoDelAsistente banco, ResultadoDelTurno? lista, string articulo) =>
        DetallarAsync(banco, articulo, lista?.Hilo);

    private static Task<ResultadoDelTurno> DetallarAsync(BancoDelAsistente banco, string articulo, Guid? hilo) =>
        banco.Capa().ResponderAsync(
            Actor,
            hilo,
            "Más detalle: artículo",
            TestContext.Current.CancellationToken,
            accionDeAyuda: new AccionDeAyuda(TipoDeAccionDeAyuda.MasDetalle, articulo));

    private async Task<(AyudaDePrueba Ayuda, BancoDelAsistente Banco, ConsultasIdentityFalsa Identidad)> PrepararAsync(
        int cupoDiario = 0,
        OpcionesAsistente? opciones = null,
        ProveedorGuionado? proveedor = null,
        string[]? guion = null,
        string[]? permisos = null)
    {
        var ayuda = new AyudaDePrueba();
        var estado = await ayuda.IndexarAsync(Cadena);
        Assert.True(estado.Actual.IndiceListo);

        var identidad = new ConsultasIdentityFalsa();
        identidad.FijarPermisos(Actor, ["asistente.consultar", .. permisos ?? []]);
        var (basica, pii) = CadenasDeLectura();

        var banco = BancoDelAsistente.Armar(
            basica,
            pii,
            ClasificadorDeSensibilidad(),
            Apertura,
            opciones,
            reloj: new RelojFijo(Ancla),
            proveedor: proveedor,
            cupoDiario: cupoDiario,
            identidadFalsa: identidad,
            carrilDeAyuda: ayuda.Carril(Cadena, estado, identidad),
            carrilDeDetalle: ayuda.Detalle(Cadena, identidad),
            guion: guion ?? []);

        return (ayuda, banco, identidad);
    }
}
