using ArsDocendi.Evaluacion.Nucleo.Runner;
using ArsDocendi.IntegrationTests.Infraestructura;
using ArsDocendi.Shared;
using ArsDocendi.Shared.Persistencia;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Asistente;
using Modules.Asistente.Application;

namespace ArsDocendi.IntegrationTests.Evaluacion;

/// <summary>
/// The wiring the help axis CLI relies on: the meter and the recorder must exist right after the
/// container is built, with no model call made. The CLI aborted with «El módulo no aplicó el envoltorio
/// del proveedor» because the module only runs the wrapper factory when the provider is first resolved.
/// </summary>
public sealed class MedicionDelProveedorTests
{
    [Fact]
    public void The_wrappers_exist_before_any_model_call_and_sit_inside_the_provider_chain()
    {
        var configuracion = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{CadenaDuena.Clave}"] =
                "Host=arsdocendi-postgres;Port=5432;Database=arsdocendi_pr_123;Username=app_pr_123;Password=x",
        }).Build();

        var medicion = new MedicionDelProveedor();
        var servicios = new ServiceCollection();
        servicios.AddLogging();
        servicios.AddArsDocendiShared(configuracion);
        servicios.AddAsistenteModule(configuracion, medicion.Envolver);
        servicios.SinSeleccionGuardada();

        using var raiz = servicios.BuildServiceProvider();

        var (medidor, grabador) = medicion.Resolver(raiz);

        Assert.NotNull(medidor);
        Assert.NotNull(grabador);
        Assert.Equal(medidor.Nombre, grabador.Nombre);
    }
}
