using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Images;

namespace ArsDocendi.IntegrationTests.Infraestructura;

/// <summary>
/// The PostgreSQL image every integration test runs against: the one built from
/// <c>infra/postgres/Dockerfile</c> (PostgreSQL 18 on Alpine plus pgvector).
/// </summary>
/// <remarks>
/// Tests build it instead of pulling a tag so they exercise exactly what the hosts
/// deploy. Docker's layer cache makes every build after the first one a no-op, and
/// the build runs once per test process however many fixtures ask for it.
/// </remarks>
internal static class ImagenDePostgres
{
    private const string Nombre = "arsdocendi-postgres:test";
    private static readonly Lazy<Task<IImage>> Imagen = new(ConstruirAsync);

    public static Task<IImage> ObtenerAsync() => Imagen.Value;

    private static async Task<IImage> ConstruirAsync()
    {
        var imagen = new ImageFromDockerfileBuilder()
            .WithName(Nombre)
            .WithDockerfileDirectory(DirectorioDelDockerfile())
            .WithDockerfile("Dockerfile")
            .WithDeleteIfExists(false)
            .Build();
        await imagen.CreateAsync(CancellationToken.None);
        return imagen;
    }

    private static string DirectorioDelDockerfile()
    {
        for (var directorio = new DirectoryInfo(AppContext.BaseDirectory); directorio is not null; directorio = directorio.Parent)
        {
            var candidato = Path.Combine(directorio.FullName, "infra", "postgres");
            if (File.Exists(Path.Combine(candidato, "Dockerfile")))
            {
                return candidato;
            }
        }

        throw new DirectoryNotFoundException("infra/postgres/Dockerfile was not found above the test output directory.");
    }
}
