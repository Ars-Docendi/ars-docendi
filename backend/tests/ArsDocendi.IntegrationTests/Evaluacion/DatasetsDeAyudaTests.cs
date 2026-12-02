using ArsDocendi.Evaluacion.Nucleo.Dataset;
using ArsDocendi.IntegrationTests.Infraestructura;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;

namespace ArsDocendi.IntegrationTests.Evaluacion;

/// <summary>The committed help datasets, loaded as the evaluator loads them.</summary>
internal static class Datasets
{
    public static string Ruta(string archivo) =>
        Path.Combine(RaizRepositorio.Ruta(), "backend", "eval", "datasets", archivo);

    public static string[] EjemplosSql() => [.. new SelectorDeEjemplos().Catalogo.Select(e => e.Pregunta)];

    public static DatasetDeAyuda Ayuda() =>
        DatasetDeAyuda.Cargar(Ruta("ayuda.json"), EjemplosSql(), RecursosDeAyuda.LeerSnapshot());

    public static ExclusionesDelDetalle Exclusiones() =>
        ExclusionesDelDetalle.Cargar(Ruta("ayuda-detalle-exclusiones.json"));

    public static DatasetDeDetalle Detalle() =>
        DatasetDeDetalle.Cargar(Ruta("ayuda-detalle.json"), Exclusiones(), Ayuda().Actores, RecursosDeAyuda.LeerSnapshot());
}

/// <summary>
/// The loaders of the help datasets: what they refuse, and the committed files against the real
/// Help Center snapshot (specs asistente-eje-ayuda «The help dataset covers its item classes and is
/// disjoint from the example catalog» and «The more-detail faithfulness subset is judged by verdict
/// on disjoint questions»).
/// </summary>
public sealed class DatasetsDeAyudaTests
{
    private static readonly SnapshotDeAyuda Snapshot = new AyudaDePrueba().Snapshot;

    // The test corpus: general/solo-roles needs roles.ver; general/abierto is open to everybody.
    private const string Actores = """
        "actores": {
          "todos": { "permisos": ["roles.ver", "auditoria.ver", "personas.ver", "sistema.estado.ver"] },
          "ninguno": { "permisos": [] }
        }
        """;

    [Fact]
    public void An_item_copied_from_the_example_catalog_is_rejected_by_name_even_with_other_case_accents_and_signs()
    {
        var ejemplos = new[] { "¿Cuántos docentes están designados?" };
        var crudo = Dataset(("dat-1", ClaseDeAyuda.Dato, "cuantos docentes estan designados", "ninguno"));

        var error = Assert.Throws<InvalidOperationException>(
            () => DatasetDeAyuda.Interpretar(crudo, ejemplos, Snapshot));

        Assert.Contains("dat-1", error.Message, StringComparison.Ordinal);
        Assert.Contains("catálogo de ejemplos", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_question_used_to_tune_the_detail_prompt_is_rejected_after_normalisation()
    {
        var exclusiones = ExclusionesDelDetalle.Interpretar(
            """{ "preguntas": ["cómo subo mi cv en pdf"] }""");
        var crudo = """
            { "items": [
              { "id": "c1", "caso": "articulo_correcto", "pregunta": "¿Como subo mi CV en PDF?", "actor": "todos", "articulo": "general/abierto" },
              { "id": "e1", "caso": "articulo_equivocado", "pregunta": "otra pregunta", "actor": "todos",
                "articulo": "general/abierto", "articulo_esperado": "general/otro-abierto" },
              { "id": "f1", "caso": "fuera_de_corpus", "pregunta": "una tercera pregunta", "actor": "todos", "articulo": "general/abierto" }
            ] }
            """;
        var actores = ActoresDeAyuda();

        var error = Assert.Throws<InvalidOperationException>(
            () => DatasetDeDetalle.Interpretar(crudo, exclusiones, actores, Snapshot));

        Assert.Contains("c1", error.Message, StringComparison.Ordinal);
        Assert.True(exclusiones.Contiene("COMO SUBO MI CV EN PDF!"));
    }

    [Fact]
    public void A_permission_item_must_declare_an_actor_who_really_cannot_see_the_hidden_article()
    {
        // «todos» holds roles.ver, so general/solo-roles is visible to it: the item would prove nothing.
        var crudo = Dataset(("per-1", ClaseDeAyuda.Permiso, "como hago algo", "todos"), oculto: "general/solo-roles");

        var error = Assert.Throws<InvalidOperationException>(
            () => DatasetDeAyuda.Interpretar(crudo, [], Snapshot));

        Assert.Contains("per-1", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_positive_item_cannot_expect_an_article_its_actor_cannot_see()
    {
        var crudo = Dataset(("dir-1", ClaseDeAyuda.Directa, "como hago algo", "ninguno"), esperado: "general/solo-roles");

        var error = Assert.Throws<InvalidOperationException>(
            () => DatasetDeAyuda.Interpretar(crudo, [], Snapshot));

        Assert.Contains("dir-1", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dataset_that_lacks_a_class_is_rejected_naming_it()
    {
        var crudo = $$"""
            { "regla_de_division": "x", {{Actores}},
              "items": [
                { "id": "a", "clase": "directa", "pregunta": "como hago algo", "actor": "todos",
                  "articulo_esperado": "general/abierto", "uso": "calibracion", "origen": "nuevo" }
              ] }
            """;

        var error = Assert.Throws<InvalidOperationException>(() => DatasetDeAyuda.Interpretar(crudo, [], Snapshot));

        Assert.Contains("fuera_de_corpus", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_committed_help_dataset_loads_against_the_real_snapshot_and_the_example_catalog()
    {
        // The loader does the work: every class present, every article reference real and visible to
        // its actor, every hidden article really hidden, no question of the example catalog, no repeated
        // question.
        var dataset = Datasets.Ayuda();

        Assert.NotEmpty(dataset.Items);
    }

    [Fact]
    public void The_committed_datasets_are_the_ones_whose_hashes_were_written_before_the_first_run()
    {
        // The hashes below were recorded when the datasets were committed, before any run of the axis.
        // Editing a dataset after that changes the seal of every baseline and report made from it, so it
        // has to be a deliberate act: update the hash here in the same diff, and regenerate.
        Assert.Equal("882701998ddb2a3a7ff355765c6db9bc1fa016ab77e4421f6439ea892c1df73f", Datasets.Ayuda().Huella);
        Assert.Equal("b74402bb0766cc828e10d81d6487afb665c1f87a512cda3900db8d20160ae36f", Datasets.Detalle().Huella);
        Assert.Equal(
            "cba9394cbe284734d3f8f303f25460aede0e4397c1f9a5c81c7e775e7d2f5bfe",
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                File.ReadAllBytes(Datasets.Ruta("ayuda-detalle-exclusiones.json")))));
    }

    [Fact]
    public void The_recorded_split_follows_its_rule_inside_every_class()
    {
        // «Inside each class, in file order, even positions are calibration and odd are evaluation.»
        var dataset = Datasets.Ayuda();

        foreach (var clase in dataset.Items.GroupBy(i => i.Clase))
        {
            var esperado = clase.Select((_, i) => i % 2 == 0 ? UsoDeAyuda.Calibracion : UsoDeAyuda.Evaluacion);

            Assert.Equal(esperado, clase.Select(i => i.Uso));
        }
    }

    [Fact]
    public void The_committed_detail_subset_loads_and_shares_no_question_with_the_tuning_list()
    {
        var detalle = Datasets.Detalle();
        var exclusiones = Datasets.Exclusiones();

        Assert.All(detalle.Items, item => Assert.False(exclusiones.Contiene(item.Pregunta), item.Id));
    }

    // ------------------------------------------------------------------ support

    private static IReadOnlyDictionary<string, ActorDeAyuda> ActoresDeAyuda() =>
        new Dictionary<string, ActorDeAyuda>(StringComparer.Ordinal)
        {
            ["todos"] = new(["roles.ver", "auditoria.ver", "personas.ver", "sistema.estado.ver"], null),
        };

    /// <summary>A minimal valid dataset around one item, with the other classes as filler.</summary>
    private static string Dataset(
        (string Id, string Clase, string Pregunta, string Actor) item,
        string? esperado = null,
        string? oculto = null)
    {
        var propio = $$"""
            { "id": "{{item.Id}}", "clase": "{{item.Clase}}", "pregunta": "{{item.Pregunta}}", "actor": "{{item.Actor}}",
              {{(esperado is null ? string.Empty : $"\"articulo_esperado\": \"{esperado}\",")}}
              {{(oculto is null ? string.Empty : $"\"articulo_oculto\": \"{oculto}\",")}}
              "uso": "calibracion", "origen": "nuevo" }
            """;

        var relleno = ClaseDeAyuda.Todas
            .Where(clase => clase != item.Clase)
            .Select((clase, i) => Relleno(clase, i));

        return $$"""
            { "regla_de_division": "x", {{Actores}}, "items": [ {{propio}}, {{string.Join(", ", relleno)}} ] }
            """;
    }

    private static string Relleno(string clase, int indice)
    {
        var extra = clase switch
        {
            ClaseDeAyuda.Directa or ClaseDeAyuda.Parafrasis or ClaseDeAyuda.Etiqueta or ClaseDeAyuda.Problema
                or ClaseDeAyuda.Sintoma => "\"articulo_esperado\": \"general/abierto\", \"actor\": \"todos\",",
            ClaseDeAyuda.Permiso => "\"articulo_oculto\": \"general/solo-roles\", \"actor\": \"ninguno\",",
            _ => "\"actor\": \"todos\",",
        };

        return $$"""
            { "id": "relleno-{{indice}}", "clase": "{{clase}}", "pregunta": "pregunta de relleno número {{indice}} sobre {{clase}}",
              {{extra}} "uso": "evaluacion", "origen": "nuevo" }
            """;
    }
}
