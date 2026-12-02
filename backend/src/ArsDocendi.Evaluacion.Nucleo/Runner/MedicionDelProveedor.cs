using Microsoft.Extensions.DependencyInjection;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;

namespace ArsDocendi.Evaluacion.Nucleo.Runner;

/// <summary>
/// The provider wrappers of an evaluator run: the meter and the recorder, each one instance for the
/// whole run, built INSIDE the module's provider chain.
/// </summary>
/// <remarks>
/// The module only calls the wrapper factory when the provider base is first resolved from the
/// container, which nothing does by itself. Reading the instances right after building the container
/// finds them null, so <see cref="Resolver"/> forces that resolution first instead of trusting the
/// caller to have made a model call beforehand.
/// </remarks>
public sealed class MedicionDelProveedor
{
    private MedidorDeConsumo? _medidor;
    private GrabadorDeSalida? _grabador;

    /// <summary>The factory to pass to <c>AddAsistenteModule</c>.</summary>
    public Func<IProveedorDeModelo, IProveedorDeModelo> Envolver => interno =>
    {
        _medidor = new MedidorDeConsumo(interno);
        _grabador = new GrabadorDeSalida(_medidor);
        return _grabador;
    };

    /// <summary>Resolves the provider base so the wrappers exist, and returns them.</summary>
    public (MedidorDeConsumo Medidor, GrabadorDeSalida Grabador) Resolver(IServiceProvider raiz)
    {
        ArgumentNullException.ThrowIfNull(raiz);

        _ = raiz.GetRequiredService<ProveedorBase>();

        return (
            _medidor ?? throw new InvalidOperationException("El módulo no aplicó el envoltorio del proveedor."),
            _grabador ?? throw new InvalidOperationException("El módulo no aplicó el envoltorio del proveedor."));
    }
}
