using System.Text.Json;
using ArsDocendi.IntegrationTests.Infraestructura;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;

namespace ArsDocendi.IntegrationTests.Asistente;

/// <summary>
/// The help gate is the only barrier between a data question and the Help Center list (design D7):
/// the abstention floor is far too low to separate them. These tests protect that barrier and keep
/// it from being closed so tight that no how-to question gets through.
/// </summary>
public sealed class PuertaDeAyudaTests
{
    [Fact]
    public void No_captura_ninguna_pregunta_de_datos_de_los_catalogos_ni_de_los_datasets()
    {
        // DATA WINS. Any question of the SQL examples or of the capacity, robustness, dialogue and
        // composite datasets that the gate captured would be answered with article links instead
        // of data. A failure here means the markers are too lax, not that a dataset is badly written.
        var capturadas = new List<string>();

        foreach (var (origen, pregunta) in PreguntasDeDatos())
        {
            if (PuertaDeAyuda.Evaluar(new TextoDeLaPregunta(pregunta), tieneMenciones: false) == DecisionDeAyuda.Capturar)
            {
                capturadas.Add($"{origen}: «{pregunta}»");
            }
        }

        Assert.True(
            capturadas.Count == 0,
            "La puerta de ayuda capturó preguntas de datos:\n" + string.Join("\n", capturadas));
    }

    [Theory]
    // Each mixes a how-to marker with a request for data: the SQL lane resolves it.
    [InlineData("¿cuántos pedidos hay abiertos y cómo los reviso?")]
    [InlineData("cómo hago para ver cuántas tareas vencidas tengo")]
    [InlineData("dónde veo el total de designaciones")]
    [InlineData("quiero actualizar el listado de docentes")]
    [InlineData("mostrame cómo exportar el promedio de horas")]
    [InlineData("cómo se compone el plantel por cargo")]
    [InlineData("no puedo ver las designaciones de 2025")]
    [InlineData("¿cuál es el paso para el pedido 4521? no me deja")]
    public void Una_pregunta_que_mezcla_datos_y_procedimiento_se_descarta(string pregunta)
    {
        Assert.Equal(
            DecisionDeAyuda.NoAplica,
            PuertaDeAyuda.Evaluar(new TextoDeLaPregunta(pregunta), tieneMenciones: false));
    }

    [Fact]
    public void Una_mencion_o_una_entidad_del_catalogo_descarta_la_pregunta()
    {
        var pregunta = new TextoDeLaPregunta("cómo cargo las notas de Álgebra");

        // The text alone is a how-to question…
        Assert.Equal(DecisionDeAyuda.Capturar, PuertaDeAyuda.Evaluar(pregunta, tieneMenciones: false));

        // …a mention of the turn vetoes it…
        Assert.Equal(DecisionDeAyuda.NoAplica, PuertaDeAyuda.Evaluar(pregunta, tieneMenciones: true));

        // …and so does naming something the catalog knows.
        var catalogo = new CatalogoDeEntidades(
        [
            new ValorDelDominio(ClaseDeEntidad.Materia, "Álgebra", "algebra", "Ingeniería"),
        ]);
        Assert.True(PuertaDeAyuda.NombraUnaEntidad(pregunta, catalogo));
        Assert.False(PuertaDeAyuda.NombraUnaEntidad(
            new TextoDeLaPregunta("cómo cargo mi cv"), catalogo));
    }

    [Theory]
    [InlineData("como creo una tarea nueva y se la asigno a alguien")]
    [InlineData("¿Cómo subo mi CV en PDF?")]
    [InlineData("¿Dónde veo qué cursos se dictan este cuatrimestre?")]
    [InlineData("¿para qué sirve el botón «confirmar pausa»?")]
    [InlineData("entré a tareas y no me aparece el botón nueva tarea")]
    [InlineData("quiero actualizar el número de línea de mi ficha")]
    [InlineData("necesito darle acceso al sistema a un colega nuevo")]
    public void Una_pregunta_de_procedimiento_sin_datos_la_toma_el_carril_de_ayuda(string pregunta)
    {
        Assert.Equal(
            DecisionDeAyuda.Capturar,
            PuertaDeAyuda.Evaluar(new TextoDeLaPregunta(pregunta), tieneMenciones: false));
    }

    private static IEnumerable<(string Origen, string Pregunta)> PreguntasDeDatos()
    {
        foreach (var ejemplo in new SelectorDeEjemplos().Catalogo)
        {
            yield return ("ejemplos-sql.json", ejemplo.Pregunta);
        }

        var carpeta = Path.Combine(RaizRepositorio.Ruta(), "backend", "eval", "datasets");

        foreach (var archivo in (string[])["capacidad.json", "robustez.json", "compuestas.json"])
        {
            using var documento = JsonDocument.Parse(File.ReadAllText(Path.Combine(carpeta, archivo)));

            foreach (var item in documento.RootElement.GetProperty("items").EnumerateArray())
            {
                yield return (
                    $"{archivo} {item.GetProperty("id").GetString()}",
                    item.GetProperty("pregunta").GetString()!);
            }
        }

        using var dialogo = JsonDocument.Parse(File.ReadAllText(Path.Combine(carpeta, "dialogo.json")));

        foreach (var conversacion in dialogo.RootElement.GetProperty("dialogos").EnumerateArray())
        {
            foreach (var turno in conversacion.GetProperty("turnos").EnumerateArray())
            {
                yield return (
                    $"dialogo.json {conversacion.GetProperty("id").GetString()}",
                    turno.GetProperty("pregunta").GetString()!);
            }
        }
    }
}
