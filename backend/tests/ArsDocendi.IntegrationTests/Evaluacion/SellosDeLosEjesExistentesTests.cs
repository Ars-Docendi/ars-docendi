using System.Security.Cryptography;
using ArsDocendi.Evaluacion.Nucleo.Fixture;
using ArsDocendi.Evaluacion.Nucleo.Runner;
using ArsDocendi.IntegrationTests.Infraestructura;
using Microsoft.Extensions.Options;
using Modules.Asistente;
using Modules.Asistente.Infrastructure;
using Npgsql;

namespace ArsDocendi.IntegrationTests.Evaluacion;

/// <summary>
/// Adding the help lane and its axis leaves the seals of the four SQL axes valid
/// (spec asistente-gate-de-regresion «Adding the help axis leaves the SQL-axis seals and baselines
/// valid»): the committed baselines were sealed with the dataset, the fixture and the schema prefix,
/// and none of those inputs moved.
/// </summary>
public sealed class SellosDeLosEjesExistentesTests(PostgresFixture postgres)
    : ClasePostgresAislada(postgres, "eval_sellos")
{
    private static readonly string[] Ejes = ["capacidad", "robustez", "dialogo", "social"];

    [Fact]
    public void The_dataset_and_fixture_hashes_of_every_existing_baseline_are_the_ones_recomputed_now()
    {
        var fixture = new GeneradorDeFixture().Huella();

        foreach (var eje in Ejes)
        {
            var linea = Linea(eje);
            var dataset = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Datasets.Ruta($"{eje}.json"))));

            Assert.Equal(linea.Sello.Dataset, dataset);
            Assert.Equal(linea.Sello.Fixture, fixture);
        }
    }

    [Fact]
    public async Task The_schema_block_the_sql_axes_seal_never_mentions_the_help_tables()
    {
        // The SQL axes' prefix hash is the hash of the system prompt's schema block, read from the
        // database as the read-only role sees it. Both read-only roles are denied the help tables, so
        // the block cannot contain them and adding the help index cannot move that hash. (Checked once
        // against the commit before this change: same block text, same hash.) The prefix hash in the
        // committed baselines is not recomputed here: it depends on the database the operator ran
        // against, and the on-demand run of task 1.10 is the evidence for it.
        await using (var conexion = new NpgsqlConnection(Cadena))
        {
            await conexion.OpenAsync(TestContext.Current.CancellationToken);
            await using var comando = new NpgsqlCommand(new GeneradorDeFixture().Generar(), conexion) { CommandTimeout = 60 };
            await comando.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var esquema = await new ProveedorDeEsquema(Apertura, Options.Create(new OpcionesAsistente()))
            .ObtenerAsync(conDatosPersonales: false, TestContext.Current.CancellationToken);

        Assert.DoesNotContain("ayuda_indice", esquema.Prefijo, StringComparison.Ordinal);
        Assert.DoesNotContain("ayuda_fragmento", esquema.Prefijo, StringComparison.Ordinal);
    }

    private static LineaDeBase Linea(string eje) =>
        LineaDeBase.Interpretar(File.ReadAllText(
            Path.Combine(RaizRepositorio.Ruta(), "backend", "eval", "lineas-de-base", $"{eje}.json")));
}
