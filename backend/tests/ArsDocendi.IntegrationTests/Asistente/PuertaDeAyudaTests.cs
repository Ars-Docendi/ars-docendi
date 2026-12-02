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

    [Theory]
    // «Cómo», «dónde» and an opening «por qué» ask about records and their state here, not about an
    // operation on the system: no data word, no digit, no mention, and still data. DATA WINS.
    [InlineData("¿Dónde se dictan las materias de primer año?")]
    [InlineData("¿Cómo está distribuida la carga horaria de los docentes?")]
    [InlineData("¿Cómo se distribuyen las designaciones entre departamentos?")]
    [InlineData("¿Dónde están las aulas disponibles mañana?")]
    [InlineData("¿Cómo viene la ocupación de las aulas?")]
    [InlineData("¿Cómo fue el desempeño de los docentes del área de sistemas?")]
    [InlineData("¿Cómo están las comisiones del turno noche?")]
    [InlineData("¿Dónde dicta clase el docente que ingresó el mes pasado?")]
    [InlineData("¿Dónde dictan clase los docentes nuevos?")]
    [InlineData("¿Cómo quedó la asignación de aulas del turno noche?")]
    [InlineData("¿Cómo se reparten las designaciones entre carreras?")]
    [InlineData("¿Por qué hay tantas designaciones vencidas?")]
    // Typed without accents, and in the first person: still the user's own records, not an operation.
    [InlineData("como quedo la ocupacion de las aulas")]
    [InlineData("como termino el periodo pasado")]
    [InlineData("como vengo de tareas pendientes")]
    [InlineData("donde tengo clases mañana")]
    [InlineData("donde dicto los martes")]
    [InlineData("como ando de tareas vencidas")]
    // «se» + verb about records, with a comparative, a time anchor or a plural subject.
    [InlineData("donde se asignan mas aulas, a la mañana o a la noche")]
    [InlineData("donde se registran mas inasistencias")]
    [InlineData("donde se usa el aula magna esta semana")]
    [InlineData("donde tengo que dar clase el jueves")]
    [InlineData("donde se dan las clases de ingles")]
    [InlineData("como se usan las aulas los sabados")]
    [InlineData("donde se generan mas pedidos, en ingenieria o en economicas")]
    // Where the records are, a person after the verb, a time anchor on the first-person branch.
    [InlineData("¿Dónde se encuentran los docentes con licencia?")]
    [InlineData("¿Dónde se ubican las aulas con proyector?")]
    [InlineData("¿Dónde puedo encontrar a los docentes de Sistemas?")]
    [InlineData("como veo las aulas disponibles hoy")]
    public void Una_pregunta_de_estado_de_los_registros_con_como_o_donde_la_responde_el_carril_de_datos(string pregunta)
    {
        Assert.Equal(
            DecisionDeAyuda.NoAplica,
            PuertaDeAyuda.Evaluar(new TextoDeLaPregunta(pregunta), tieneMenciones: false));
    }

    [Theory]
    // The same interrogatives followed by an operation of the user on the system stay in the help lane.
    [InlineData("¿Cómo se carga un CV?")]
    [InlineData("¿Dónde se configura el período de designación?")]
    [InlineData("no sé cómo hacerlo")]
    [InlineData("¿Cómo hago para pedir una baja?")]
    [InlineData("¿Cómo la reabro?")]
    [InlineData("¿Dónde encuentro la pantalla de roles?")]
    [InlineData("¿Por qué el botón aparece deshabilitado?")]
    public void Una_pregunta_de_operacion_con_como_o_donde_sigue_en_el_carril_de_ayuda(string pregunta)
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
