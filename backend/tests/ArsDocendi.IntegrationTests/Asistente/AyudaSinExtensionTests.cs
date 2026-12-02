using ArsDocendi.IntegrationTests.Infraestructura;
using ArsDocendi.Shared.Persistencia;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Asistente;
using Modules.Asistente.Infrastructure;
using Npgsql;

namespace ArsDocendi.IntegrationTests.Asistente;

/// <summary>
/// The vector extension is installed by an administrator, never by the application role (spec
/// asistente-indice-de-ayuda): a base without it still migrates, the help schema reports itself
/// absent, and the run is not final, so installing the extension later converges without manual
/// steps.
/// </summary>
public sealed class AyudaSinExtensionTests(PostgresFixture postgres)
    : ClasePostgresAislada(postgres, "asistente_ayuda_sin_extension")
{
    [Fact]
    public async Task A_base_without_the_extension_migrates_and_converges_once_the_administrator_installs_it()
    {
        var ct = TestContext.Current.CancellationToken;

        // The fixture base was provisioned as the administrator does; put it back in the shape of an
        // environment where the administrator has not installed the extension.
        await EjecutarAsync("DROP TABLE asistente.ayuda_fragmento");
        await EjecutarAsync("DROP TABLE asistente.ayuda_indice");
        await EjecutarAsync("DROP EXTENSION vector");

        // 1. Without the extension the migrator completes, the help schema is absent, and the cause
        //    vocabulary (which needs no type) is still widened.
        await Migrador().MigrarAsync(ct);

        Assert.False(await EsquemaDeAyudaPresenteAsync());
        Assert.Empty((await Migrador().ConsultarAsync(ct)).Pendientes);
        await EjecutarAsync(
            "INSERT INTO asistente.registro_analitico (pregunta, categoria, estado, dia, causa) "
            + "VALUES ('p', 'ayuda', 'no_contestable', current_date, 'ayuda_descartada')");

        // A repeated run without the extension changes nothing and fails nowhere.
        await Migrador().MigrarAsync(ct);
        Assert.False(await EsquemaDeAyudaPresenteAsync());

        // 2. The administrator installs the extension. The previous run must not count as final:
        //    the next deploy sees a pending migration.
        await EjecutarAsync("CREATE EXTENSION vector WITH SCHEMA public");

        Assert.False(await EsquemaDeAyudaPresenteAsync());
        Assert.Single((await Migrador().ConsultarAsync(ct)).Pendientes);

        // 3. The next run converges to the full schema, with no manual step, and settles.
        await Migrador().MigrarAsync(ct);

        Assert.True(await EsquemaDeAyudaPresenteAsync());
        Assert.Empty((await Migrador().ConsultarAsync(ct)).Pendientes);

        // The converged table enforces its dimension guarantee.
        await EjecutarAsync(
            "INSERT INTO asistente.ayuda_fragmento (generacion, id, modulo_slug, articulo_slug, tipo, posicion, "
            + "permisos_modulo, permisos_articulo, modelo, dimension, embedding) "
            + "VALUES (gen_random_uuid(), 'a', 'm', 'a', 'articulo', 0, '{}', '{}', 'modelo', 3, '[1,2,3]')");

        var error = await Assert.ThrowsAsync<PostgresException>(() => EjecutarAsync(
            "INSERT INTO asistente.ayuda_fragmento (generacion, id, modulo_slug, articulo_slug, tipo, posicion, "
            + "permisos_modulo, permisos_articulo, modelo, dimension, embedding) "
            + "VALUES (gen_random_uuid(), 'b', 'm', 'a', 'articulo', 0, '{}', '{}', 'modelo', 4, '[1,2,3]')"));
        Assert.Equal("23514", error.SqlState);
    }

    private async Task<bool> EsquemaDeAyudaPresenteAsync()
    {
        await using var conexion = await AbrirConexionAsync();
        return await AyudaAsistente.EsquemaPresenteAsync(conexion, TestContext.Current.CancellationToken);
    }

    private MigradorAsistente Migrador() =>
        new(Options.Create(new OpcionesAsistente
        {
            RolSoloLectura = RolSoloLectura,
            RolSoloLecturaPii = RolSoloLecturaPii,
        }),
            new CadenaDuena(Cadena),
            NullLogger<MigradorAsistente>.Instance);
}
