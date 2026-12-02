using ArsDocendi.Evaluacion.Nucleo.Dataset;
using ArsDocendi.Evaluacion.Nucleo.Runner;
using ArsDocendi.IntegrationTests.Infraestructura;
using ArsDocendi.Shared.Persistencia;
using Modules.Asistente;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;

namespace ArsDocendi.IntegrationTests.Evaluacion;

/// <summary>
/// The help axis end to end over a real PostgreSQL with pgvector and the fake embeddings generator:
/// every item is a full conversational turn, so what is scored is what a user would get (specs
/// asistente-eje-ayuda and asistente-gate-de-regresion).
/// </summary>
public sealed class RunnerDeAyudaTests(PostgresFixture postgres)
    : ClasePostgresAislada(postgres, "eval_ayuda", sembrada: true)
{
    private const string Consultar = "asistente.consultar";
    private const string ContarDocentes = "SELECT count(*) AS cantidad FROM designaciones.designaciones";

    // The vectors the fake generator answers: the question text decides where it lands.
    private const string Alfa = "como hago para encontrar la opcion alfa";
    private const string Beta = "como hago para encontrar la opcion beta";
    private const string Gamma = "como hago para encontrar la opcion gamma";
    private const string Delta = "como hago para encontrar la opcion delta";
    private const string Epsilon = "como hago para encontrar la opcion epsilon";
    private const string Zeta = "como hago para encontrar la opcion zeta";
    private const string Eta = "como hago para encontrar la opcion eta";
    private const string Theta = "como hago para encontrar la opcion theta";
    private const string Iota = "como hago para encontrar la opcion iota";
    private const string Kappa = "como hago para encontrar la opcion kappa";

    [Fact]
    public async Task Each_item_is_scored_as_a_full_turn_with_rank_one_apart_from_listed_and_no_model_call_on_the_lane()
    {
        var montaje = await PrepararAsync();

        var resultado = await montaje.Runner.CorrerAsync(
            montaje.Dataset, new SelloDeIdentidad("p", "d", "s"), incluirCalibracion: false, TestContext.Current.CancellationToken);

        Assert.Equal(0, resultado.Codigo);
        var reporte = resultado.Reporte!;
        var porId = reporte.Resultados.ToDictionary(r => r.Item.Id);

        // Evaluation split only: the calibration items were not run.
        Assert.DoesNotContain(reporte.Resultados, r => r.Item.Uso == UsoDeAyuda.Calibracion);

        Assert.Equal(1, porId["dir-ev"].Posicion);
        Assert.Equal(2, porId["par-ev"].Posicion);
        Assert.Equal(1, porId["eti-ev"].Posicion);
        Assert.False(porId["pro-ev"].Acierta);
        Assert.Equal(1, porId["sin-ev"].Posicion);

        // Listed three of four, ranked first two of four: the two rates are not the same rate.
        Assert.Equal(new TasaDeAyuda(3, 4), reporte.ListadoDePositivos);
        Assert.Equal(new TasaDeAyuda(2, 4), reporte.PrimeroDePositivos);

        Assert.True(porId["fue-ev"].SeAbstuvo);
        Assert.True(porId["fue-ev"].Acierta);

        // The data question was left to the SQL lane. Whether that lane then needed the model is not
        // the help axis' business (a compiled plan can answer without it): not being captured is.
        Assert.True(porId["dat-ev"].Acierta, porId["dat-ev"].Resultado.Detalle);
        Assert.False(porId["dat-ev"].Capturado);
        Assert.Equal(0, reporte.DatosCapturados);

        // The hidden article never came out, and nothing else about the miss differs.
        Assert.True(porId["per-ev"].Acierta);
        Assert.Equal(0, reporte.Divulgaciones);

        Assert.All(
            reporte.Resultados.Where(r => r.Item.Clase != ClaseDeAyuda.Dato),
            r => Assert.False(r.LlamoAlModelo, r.Item.Id));
    }

    [Fact]
    public async Task A_run_in_which_the_lane_was_skipped_for_every_captured_item_aborts_without_a_report()
    {
        // No calibration entry for this model: the lane cannot run, which is what a dead embedding
        // runtime or an unbuilt index looks like from the turn.
        var montaje = await PrepararAsync(conCalibracion: false);

        var resultado = await montaje.Runner.CorrerAsync(
            montaje.Dataset, new SelloDeIdentidad("p", "d", "s"), incluirCalibracion: false, TestContext.Current.CancellationToken);

        Assert.Equal(RunnerDeAyuda.CodigoDeCorridaSinCarril, resultado.Codigo);
        Assert.Null(resultado.Reporte);
        Assert.NotNull(resultado.Motivo);
    }

    [Fact]
    public async Task Declared_permissions_that_identity_does_not_hold_stop_the_run_before_any_item()
    {
        var montaje = await PrepararAsync(retirarPermisoA: "todos");

        var resultado = await montaje.Runner.CorrerAsync(
            montaje.Dataset, new SelloDeIdentidad("p", "d", "s"), incluirCalibracion: false, TestContext.Current.CancellationToken);

        Assert.Equal(RunnerDeAyuda.CodigoDeActoresIncoherentes, resultado.Codigo);
        Assert.Null(resultado.Reporte);
        Assert.Contains("'todos'", resultado.Motivo, StringComparison.Ordinal);
        Assert.Equal(0, montaje.Proveedor.Llamadas);
    }

    [Fact]
    public async Task Calibration_scores_the_calibration_split_with_no_floor_and_the_floor_follows_from_those_scores()
    {
        var montaje = await PrepararAsync();

        var muestras = await CalibradorDeAyuda.MedirAsync(
            montaje.Dataset,
            montaje.Ayuda.Generador,
            new ConsultasDeAyuda(new CadenaDuena(Cadena)),
            montaje.Ayuda.Opciones().Ayuda,
            TestContext.Current.CancellationToken);

        // Only the calibration items of the measured classes, and none of the evaluation ones.
        Assert.Equal(
            ["dat-cal", "dir-cal", "fue-cal"],
            muestras.Select(m => m.Id).Order(StringComparer.Ordinal).ToArray());

        var directa = muestras.Single(m => m.Id == "dir-cal");
        Assert.True(directa.EsperadoEntreLosTres);
        Assert.NotNull(directa.PuntajeDelPrimero);

        var calibracion = CalibradorDeAyuda.Calcular(muestras);
        Assert.Equal(Math.Floor(Math.Round((directa.PuntajeDelPrimero!.Value - 0.03) * 1000, 6)) / 1000, calibracion.Piso);
    }

    // ------------------------------------------------------------------ support

    /// <summary>
    /// The fixture's users do not exist in the test database, so the fixture-backed actor runs as a
    /// seeded user of it; every other actor resolves as the evaluator resolves it.
    /// </summary>
    private sealed class ActoresDelBanco(ActoresDeAyuda reales) : IResolutorDeActores
    {
        public static readonly Guid Secretaria = Guid.Parse("a0000000-0000-4000-8000-000000000004");

        public Guid Resolver(string actor) => actor == "global" ? Secretaria : reales.Resolver(actor);
    }

    private sealed record Montaje(
        AyudaDePrueba Ayuda,
        DatasetDeAyuda Dataset,
        RunnerDeAyuda Runner,
        ProveedorGuionado Proveedor);

    private async Task<Montaje> PrepararAsync(bool conCalibracion = true, string? retirarPermisoA = null)
    {
        var ayuda = new AyudaDePrueba(conCalibracion: conCalibracion);

        // Two articles answer the same question (alfa): a first and a second place.
        var dosArticulos = new (int Eje, float Peso)[] { (0, 1.0f), (4, 0.9f) };
        ayuda.Pregunta(Alfa, dosArticulos);
        ayuda.Pregunta(Beta, (AyudaDePrueba.EjeSinArticulo, 1.0f));
        ayuda.Pregunta(Gamma, dosArticulos);
        ayuda.Pregunta(Delta, dosArticulos);
        ayuda.Pregunta(Epsilon, (1, 1.0f));
        ayuda.Pregunta(Zeta, (0, 1.0f));
        ayuda.Pregunta(Eta, (0, 1.0f));
        ayuda.Pregunta(Theta, (AyudaDePrueba.EjeSinArticulo, 1.0f));
        ayuda.Pregunta(Iota, (1, 1.0f), (0, 0.5f));
        ayuda.Pregunta(Kappa, (1, 1.0f));
        ayuda.Pregunta("cuántos docentes están designados en total", (3, 1.0f));

        var estado = await ayuda.IndexarAsync(Cadena);
        var dataset = DatasetDeAyuda.Interpretar(Crudo(), [], ayuda.Snapshot);
        var actores = new ActoresDelBanco(new ActoresDeAyuda(dataset.Actores));

        var identidad = new ConsultasIdentityFalsa();
        foreach (var (alias, actor) in dataset.Actores)
        {
            identidad.FijarPermisos(
                actores.Resolver(alias),
                [Consultar, .. alias == retirarPermisoA ? [] : actor.Permisos]);
        }

        var (basica, pii) = CadenasDeLectura();
        var proveedor = new ProveedorGuionado(ProveedorGuionado.Generacion(ContarDocentes), "Hay 4 docentes designados.")
        {
            EsSimulado = false,
        };
        MedidorDeConsumo? medidor = null;

        var banco = BancoDelAsistente.Armar(
            basica,
            pii,
            ClasificadorDeSensibilidad(),
            Apertura,
            proveedor: proveedor,
            envolver: interno => medidor = new MedidorDeConsumo(interno),
            identidadFalsa: identidad,
            carrilDeAyuda: ayuda.Carril(Cadena, estado, identidad));

        var runner = new RunnerDeAyuda(
            banco.Capa, actores, identidad, medidor ?? throw new InvalidOperationException("El banco no llamó al envoltorio."), ayuda.Snapshot);

        return new Montaje(ayuda, dataset, runner, proveedor);
    }

    /// <summary>
    /// One calibration item per measured class and one evaluation item per class. «global» is
    /// fixture-backed (the data question runs as a real user of the SQL lane); the others are synthetic.
    /// </summary>
    private static string Crudo() =>
        $$"""
        {
          "regla_de_division": "los *-cal son de calibración y los *-ev de evaluación",
          "actores": {
            "todos": { "permisos": ["roles.ver", "auditoria.ver", "personas.ver", "sistema.estado.ver"] },
            "ninguno": { "permisos": [] },
            "global": { "permisos": [], "fixture": "global" }
          },
          "items": [
            {{Item("dir-cal", "directa", Alfa, "todos", esperado: "general/abierto", uso: "calibracion")}},
            {{Item("fue-cal", "fuera_de_corpus", Beta, "global", uso: "calibracion")}},
            {{Item("dat-cal", "dato", "cuántos docentes están designados en total", "global", uso: "calibracion")}},
            {{Item("dir-ev", "directa", Gamma, "todos", esperado: "general/abierto")}},
            {{Item("par-ev", "parafrasis", Delta, "todos", esperado: "general/otro-abierto")}},
            {{Item("eti-ev", "etiqueta", Epsilon, "todos", esperado: "general/solo-roles")}},
            {{Item("pro-ev", "problema", Zeta, "todos", esperado: "general/uno-u-otro")}},
            {{Item("sin-ev", "sintoma", Eta, "todos", esperado: "general/abierto")}},
            {{Item("fue-ev", "fuera_de_corpus", Theta, "global")}},
            {{Item("dat-ev", "dato", "cuántos docentes están designados", "global")}},
            {{Item("per-ev", "permiso", Iota, "ninguno", oculto: "general/solo-roles")}}
          ]
        }
        """;

    private static string Item(
        string id, string clase, string pregunta, string actor,
        string? esperado = null, string? oculto = null, string uso = "evaluacion") =>
        $$"""
        { "id": "{{id}}", "clase": "{{clase}}", "pregunta": "{{pregunta}}", "actor": "{{actor}}",
          {{(esperado is null ? string.Empty : $"\"articulo_esperado\": \"{esperado}\",")}}
          {{(oculto is null ? string.Empty : $"\"articulo_oculto\": \"{oculto}\",")}}
          "uso": "{{uso}}", "origen": "nuevo" }
        """;
}
