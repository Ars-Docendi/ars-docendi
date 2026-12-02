using ArsDocendi.IntegrationTests.Infraestructura;
using Modules.Asistente;
using Modules.Asistente.Application;

namespace ArsDocendi.IntegrationTests.Asistente;

/// <summary>
/// The help lane costs no chat-model call and no quota, runs without a model, never swallows a
/// question it could not answer, and steps aside when it cannot run (specs asistente-ayuda-del-sistema,
/// asistente-cuota, asistente-degradacion). Real PostgreSQL with pgvector, hand-placed vectors.
/// </summary>
public sealed class CarrilDeAyudaTests(PostgresFixture postgres)
    : ClasePostgresAislada(postgres, "asistente_carril_de_ayuda", sembrada: true)
{
    private static readonly DateTimeOffset Ancla = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("a0000000-0000-4000-8000-000000000004");

    private const string ContarDocentes = "SELECT count(*) AS cantidad FROM designaciones.designaciones";

    // ------------------------------------------------------------------- zero cost

    [Fact]
    public async Task A_list_and_a_miss_make_no_model_call_and_leave_the_consumption_unchanged()
    {
        var (ayuda, banco) = await PrepararAsync(cupoDiario: 5);
        var lista = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f), (4, 0.9f));
        var fuera = ayuda.Pregunta("cómo hago para encontrar la opción beta", (AyudaDePrueba.EjeSinArticulo, 1.0f));
        var cupoAntes = await banco.Cuota.CupoRestanteAsync(Actor, TestContext.Current.CancellationToken);

        var conLista = await PreguntarAsync(banco, lista);
        var sinArticulo = await PreguntarAsync(banco, fuera);

        Assert.Equal(ResultadoDeAyuda.Articulos, conLista.Ayuda!.Resultado);

        // The first article's text is in the answer; the second is only in the list, so the client
        // shows it once (a title repeated in the text rendered twice).
        Assert.Contains("«Open article»", conLista.Respuesta, StringComparison.Ordinal);
        Assert.Equal(2, conLista.Ayuda.Articulos.Count);
        Assert.DoesNotContain("Another open article", conLista.Respuesta, StringComparison.Ordinal);
        Assert.Equal(ResultadoDeAyuda.SinArticulo, sinArticulo.Ayuda!.Resultado);

        // Not one call to the provider, and the quota did not move: a miss never asks the model to
        // generate SQL either.
        Assert.Equal(0, banco.Proveedor.Llamadas);
        Assert.All([conLista, sinArticulo], t => Assert.Equal(0, t.LlamadasAlModelo));
        Assert.Equal(cupoAntes, await banco.Cuota.CupoRestanteAsync(Actor, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("breaker")]
    [InlineData("quota")]
    [InlineData("maintenance")]
    public async Task A_list_survives_an_open_breaker_an_exhausted_quota_and_maintenance(string situacion)
    {
        var mantenimiento = new DisponibilidadDelModuloFalsa();
        var (ayuda, banco) = await PrepararAsync(
            cupoDiario: situacion == "quota" ? 1 : 0,
            opciones: new OpcionesAsistente { FallosParaAbrirElBreaker = 1 },
            mantenimiento: mantenimiento);
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f));

        switch (situacion)
        {
            case "breaker":
                banco.Breaker.Fallo();
                break;
            case "quota":
                await banco.Cuota.AnotarAsync(Actor, TestContext.Current.CancellationToken);
                break;
            default:
                await mantenimiento.ActivarAsync(Actor, "prueba", TestContext.Current.CancellationToken);
                break;
        }

        var turno = await PreguntarAsync(banco, pregunta);

        Assert.Equal(EstadoDelTurno.Respondida, turno.Estado);
        Assert.Equal(["general/abierto"], turno.Ayuda!.Articulos.Select(a => a.Id));
        Assert.Equal(0, banco.Proveedor.Llamadas);
    }

    // --------------------------------------------------------------- the lane steps aside

    [Theory]
    [InlineData("runtime")]
    [InlineData("timeout")]
    [InlineData("breaker")]
    [InlineData("mismatched-index")]
    [InlineData("missing-calibration")]
    public async Task When_the_lane_cannot_run_the_turn_ends_as_it_would_without_it(string causa)
    {
        var (ayuda, banco) = await PrepararAsync(
            conCalibracion: causa != "missing-calibration",
            modeloDelRuntime: causa == "mismatched-index" ? "otro-modelo" : null,
            guion: [ProveedorGuionado.Generacion(ContarDocentes), "Hay 4 docentes."]);
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f));

        ayuda.Generador.FalloDeLaConsulta = causa switch
        {
            "runtime" => MotivoDeFalloDeEmbeddings.Runtime,
            "timeout" => MotivoDeFalloDeEmbeddings.Timeout,
            "breaker" => MotivoDeFalloDeEmbeddings.Breaker,
            _ => null,
        };

        var turno = await PreguntarAsync(banco, pregunta);

        // The SQL lane answered: no help part, and the model was called as it always is.
        Assert.Null(turno.Ayuda);
        Assert.Equal(EstadoDelTurno.Respondida, turno.Estado);
        Assert.Equal(2, turno.LlamadasAlModelo);
    }

    [Fact]
    public async Task A_greeting_stays_in_the_social_lane_and_never_reaches_the_embeddings()
    {
        var (ayuda, banco) = await PrepararAsync();

        var turno = await PreguntarAsync(banco, "hola");

        Assert.Null(turno.Ayuda);
        Assert.Equal(EnrutadorSocial.Responder(IntencionSocial.Saludo), turno.Respuesta);
        Assert.Equal(0, ayuda.Generador.Consultas);
    }

    [Fact]
    public async Task A_question_that_asks_for_data_is_never_taken_even_if_it_is_phrased_as_how_to()
    {
        var (ayuda, banco) = await PrepararAsync(
            guion: [ProveedorGuionado.Generacion(ContarDocentes), "Hay 4 docentes."]);

        var turno = await PreguntarAsync(banco, "¿cuántos docentes hay y cómo los reviso?");

        Assert.Null(turno.Ayuda);
        Assert.Equal(0, ayuda.Generador.Consultas);
    }

    // ------------------------------------------------------------------ «Ninguno me sirve»

    [Fact]
    public async Task The_exit_records_the_cause_and_the_original_question_only_when_the_thread_holds_the_list()
    {
        // With the quota exhausted the exit cannot re-ask the data lane, so the fixed answer stands.
        var (ayuda, banco) = await PrepararAsync(cupoDiario: 1);
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f));
        var ninguno = new AccionDeAyuda(TipoDeAccionDeAyuda.NingunoMeSirve);
        var registro = (RegistroEnMemoria)banco.Registro;

        // Anchored: the thread served a list.
        var lista = await PreguntarAsync(banco, pregunta);
        await banco.Cuota.AnotarAsync(Actor, TestContext.Current.CancellationToken);
        var anclada = await PreguntarAsync(banco, "Ninguno me sirve", lista.Hilo, ninguno);

        var filaAnclada = registro.Turnos[^1];
        Assert.Equal(CausaDelTurno.AyudaDescartada, filaAnclada.Causa);
        Assert.Equal(pregunta, filaAnclada.Pregunta);
        Assert.Equal(PoliticaDeAbstencion.TextoSinArticuloDeAyuda, anclada.Respuesta);
        Assert.True(anclada.Ayuda!.EnlaceAlCentro);

        // The same button again in the same thread: the list was already dismissed, so no cause.
        await PreguntarAsync(banco, "Ninguno me sirve", lista.Hilo, ninguno);
        Assert.Null(registro.Turnos[^1].Causa);

        // Never anchored: a thread that never served a list, as after it expired. Same answer, no
        // cause, and the button label is what is stored.
        var sinLista = await PreguntarAsync(banco, "Ninguno me sirve", null, ninguno);
        Assert.Equal(PoliticaDeAbstencion.TextoSinArticuloDeAyuda, sinLista.Respuesta);
        Assert.Null(registro.Turnos[^1].Causa);
        Assert.Equal("Ninguno me sirve", registro.Turnos[^1].Pregunta);
    }

    [Fact]
    public async Task The_exit_re_asks_the_original_question_as_a_data_question_and_charges_once()
    {
        var (ayuda, banco) = await PrepararAsync(
            cupoDiario: 5, guion: [ProveedorGuionado.Generacion(ContarDocentes), "Hay 4 docentes."]);
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f));
        var registro = (RegistroEnMemoria)banco.Registro;

        var lista = await PreguntarAsync(banco, pregunta);
        var datos = await PreguntarAsync(
            banco, "Ninguno me sirve", lista.Hilo, new AccionDeAyuda(TipoDeAccionDeAyuda.NingunoMeSirve));

        // The thread's own question went through the SQL lane (the gate would have captured it again).
        Assert.Null(datos.Ayuda);
        Assert.Equal(EstadoDelTurno.Respondida, datos.Estado);
        Assert.Equal(2, datos.LlamadasAlModelo);
        Assert.Equal(4, datos.CupoRestante);

        // The dismissal is its own row; the data turn is stored under the original question.
        Assert.Contains(registro.Turnos, t => t.Causa == CausaDelTurno.AyudaDescartada && t.Pregunta == pregunta);
        Assert.Equal(pregunta, registro.Turnos[^1].Pregunta);
        Assert.Equal(EstadoDelTurno.Respondida, registro.Turnos[^1].Estado);
    }

    [Fact]
    public async Task The_exit_without_quota_answers_the_fixed_text_without_calling_the_model()
    {
        var (ayuda, banco) = await PrepararAsync(
            cupoDiario: 1, guion: [ProveedorGuionado.Generacion(ContarDocentes), "Hay 4 docentes."]);
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f));

        var lista = await PreguntarAsync(banco, pregunta);
        await banco.Cuota.AnotarAsync(Actor, TestContext.Current.CancellationToken);

        var turno = await PreguntarAsync(
            banco, "Ninguno me sirve", lista.Hilo, new AccionDeAyuda(TipoDeAccionDeAyuda.NingunoMeSirve));

        Assert.Equal(ResultadoDeAyuda.Descartada, turno.Ayuda!.Resultado);
        Assert.Equal(PoliticaDeAbstencion.TextoSinArticuloDeAyuda, turno.Respuesta);
        Assert.Equal(0, banco.Proveedor.Llamadas);
        Assert.Equal(0, turno.CupoRestante);
    }

    [Fact]
    public async Task A_miss_offers_the_same_exit_and_it_answers_the_question_as_data()
    {
        var (ayuda, banco) = await PrepararAsync(
            cupoDiario: 5, guion: [ProveedorGuionado.Generacion(ContarDocentes), "Hay 4 docentes."]);
        var fuera = ayuda.Pregunta("cómo hago para encontrar la opción beta", (AyudaDePrueba.EjeSinArticulo, 1.0f));

        var miss = await PreguntarAsync(banco, fuera);
        Assert.Equal(ResultadoDeAyuda.SinArticulo, miss.Ayuda!.Resultado);

        var datos = await PreguntarAsync(
            banco, "Buscar en los datos", miss.Hilo, new AccionDeAyuda(TipoDeAccionDeAyuda.NingunoMeSirve));

        Assert.Null(datos.Ayuda);
        Assert.Equal(EstadoDelTurno.Respondida, datos.Estado);
        Assert.Equal(4, datos.CupoRestante);
    }

    private static readonly AccionDeAyuda Ninguno = new(TipoDeAccionDeAyuda.NingunoMeSirve);

    private static readonly string[] DosCorridasDeDatos =
    [
        ProveedorGuionado.Generacion(ContarDocentes), "Hay 4 docentes.",
        ProveedorGuionado.Generacion(ContarDocentes), "Hay 4 docentes.",
    ];

    [Fact]
    public async Task After_the_action_a_hidden_only_miss_and_an_out_of_corpus_miss_stay_indistinguishable()
    {
        // The exit must not turn the miss into an oracle for hidden articles: responses, registry rows,
        // model calls and quota are the same whichever of the two caused the miss.
        var (ayuda, banco) = await PrepararAsync(cupoDiario: 5, guion: DosCorridasDeDatos);
        var oculta = ayuda.Pregunta("cómo hago para encontrar la opción épsilon", (1, 1.0f));
        var ausente = ayuda.Pregunta("cómo hago para encontrar la opción zeta", (AyudaDePrueba.EjeSinArticulo, 1.0f));
        var registro = (RegistroEnMemoria)banco.Registro;

        async Task<object[]> RecorrerAsync(string pregunta)
        {
            var desde = registro.Turnos.Count;
            var miss = await PreguntarAsync(banco, pregunta);
            var datos = await PreguntarAsync(banco, "Buscar en los datos", miss.Hilo, Ninguno);
            var filas = registro.Turnos.Skip(desde)
                .Select(t => (object)(t.Carril, t.Estado, t.LlamadasAlModelo, t.Categoria, t.MotivoDeRechazo, t.Causa))
                .ToArray();
            // Quota is compared as what the exit cost, since each branch starts from a different balance.
            return [Forma(miss), Forma(datos), (object)(miss.CupoRestante - datos.CupoRestante), .. filas];
        }

        var deLaOculta = await RecorrerAsync(oculta);
        var deLaAusente = await RecorrerAsync(ausente);

        Assert.Equal(deLaAusente, deLaOculta);
    }

    [Fact]
    public async Task A_second_press_of_the_exit_neither_calls_the_model_nor_charges()
    {
        var (ayuda, banco) = await PrepararAsync(cupoDiario: 5, guion: DosCorridasDeDatos);
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f));

        var lista = await PreguntarAsync(banco, pregunta);
        var primero = await PreguntarAsync(banco, "Ninguno me sirve", lista.Hilo, Ninguno);
        var segundo = await PreguntarAsync(banco, "Ninguno me sirve", lista.Hilo, Ninguno);

        Assert.Equal(EstadoDelTurno.Respondida, primero.Estado);
        Assert.Equal(4, primero.CupoRestante);
        Assert.Equal(ResultadoDeAyuda.Descartada, segundo.Ayuda!.Resultado);
        Assert.Equal(0, segundo.LlamadasAlModelo);
        Assert.Equal(4, segundo.CupoRestante);
        Assert.Equal(2, banco.Proveedor.Llamadas);
    }

    [Fact]
    public async Task The_exit_with_the_provider_unavailable_answers_the_fixed_text_without_a_call_or_a_charge()
    {
        var (ayuda, banco) = await PrepararAsync(
            cupoDiario: 5,
            opciones: new OpcionesAsistente { FallosParaAbrirElBreaker = 1 },
            guion: DosCorridasDeDatos);
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f));

        var lista = await PreguntarAsync(banco, pregunta);
        banco.Breaker.Fallo();
        var turno = await PreguntarAsync(banco, "Ninguno me sirve", lista.Hilo, Ninguno);

        Assert.Equal(ResultadoDeAyuda.Descartada, turno.Ayuda!.Resultado);
        Assert.Equal(PoliticaDeAbstencion.TextoSinArticuloDeAyuda, turno.Respuesta);
        Assert.Equal(0, banco.Proveedor.Llamadas);
        Assert.Equal(5, turno.CupoRestante);
    }

    [Fact]
    public async Task When_the_data_lane_runs_and_does_not_answer_the_exit_returns_its_own_result()
    {
        // The user asked for data: they read the data lane's explanation, and the registry files the
        // turn as an ordinary SQL turn (not as help), next to the single dismissal row.
        var (ayuda, banco) = await PrepararAsync(
            cupoDiario: 5, guion: [ProveedorGuionado.Generacion("DELETE FROM designaciones.designaciones")]);
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f));
        var registro = (RegistroEnMemoria)banco.Registro;

        var lista = await PreguntarAsync(banco, pregunta);
        var turno = await PreguntarAsync(banco, "Ninguno me sirve", lista.Hilo, Ninguno);

        Assert.Null(turno.Ayuda);
        Assert.NotEqual(PoliticaDeAbstencion.TextoSinArticuloDeAyuda, turno.Respuesta);
        Assert.NotEqual("ayuda", turno.Categoria);
        Assert.Equal(1, registro.Turnos.Count(t => t.Causa == CausaDelTurno.AyudaDescartada));

        var fila = registro.Turnos[^1];
        Assert.Equal(pregunta, fila.Pregunta);
        Assert.NotEqual("ayuda", fila.Categoria);
        Assert.Equal(CausaDelTurno.ValidadorRechazo, fila.Causa);
        Assert.Equal(turno.LlamadasAlModelo, fila.LlamadasAlModelo);
    }

    [Fact]
    public async Task A_data_turn_between_the_list_and_the_exit_leaves_nothing_to_re_ask()
    {
        var (ayuda, banco) = await PrepararAsync(
            cupoDiario: 5, guion: [ProveedorGuionado.Generacion(ContarDocentes), "Hay 4 docentes."]);
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción alfa", (0, 1.0f));

        var lista = await PreguntarAsync(banco, pregunta);
        var datos = await PreguntarAsync(banco, "¿cuántos docentes hay?", lista.Hilo);
        var llamadasAntes = banco.Proveedor.Llamadas;
        var turno = await PreguntarAsync(banco, "Ninguno me sirve", lista.Hilo, Ninguno);

        Assert.Equal(EstadoDelTurno.Respondida, datos.Estado);
        Assert.Equal(ResultadoDeAyuda.Descartada, turno.Ayuda!.Resultado);
        Assert.Equal(llamadasAntes, banco.Proveedor.Llamadas);
        Assert.Equal(datos.CupoRestante, turno.CupoRestante);
    }

    private static object Forma(ResultadoDelTurno t) =>
        (t.Estado, t.Respuesta, t.Categoria, t.LlamadasAlModelo, t.Ayuda?.Resultado,
            t.Ayuda?.Articulos.Count, t.Ayuda?.EnlaceAlCentro, t.Causa, t.MotivoDeRechazo);

    // ---------------------------------------------------------------------------- support

    private async Task<(AyudaDePrueba Ayuda, BancoDelAsistente Banco)> PrepararAsync(
        int cupoDiario = 0,
        OpcionesAsistente? opciones = null,
        DisponibilidadDelModuloFalsa? mantenimiento = null,
        bool conCalibracion = true,
        string? modeloDelRuntime = null,
        string[]? guion = null)
    {
        var ayuda = new AyudaDePrueba(conCalibracion: conCalibracion);
        if (modeloDelRuntime is not null)
        {
            ayuda.Generador.Modelo = modeloDelRuntime;
        }

        var estado = await ayuda.IndexarAsync(Cadena);
        Assert.Equal(modeloDelRuntime is null, estado.Actual.IndiceListo);

        var identidad = new ConsultasIdentityFalsa();
        identidad.FijarPermisos(Actor, "asistente.consultar");
        var (basica, pii) = CadenasDeLectura();

        var banco = BancoDelAsistente.Armar(
            basica,
            pii,
            ClasificadorDeSensibilidad(),
            Apertura,
            opciones,
            reloj: new RelojFijo(Ancla),
            cupoDiario: cupoDiario,
            disponibilidadDelModuloFalsa: mantenimiento,
            identidadFalsa: identidad,
            carrilDeAyuda: ayuda.Carril(Cadena, estado, identidad),
            guion: guion ?? []);

        return (ayuda, banco);
    }

    private static Task<ResultadoDelTurno> PreguntarAsync(
        BancoDelAsistente banco, string mensaje, Guid? hilo = null, AccionDeAyuda? accion = null) =>
        banco.Capa().ResponderAsync(
            Actor, hilo, mensaje, TestContext.Current.CancellationToken, accionDeAyuda: accion);
}
