using System.Text.Json;
using ArsDocendi.IntegrationTests.Infraestructura;
using Modules.Asistente.Api;
using Modules.Asistente.Application;

namespace ArsDocendi.IntegrationTests.Asistente;

/// <summary>
/// What the help lane may show depends on what the actor may see, and on nothing else: hidden
/// articles are filtered in SQL before ranking, and a hidden match is indistinguishable from no
/// match (spec asistente-ayuda-del-sistema). Real PostgreSQL with pgvector, hand-placed vectors.
/// </summary>
public sealed class AyudaPermisosTests(PostgresFixture postgres)
    : ClasePostgresAislada(postgres, "asistente_ayuda_permisos", sembrada: true)
{
    private const string Consultar = "asistente.consultar";

    private static readonly Guid Actor = Guid.Parse("a0000000-0000-4000-8000-000000000004");

    private static readonly string[] Abiertos =
        ["general/abierto", "general/otro-abierto", "general/abierto-tres"];

    [Fact]
    public async Task A_hidden_article_is_never_listed_in_any_position()
    {
        var (ayuda, banco, identidad) = await PrepararAsync();
        identidad.FijarPermisos(Actor, Consultar);

        // The hidden article is the best match, then three visible ones follow.
        var pregunta = ayuda.Pregunta(
            "cómo hago para encontrar la opción alfa", (1, 1.0f), (0, 0.9f), (4, 0.85f), (5, 0.8f));

        var turno = await PreguntarAsync(banco, pregunta);

        Assert.Equal(Abiertos, turno.Ayuda!.Articulos.Select(a => a.Id));
        Assert.DoesNotContain("solo-roles", Serializar(turno), StringComparison.Ordinal);
        Assert.DoesNotContain("Roles only", Serializar(turno), StringComparison.Ordinal);
        Assert.DoesNotContain("roles.ver", Serializar(turno), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Any_one_permission_of_the_article_is_enough()
    {
        var (ayuda, banco, identidad) = await PrepararAsync();
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción beta", (2, 1.0f));

        var soloPersonas = Guid.NewGuid();
        var soloAuditoria = Guid.NewGuid();
        var ninguno = Guid.NewGuid();
        identidad.FijarPermisos(soloPersonas, Consultar, "personas.ver");
        identidad.FijarPermisos(soloAuditoria, Consultar, "auditoria.ver");
        identidad.FijarPermisos(ninguno, Consultar, "tareas.ver");

        Assert.Equal(["general/uno-u-otro"], (await PreguntarAsync(banco, pregunta, soloPersonas)).Ayuda!.Articulos.Select(a => a.Id));
        Assert.Equal(["general/uno-u-otro"], (await PreguntarAsync(banco, pregunta, soloAuditoria)).Ayuda!.Articulos.Select(a => a.Id));
        Assert.Equal(ResultadoDeAyuda.SinArticulo, (await PreguntarAsync(banco, pregunta, ninguno)).Ayuda!.Resultado);
    }

    [Fact]
    public async Task The_permissions_of_the_module_apply_even_when_the_article_has_none()
    {
        var (ayuda, banco, identidad) = await PrepararAsync();
        var pregunta = ayuda.Pregunta("cómo hago para encontrar la opción gamma", (3, 1.0f));

        var sinModulo = Guid.NewGuid();
        var conModulo = Guid.NewGuid();
        identidad.FijarPermisos(sinModulo, Consultar, "tareas.ver");
        identidad.FijarPermisos(conModulo, Consultar, "sistema.estado.ver");

        Assert.Equal(ResultadoDeAyuda.SinArticulo, (await PreguntarAsync(banco, pregunta, sinModulo)).Ayuda!.Resultado);
        Assert.Equal(
            ["restringido/en-el-modulo"],
            (await PreguntarAsync(banco, pregunta, conModulo)).Ayuda!.Articulos.Select(a => a.Id));
    }

    [Fact]
    public async Task A_hidden_best_match_gives_the_response_computed_after_deleting_the_hidden_rows()
    {
        var (ayuda, banco, identidad) = await PrepararAsync();
        identidad.FijarPermisos(Actor, Consultar);
        var pregunta = ayuda.Pregunta(
            "cómo hago para encontrar la opción delta", (1, 1.0f), (0, 0.9f), (4, 0.85f), (5, 0.8f));

        var conLaOcultaPresente = Serializar(await PreguntarAsync(banco, pregunta));

        await using (var conexion = await AbrirConexionAsync())
        await using (var borrar = new Npgsql.NpgsqlCommand(
            "DELETE FROM asistente.ayuda_fragmento WHERE articulo_slug = 'solo-roles'", conexion))
        {
            Assert.True(await borrar.ExecuteNonQueryAsync(TestContext.Current.CancellationToken) > 0);
        }

        var sinLaOculta = Serializar(await PreguntarAsync(banco, pregunta));

        Assert.Equal(sinLaOculta, conLaOcultaPresente);
    }

    [Fact]
    public async Task A_hidden_only_match_and_an_out_of_corpus_question_serialise_identically()
    {
        var (ayuda, banco, identidad) = await PrepararAsync();
        identidad.FijarPermisos(Actor, Consultar);

        var soloOculta = ayuda.Pregunta("cómo hago para encontrar la opción épsilon", (1, 1.0f));
        var fueraDelCorpus = ayuda.Pregunta(
            "cómo hago para encontrar la opción zeta", (AyudaDePrueba.EjeSinArticulo, 1.0f));

        var ocultaTurno = await PreguntarAsync(banco, soloOculta);
        var ausenteTurno = await PreguntarAsync(banco, fueraDelCorpus);

        Assert.Equal(EstadoDelTurno.NoContestable, ocultaTurno.Estado);
        Assert.Equal(PoliticaDeAbstencion.TextoSinArticuloDeAyuda, ocultaTurno.Respuesta);
        Assert.Equal(Serializar(ausenteTurno), Serializar(ocultaTurno));
    }

    // ---------------------------------------------------------------------------------- support

    private async Task<(AyudaDePrueba Ayuda, BancoDelAsistente Banco, ConsultasIdentityFalsa Identidad)> PrepararAsync()
    {
        var ayuda = new AyudaDePrueba();
        var estado = await ayuda.IndexarAsync(Cadena);
        Assert.True(estado.Disponible, $"El índice de prueba no quedó listo: {estado.Actual.Motivo}.");

        var identidad = new ConsultasIdentityFalsa();
        var (basica, pii) = CadenasDeLectura();
        var banco = BancoDelAsistente.Armar(
            basica,
            pii,
            ClasificadorDeSensibilidad(),
            Apertura,
            identidadFalsa: identidad,
            carrilDeAyuda: ayuda.Carril(Cadena, estado, identidad));

        return (ayuda, banco, identidad);
    }

    private static Task<ResultadoDelTurno> PreguntarAsync(BancoDelAsistente banco, string pregunta, Guid? actor = null) =>
        banco.Capa().ResponderAsync(actor ?? Actor, null, pregunta, TestContext.Current.CancellationToken);

    /// <summary>
    /// The response as the client reads it, minus what is different on purpose in every turn: the
    /// thread, the conversation and the feedback token.
    /// </summary>
    private static string Serializar(ResultadoDelTurno turno) =>
        JsonSerializer.Serialize(
            RespuestaDelAsistente.De(turno) with { Hilo = default, Conversacion = null, ClaveDeRetroalimentacion = null },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
}
