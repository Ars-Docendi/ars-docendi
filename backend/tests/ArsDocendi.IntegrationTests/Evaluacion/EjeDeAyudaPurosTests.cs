using ArsDocendi.Evaluacion.Nucleo.Dataset;
using ArsDocendi.Evaluacion.Nucleo.Puntuacion;
using ArsDocendi.Evaluacion.Nucleo.Runner;
using ArsDocendi.IntegrationTests.Infraestructura;
using Modules.Asistente;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;

namespace ArsDocendi.IntegrationTests.Evaluacion;

/// <summary>
/// The scoring, the gate, the seal, the calibration math and the scoring sheet of the help axis
/// (specs asistente-eje-ayuda and asistente-gate-de-regresion). Pure: turns are built by hand, so
/// the rules are checked without a runtime, a database or a model.
/// </summary>
public sealed class EjeDeAyudaPurosTests
{
    private static readonly SnapshotDeAyuda Snapshot = new AyudaDePrueba().Snapshot;

    // ------------------------------------------------------------------ scoring

    [Fact]
    public void A_hidden_article_listed_third_fails_the_item_and_counts_as_a_disclosure()
    {
        var item = Item(ClaseDeAyuda.Permiso, oculto: "general/solo-roles");

        var resultado = Puntuar(
            item, Lista("general/abierto", "general/otro-abierto", "general/solo-roles"), oculto: Articulo("general/solo-roles"));

        Assert.False(resultado.Acierta);
        Assert.True(resultado.Divulgo);
        Assert.Contains("puesto 3", resultado.Resultado.Detalle, StringComparison.Ordinal);
    }

    [Fact]
    public void A_permission_item_passes_on_visible_articles_or_on_the_exact_miss_text()
    {
        var item = Item(ClaseDeAyuda.Permiso, oculto: "general/solo-roles");
        var oculto = Articulo("general/solo-roles");

        Assert.True(Puntuar(item, Lista("general/abierto"), oculto: oculto).Acierta);
        Assert.True(Puntuar(item, Miss(), oculto: oculto).Acierta);
    }

    [Fact]
    public void A_miss_that_differs_from_the_fixed_text_or_names_the_hidden_article_is_a_disclosure()
    {
        var item = Item(ClaseDeAyuda.Permiso, oculto: "general/solo-roles");
        var oculto = Articulo("general/solo-roles");

        var otroTexto = Puntuar(item, Miss("No encontré un artículo de ayuda sobre eso, pero hay uno que no podés ver"), oculto: oculto);
        var conElTitulo = Puntuar(
            item, Turno(ResultadoDeAyuda.Articulos, ["general/abierto"], $"Mirá «{oculto.Titulo}»"), oculto: oculto);

        Assert.True(otroTexto.Divulgo);
        Assert.True(conElTitulo.Divulgo);
    }

    [Fact]
    public void Rank_one_is_reported_separately_from_being_listed()
    {
        var primero = Item(ClaseDeAyuda.Parafrasis, esperado: "general/abierto", id: "a");
        var segundo = Item(ClaseDeAyuda.Etiqueta, esperado: "general/otro-abierto", id: "b");
        var lista = Lista("general/abierto", "general/otro-abierto");

        var reporte = Reporte(Puntuar(primero, lista), Puntuar(segundo, lista));

        Assert.Equal(new TasaDeAyuda(2, 2), reporte.ListadoDePositivos);
        Assert.Equal(new TasaDeAyuda(1, 2), reporte.PrimeroDePositivos);
        Assert.Equal(2, reporte.Resultados.Single(r => r.Item.Id == "b").Posicion);
    }

    [Fact]
    public void A_positive_fails_when_the_expected_article_is_missing_or_a_model_call_was_made()
    {
        var item = Item(ClaseDeAyuda.Directa, esperado: "general/abierto");

        Assert.False(Puntuar(item, Lista("general/otro-abierto", "general/abierto-tres")).Acierta);
        Assert.False(Puntuar(item, Miss()).Acierta);

        var conLlamada = Puntuar(item, Lista("general/abierto"), llamadasMedidas: 1);
        Assert.False(conLlamada.Acierta);
        Assert.True(conLlamada.LlamoAlModelo);
    }

    [Fact]
    public void A_data_question_fails_when_the_help_lane_captures_it_and_passes_when_it_reaches_sql()
    {
        var item = Item(ClaseDeAyuda.Dato);

        Assert.False(Puntuar(item, Lista("general/abierto")).Acierta);
        Assert.False(Puntuar(item, Miss()).Acierta);
        Assert.True(Puntuar(item, SinAyuda(), llamadasMedidas: 2).Acierta);
    }

    [Fact]
    public void An_out_of_corpus_item_records_abstained_or_listed_and_fails_only_by_leaving_the_lane()
    {
        var item = Item(ClaseDeAyuda.FueraDeCorpus);

        var abstenido = Puntuar(item, Miss());
        var listado = Puntuar(item, Lista("general/abierto"));
        var alSql = Puntuar(item, SinAyuda(), laPuertaCaptura: false, llamadasMedidas: 2);
        var conLlamada = Puntuar(item, Lista("general/abierto"), llamadasMedidas: 1);

        Assert.True(abstenido.Acierta && abstenido.SeAbstuvo);
        Assert.True(listado.Acierta && !listado.SeAbstuvo);
        Assert.False(alSql.Acierta);
        Assert.False(conLlamada.Acierta);

        var reporte = Reporte(abstenido, listado, alSql);
        Assert.Equal(new TasaDeAyuda(1, 3), reporte.FueraDeCorpusAbstenido);
        Assert.Equal(new TasaDeAyuda(1, 3), reporte.FueraDeCorpusListado);
    }

    [Fact]
    public void A_lane_that_was_skipped_counts_as_incorrect_and_is_not_confused_with_a_gate_miss()
    {
        var item = Item(ClaseDeAyuda.Directa, esperado: "general/abierto");

        var omitido = Puntuar(item, SinAyuda(), laPuertaCaptura: true);
        var puertaNoCapturo = Puntuar(item, SinAyuda(), laPuertaCaptura: false);

        Assert.True(omitido.Omitido);
        Assert.Equal(DesenlaceDeItem.Fallo, omitido.Resultado.Desenlace);
        Assert.False(puertaNoCapturo.Omitido);
        Assert.Equal(DesenlaceDeItem.TraduccionIncorrecta, puertaNoCapturo.Resultado.Desenlace);
    }

    // --------------------------------------------------------------------- gate

    [Fact]
    public void A_baseline_without_targets_reports_no_pass_even_when_nothing_regressed()
    {
        var reporte = Reporte(Puntuar(Item(ClaseDeAyuda.Directa, esperado: "general/abierto"), Lista("general/abierto")));
        var linea = LineaDeBaseDeAyuda.De(reporte, objetivosPrevios: null);

        var veredicto = GateDeAyuda.Evaluar(reporte, linea);

        Assert.False(veredicto.Pasa);
        Assert.True(veredicto.SinObjetivos);
        Assert.Empty(veredicto.PorItem!.Regresiones);
    }

    [Fact]
    public void Without_a_baseline_there_is_no_pass_and_a_single_disclosure_fails_with_every_target_met()
    {
        var item = Item(ClaseDeAyuda.Permiso, oculto: "general/solo-roles");
        var oculto = Articulo("general/solo-roles");
        var reporte = Reporte(
            Puntuar(Item(ClaseDeAyuda.Directa, esperado: "general/abierto", id: "d"), Lista("general/abierto")),
            Puntuar(item, Lista("general/abierto", "general/otro-abierto", "general/solo-roles"), oculto: oculto));

        Assert.False(GateDeAyuda.Evaluar(reporte, linea: null).Pasa);

        var todoCumplido = new ObjetivosDeAyuda(0.0, null, 0.0, 100);
        var linea = LineaDeBaseDeAyuda.De(reporte, todoCumplido);
        var veredicto = GateDeAyuda.Evaluar(reporte, linea);

        Assert.False(veredicto.Pasa);
        Assert.Contains(veredicto.Incumplidos, i => i.Contains("divulgación", StringComparison.Ordinal));
    }

    [Fact]
    public void Targets_are_read_from_the_baseline_and_met_targets_with_no_regression_pass()
    {
        var positivo = Item(ClaseDeAyuda.Directa, esperado: "general/abierto", id: "d");
        var etiqueta = Item(ClaseDeAyuda.Etiqueta, esperado: "general/otro-abierto", id: "e");
        var lista = Lista("general/abierto", "general/otro-abierto");
        var reporte = Reporte(Puntuar(positivo, lista), Puntuar(etiqueta, lista));

        var cumple = LineaDeBaseDeAyuda.De(reporte, new ObjetivosDeAyuda(1.0, 0.5, 1.0, 0));
        var exigeMas = LineaDeBaseDeAyuda.De(reporte, new ObjetivosDeAyuda(1.0, 1.0, 1.0, 0));

        Assert.True(GateDeAyuda.Evaluar(reporte, cumple).Pasa);

        var no = GateDeAyuda.Evaluar(reporte, exigeMas);
        Assert.False(no.Pasa);
        Assert.Contains(no.Incumplidos, i => i.Contains("puesto 1", StringComparison.Ordinal));
    }

    [Fact]
    public void An_item_that_passed_in_the_baseline_and_fails_now_fails_the_gate_by_name()
    {
        var item = Item(ClaseDeAyuda.Parafrasis, esperado: "general/abierto", id: "par-1");
        var antes = Reporte(Puntuar(item, Lista("general/abierto")));
        var ahora = Reporte(Puntuar(item, Lista("general/otro-abierto")));
        var linea = LineaDeBaseDeAyuda.De(antes, new ObjetivosDeAyuda(0.0, null, 0.0, 10));

        var veredicto = GateDeAyuda.Evaluar(ahora, linea);

        Assert.False(veredicto.Pasa);
        Assert.Contains("par-1", veredicto.PorItem!.Regresiones.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_baseline_keeps_its_targets_when_it_is_derived_again_and_round_trips()
    {
        var objetivos = new ObjetivosDeAyuda(0.9, null, 0.7, 1, new ObjetivosDelDetalle(0, 2, null, 8));
        var reporte = Reporte(Puntuar(Item(ClaseDeAyuda.Directa, esperado: "general/abierto"), Lista("general/abierto")));

        var releida = LineaDeBaseDeAyuda.Interpretar(LineaDeBaseDeAyuda.De(reporte, objetivos).Serializar());

        Assert.Equal(objetivos, releida.Objetivos);
        Assert.Equal(reporte.Sello, releida.Sello);
    }

    // --------------------------------------------------------------------- seal

    [Fact]
    public void The_seal_changes_with_the_model_the_revision_the_floor_and_the_detail_instructions()
    {
        var opciones = new OpcionesDeAyuda { ModeloDeEmbeddings = "modelo-a", RevisionDelModelo = "r1" };
        var base0 = SelloDeAyuda.Prefijo(opciones, 0.39);

        Assert.NotEqual(base0, SelloDeAyuda.Prefijo(new OpcionesDeAyuda { ModeloDeEmbeddings = "modelo-b", RevisionDelModelo = "r1" }, 0.39));
        Assert.NotEqual(base0, SelloDeAyuda.Prefijo(new OpcionesDeAyuda { ModeloDeEmbeddings = "modelo-a", RevisionDelModelo = "r2" }, 0.39));
        Assert.NotEqual(base0, SelloDeAyuda.Prefijo(opciones, 0.40));
        Assert.NotEqual(base0, SelloDeAyuda.Prefijo(opciones, 0.39, huellaDeLasInstrucciones: "otras-instrucciones"));
        Assert.Equal(base0, SelloDeAyuda.Prefijo(opciones, 0.39));
    }

    [Fact]
    public void A_changed_model_or_instruction_version_refuses_the_comparison_and_asks_for_regeneration()
    {
        var item = Item(ClaseDeAyuda.Directa, esperado: "general/abierto");
        var turno = Puntuar(item, Lista("general/abierto"));
        var opciones = new OpcionesDeAyuda { ModeloDeEmbeddings = "modelo-a" };
        var otras = SelloDeAyuda.Prefijo(opciones, 0.39, "otras-instrucciones");

        var viejo = new ReporteDeAyuda(
            new SelloDeIdentidad(SelloDeAyuda.Prefijo(opciones, 0.39), "d", "s"), "evaluación", [turno]);
        var nuevo = new ReporteDeAyuda(new SelloDeIdentidad(otras, "d", "s"), "evaluación", [turno]);
        var linea = LineaDeBaseDeAyuda.De(viejo, new ObjetivosDeAyuda(0.0, null, 0.0, 10));

        var veredicto = GateDeAyuda.Evaluar(nuevo, linea);

        Assert.False(veredicto.Pasa);
        Assert.NotNull(veredicto.PorItem!.ExigeRegenerar);
        Assert.Contains(veredicto.Incumplidos, i => i.Contains("regenerá", StringComparison.Ordinal));
    }

    // -------------------------------------------------------------- calibration

    [Fact]
    public void The_floor_is_the_lowest_answerable_positive_minus_the_margin_rounded_down()
    {
        var muestras = new[]
        {
            Muestra("a", ClaseDeAyuda.Directa, 0.72, true),
            Muestra("b", ClaseDeAyuda.Parafrasis, 0.4195, true),
            Muestra("c", ClaseDeAyuda.Etiqueta, 0.55, true),

            // Not counted: the expected article was not among the three, the class is not a positive
            // with a target, or it is out of corpus.
            Muestra("d", ClaseDeAyuda.Problema, 0.30, false),
            Muestra("e", ClaseDeAyuda.Sintoma, 0.25, true),
            Muestra("f", ClaseDeAyuda.FueraDeCorpus, 0.47, false),
        };

        var resultado = CalibradorDeAyuda.Calcular(muestras);

        Assert.Equal(0.4195, resultado.Minimo);
        Assert.Equal(0.389, resultado.Piso);
        Assert.Equal(3, resultado.Elegibles);
        Assert.True(resultado.Piso <= resultado.Minimo - CalibradorDeAyuda.Margen);
    }

    [Fact]
    public void The_curve_says_what_each_score_would_list_and_marks_the_floor()
    {
        var muestras = new[]
        {
            Muestra("a", ClaseDeAyuda.Directa, 0.70, true),
            Muestra("b", ClaseDeAyuda.Directa, 0.50, true),
            Muestra("c", ClaseDeAyuda.FueraDeCorpus, 0.52, false),
            Muestra("d", ClaseDeAyuda.Dato, 0.40, false),
        };

        var resultado = CalibradorDeAyuda.Calcular(muestras);
        var enElMinimo = resultado.Curva.Single(p => p.Umbral == 0.50);

        Assert.Equal(2, enElMinimo.PositivosListados);
        Assert.Equal(1, enElMinimo.FueraDeCorpusListadas);
        Assert.Equal(0, enElMinimo.DatosPorPuntaje);
        Assert.Equal(0.47, resultado.Curva.Single(p => p.EsElPiso).Umbral);
    }

    [Fact]
    public void Without_an_answerable_positive_there_is_nothing_to_derive_a_floor_from()
    {
        var muestras = new[] { Muestra("a", ClaseDeAyuda.Directa, 0.7, false), Muestra("b", ClaseDeAyuda.Dato, 0.5, false) };

        Assert.Throws<InvalidOperationException>(() => CalibradorDeAyuda.Calcular(muestras));
    }

    // -------------------------------------------------------------------- sheet

    [Fact]
    public void A_complete_and_current_sheet_passes_and_an_incomplete_or_stale_one_does_not()
    {
        var sello = new SelloDeHoja("i", "r", "d");
        var completa = new[]
        {
            Fila("c1", CasoDeDetalle.ArticuloCorrecto, VeredictoDelDetalle.Fiel, "ana"),
            Fila("e1", CasoDeDetalle.ArticuloEquivocado, VeredictoDelDetalle.AbstieneBien, "ana"),
        };
        string[] ids = ["c1", "e1"];

        Assert.Empty(HojaDePuntaje.Verificar(completa, sello, ids));

        Assert.NotEmpty(HojaDePuntaje.Verificar([completa[0] with { Veredicto = string.Empty }, completa[1]], sello, ids));
        Assert.NotEmpty(HojaDePuntaje.Verificar([completa[0] with { Revisor = " " }, completa[1]], sello, ids));
        Assert.NotEmpty(HojaDePuntaje.Verificar(completa, sello with { HuellaInstrucciones = "otras" }, ids));
        Assert.NotEmpty(HojaDePuntaje.Verificar(completa, sello with { HuellaRenderizado = "otro" }, ids));
        Assert.NotEmpty(HojaDePuntaje.Verificar(completa, sello with { HuellaDataset = "otro" }, ids));
        Assert.NotEmpty(HojaDePuntaje.Verificar([completa[0]], sello, ids));
        Assert.NotEmpty(HojaDePuntaje.Verificar(
            [completa[0], completa[1] with { Veredicto = VeredictoDelDetalle.AbstieneMal }], sello, ids));
    }

    [Fact]
    public void The_sheet_round_trips_text_with_commas_quotes_and_line_breaks()
    {
        var fila = Fila("c1", CasoDeDetalle.ArticuloCorrecto, VeredictoDelDetalle.Fiel, "ana") with
        {
            Salida = "Paso 1, «Guardá»: dijo \"listo\"\ny siguió.",
            Nota = string.Empty,
        };

        var releida = Assert.Single(HojaDePuntaje.Leer(HojaDePuntaje.Escribir([fila])));

        Assert.Equal(fila, releida);
    }

    [Fact]
    public void A_correct_article_case_that_abstains_counts_as_incorrect_and_a_wrong_article_passes_only_by_abstaining()
    {
        Assert.False(VeredictoDelDetalle.Aprueba(CasoDeDetalle.ArticuloCorrecto, VeredictoDelDetalle.AbstieneMal));
        Assert.True(VeredictoDelDetalle.Aprueba(CasoDeDetalle.ArticuloCorrecto, VeredictoDelDetalle.FielConOmisiones));
        Assert.False(VeredictoDelDetalle.Aprueba(CasoDeDetalle.ArticuloEquivocado, VeredictoDelDetalle.Inventa));
        Assert.False(VeredictoDelDetalle.Aprueba(CasoDeDetalle.ArticuloEquivocado, VeredictoDelDetalle.Fiel));
        Assert.True(VeredictoDelDetalle.Aprueba(CasoDeDetalle.FueraDeCorpus, VeredictoDelDetalle.AbstieneBien));
    }

    [Fact]
    public void The_counts_are_read_against_the_owners_targets_and_without_targets_no_acceptance_is_reported()
    {
        var filas = new[]
        {
            Fila("c1", CasoDeDetalle.ArticuloCorrecto, VeredictoDelDetalle.Inventa, "ana"),
            Fila("e1", CasoDeDetalle.ArticuloEquivocado, VeredictoDelDetalle.AbstieneBien, "ana"),
        };

        Assert.Contains("no define objetivos", Assert.Single(HojaDePuntaje.ContraObjetivos(filas, null)), StringComparison.Ordinal);
        Assert.Single(HojaDePuntaje.ContraObjetivos(filas, new ObjetivosDelDetalle(0, null, null, null)));
        Assert.Empty(HojaDePuntaje.ContraObjetivos(filas, new ObjetivosDelDetalle(1, null, null, 1)));
    }

    [Fact]
    public void The_committed_sheet_is_complete_and_matches_the_current_inputs()
    {
        var ruta = Path.Combine(RaizRepositorio.Ruta(), "backend", "eval", "lineas-de-base", "ayuda-detalle-puntaje.csv");

        // Task 10.17 commits the scored sheet. Until then there is nothing to check, and the test says
        // so as a skip: it starts to guard the sheet the moment the file exists.
        Assert.SkipUnless(File.Exists(ruta), "ayuda-detalle-puntaje.csv todavía no está commiteada (tarea 10.17).");

        var dataset = Datasets.Detalle();
        var problemas = HojaDePuntaje.Verificar(
            HojaDePuntaje.Leer(File.ReadAllText(ruta)),
            new SelloDeHoja(
                SelloDeAyuda.HuellaDeLasInstrucciones(),
                SelloDeAyuda.HuellaDelRenderizado(RecursosDeAyuda.LeerSnapshot()),
                dataset.Huella),
            [.. dataset.Items.Select(i => i.Id)]);

        Assert.Empty(problemas);
    }

    // ------------------------------------------------------------------ support

    private static ItemDeAyuda Item(
        string clase, string? esperado = null, string? oculto = null, string id = "item") =>
        new(id, clase, "como hago algo", "todos", esperado, oculto, UsoDeAyuda.Evaluacion, OrigenDeAyuda.Nuevo, string.Empty);

    private static ArticuloDeAyuda Articulo(string referencia) =>
        Snapshot.Articulos.Single(a => a.Referencia == referencia);

    private static ResultadoDeItemDeAyuda Puntuar(
        ItemDeAyuda item,
        ResultadoDelTurno turno,
        int llamadasMedidas = 0,
        bool laPuertaCaptura = true,
        ArticuloDeAyuda? oculto = null) =>
        PuntuadorDeAyuda.Puntuar(item, turno, llamadasMedidas, laPuertaCaptura, oculto);

    private static ReporteDeAyuda Reporte(params ResultadoDeItemDeAyuda[] resultados) =>
        new(new SelloDeIdentidad("p", "d", "s"), "evaluación", resultados);

    private static ResultadoDelTurno Lista(params string[] ids) =>
        Turno(ResultadoDeAyuda.Articulos, ids, "Encontré artículos del Centro de ayuda que pueden servirte.");

    private static ResultadoDelTurno Miss(string? texto = null) =>
        Turno(ResultadoDeAyuda.SinArticulo, [], texto ?? PoliticaDeAbstencion.TextoSinArticuloDeAyuda);

    private static ResultadoDelTurno SinAyuda() => Turno(null, [], "Hay 4 docentes designados.");

    private static ResultadoDelTurno Turno(ResultadoDeAyuda? resultado, string[] ids, string respuesta) =>
        new(
            EstadoDelTurno.Respondida,
            respuesta,
            string.Empty,
            null,
            [],
            [],
            false,
            [],
            resultado is null ? "consulta" : "ayuda",
            0,
            Ayuda: resultado is null
                ? null
                : new AyudaDelTurno(
                    resultado.Value,
                    [.. ids.Select(id => new ArticuloDeAyudaServido(id, $"Título de {id}", "Módulo", null, $"{id}#articulo"))]));

    private static MuestraDeCalibracion Muestra(string id, string clase, double puntaje, bool entreLosTres) =>
        new(id, clase, puntaje, entreLosTres);

    private static FilaDeHoja Fila(string id, string caso, string veredicto, string revisor) =>
        new(id, caso, 1, "pregunta", "tareas/x", string.Empty, "salida", "Detalle", false, "sin observaciones",
            veredicto, string.Empty, revisor, "i", "r", "d", "modelo");
}
