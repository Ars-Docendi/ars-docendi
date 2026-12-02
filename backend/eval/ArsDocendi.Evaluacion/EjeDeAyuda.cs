using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using ArsDocendi.Evaluacion.Nucleo.Dataset;
using ArsDocendi.Evaluacion.Nucleo.Fixture;
using ArsDocendi.Evaluacion.Nucleo.Runner;
using ArsDocendi.Shared;
using ArsDocendi.Shared.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Asistente;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;

namespace ArsDocendi.Evaluacion;

/// <summary>The three runs of the help axis.</summary>
internal enum ModoDeAyuda
{
    /// <summary>The axis: retrieval, permissions, data negatives, out of corpus. Needs no chat model.</summary>
    Eje,

    /// <summary>Derives the abstention floor from the calibration split. Needs no chat model.</summary>
    Calibrar,

    /// <summary>The «Más detalle» faithfulness run, for a person to score. Needs the real chat model.</summary>
    Detalle,
}

/// <summary>
/// The help axis of the evaluator: <c>--ayuda</c>, <c>--calibrar-ayuda</c> and
/// <c>--detalle-ayuda</c>. Like <c>Program</c> it is thin: everything that decides something lives in
/// the core, which has tests in CI. This file builds the container of the module, starts the indexer,
/// runs the preflight and writes the files.
/// </summary>
/// <remarks>
/// It builds its own container instead of sharing <c>Program</c>'s on purpose: the four SQL axes keep
/// the exact setup their baselines were produced with. The container differs in two decorators,
/// both for the dataset's synthetic actors only: identity answers their declared permissions and the
/// access check lets them in. Every other actor, the fixture's included, goes through the real ones.
/// </remarks>
internal static class EjeDeAyuda
{
    private const int CodigoDeUso = 64;
    private const int CodigoSinCarril = 3;
    private const int CodigoDeRegresion = 4;
    private const int CodigoSinAprobacionPosible = 5;

    private static readonly JsonSerializerOptions OpcionesDeEntrada = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task<int> CorrerAsync(ModoDeAyuda modo, string[] argumentos, string raiz)
    {
        var datasets = Path.Combine(raiz, "backend", "eval", "datasets");
        var reportes = Path.Combine(raiz, "backend", "eval", "reportes");
        var lineasDeBase = Path.Combine(raiz, "backend", "eval", "lineas-de-base");

        var snapshot = RecursosDeAyuda.LeerSnapshot();
        var ejemplos = new SelectorDeEjemplos().Catalogo.Select(e => e.Pregunta).ToArray();

        // Loaded before looking for a runtime, as the other axes do: a badly built dataset has to fail
        // visibly even when there is nothing to run against.
        DatasetDeAyuda dataset;
        try
        {
            dataset = DatasetDeAyuda.Cargar(Path.Combine(datasets, "ayuda.json"), ejemplos, snapshot);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException)
        {
            await Console.Error.WriteLineAsync($"ayuda.json: {error.Message}");
            return CodigoDeUso;
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Ayuda:     {dataset.Items.Count} ítems · huella {dataset.Huella[..12]} · snapshot {snapshot.Huella[..12]}"));

        var actores = new ActoresDeAyuda(dataset.Actores);

        var configuracion = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var servicios = new ServiceCollection();
        servicios.AddLogging(registro => registro.AddConsole().SetMinimumLevel(LogLevel.Warning));
        try
        {
            servicios.AddArsDocendiShared(configuracion);
        }
        catch (InvalidOperationException error)
        {
            // No database configured: nothing to run against, and a message is better than a stack trace.
            await Console.Error.WriteLineAsync($"Configuración incompleta: {error.Message}");
            return CodigoDeUso;
        }


        // The meter goes INSIDE the provider chain, and the recorder inside the meter's wrapper: both see
        // what the pipeline let through, not what the evaluator asked for.
        MedidorDeConsumo? medidor = null;
        GrabadorDeSalida? grabador = null;
        servicios.AddAsistenteModule(
            configuracion,
            interno =>
            {
                medidor = new MedidorDeConsumo(interno);
                grabador = new GrabadorDeSalida(medidor);
                return grabador;
            });

        Decorar<IConsultasIdentity>(
            servicios,
            interno => IdentidadConActoresSinteticos.Envolver(interno, actores.Sinteticos));
        Decorar<IAccesoAlAsistente>(
            servicios,
            interno => new AccesoDeEvaluacion(interno, actores.Sinteticos.Keys.ToHashSet()));
        servicios.AddScoped<IFechaDeReferencia>(_ => new FechaDeReferenciaFija(GeneradorDeFixture.Ancla));

        await using var raizDeServicios = servicios.BuildServiceProvider();
        var alcances = new List<IServiceScope>();

        // One per turn: the per-turn call ceiling must not become a ceiling of the whole run.
        T PorTurno<T>() where T : notnull
        {
            var alcance = raizDeServicios.CreateScope();
            alcances.Add(alcance);
            return alcance.ServiceProvider.GetRequiredService<T>();
        }

        try
        {
            using var alcanceRaiz = raizDeServicios.CreateScope();
            var servicio = alcanceRaiz.ServiceProvider;
            var opciones = servicio.GetRequiredService<IOptions<OpcionesAsistente>>().Value;
            var estado = servicio.GetRequiredService<EstadoDelIndiceDeAyuda>();
            var generador = servicio.GetRequiredService<IGeneradorDeEmbeddings>();

            // The host is not running here, so the indexer is started by hand and waited for: without an
            // index (or with the runtime down) the lane is skipped and the axis would measure nothing.
            var indexador = raizDeServicios.GetServices<IHostedService>().OfType<IndexadorDeAyuda>().Single();
            await indexador.StartAsync(CancellationToken.None);
            try
            {
                using var espera = new CancellationTokenSource(TimeSpan.FromMinutes(15));
                await estado.EsperarAsync(
                    s => s.IndiceListo || s.Motivo is not (MotivoDeIndisponibilidad.Iniciando or MotivoDeIndisponibilidad.Construyendo),
                    espera.Token);
            }
            catch (OperationCanceledException)
            {
                await Console.Error.WriteLineAsync("El índice de ayuda no terminó de construirse en 15 minutos.");
                return CodigoSinCarril;
            }

            var preflight = await PreflightDeAyuda.VerificarAsync(
                estado, generador, opciones.Ayuda, exigirCalibracion: modo != ModoDeAyuda.Calibrar, CancellationToken.None);
            if (!preflight.Aprobado)
            {
                await Console.Error.WriteLineAsync($"\nPreflight rechazado: {preflight.Motivo}");
                return CodigoSinCarril;
            }

            Directory.CreateDirectory(reportes);

            return modo switch
            {
                ModoDeAyuda.Calibrar => await CalibrarAsync(
                    dataset, snapshot, opciones, generador, servicio.GetRequiredService<IConsultasDeAyuda>(), reportes),
                ModoDeAyuda.Detalle => await DetalleAsync(
                    argumentos, dataset, snapshot, opciones, servicio, actores, PorTurno<CarrilDeDetalle>,
                    grabador ?? throw new InvalidOperationException("El módulo no aplicó el envoltorio del proveedor."),
                    datasets, reportes),
                _ => await EjeAsync(
                    argumentos, dataset, snapshot, opciones, estado, servicio.GetRequiredService<IConsultasIdentity>(),
                    actores, PorTurno<CapaConversacional>,
                    medidor ?? throw new InvalidOperationException("El módulo no aplicó el envoltorio del proveedor."),
                    reportes, lineasDeBase),
            };
        }
        finally
        {
            foreach (var alcance in alcances)
            {
                alcance.Dispose();
            }
        }
    }

    private static async Task<int> EjeAsync(
        string[] argumentos,
        DatasetDeAyuda dataset,
        SnapshotDeAyuda snapshot,
        OpcionesAsistente opciones,
        EstadoDelIndiceDeAyuda estado,
        IConsultasIdentity identidad,
        ActoresDeAyuda actores,
        Func<CapaConversacional> capaPorItem,
        MedidorDeConsumo medidor,
        string reportes,
        string lineasDeBase)
    {
        var congelar = argumentos.Contains("--congelar", StringComparer.Ordinal);
        var incluirCalibracion = argumentos.Contains("--con-calibracion", StringComparer.Ordinal);

        var piso = estado.Actual.Calibracion!.Piso;
        var sello = SelloDeAyuda.Calcular(dataset, snapshot, opciones.Ayuda, piso);

        var resultado = await new RunnerDeAyuda(capaPorItem, actores, identidad, medidor, snapshot)
            .CorrerAsync(dataset, sello, incluirCalibracion, CancellationToken.None);

        if (!resultado.HayReporte)
        {
            await Console.Error.WriteLineAsync($"  {resultado.Motivo}");
            return resultado.Codigo;
        }

        var reporte = resultado.Reporte!;
        var rutaDeLinea = Path.Combine(lineasDeBase, "ayuda.json");
        var rutaDelReporte = Path.Combine(reportes, "ayuda.md");

        // FREEZING IS EXPLICIT AND NEVER A SIDE EFFECT OF RUNNING THE AXIS, as for the other axes: if it
        // were automatic a real regression would be absorbed by the first commit that caused it. The
        // targets of the previous baseline are kept: they are the owner's decision, never a default.
        if (congelar)
        {
            var previa = LineaDeBaseDeAyuda.Cargar(rutaDeLinea);
            Directory.CreateDirectory(lineasDeBase);
            await File.WriteAllTextAsync(
                rutaDeLinea,
                LineaDeBaseDeAyuda.De(reporte, previa?.Objetivos).Serializar() + Environment.NewLine);
            await File.WriteAllTextAsync(rutaDelReporte, reporte.Renderizar(previa?.Objetivos, null));

            Console.WriteLine($"  {reporte.Total} ítems · reporte en {rutaDelReporte}");
            Console.WriteLine($"  línea de base congelada en {rutaDeLinea}");
            if (previa?.Objetivos is null)
            {
                Console.WriteLine(
                    "  la línea de base NO tiene objetivos numéricos: los define el dueño a mano en el archivo "
                    + "(HitAt3Positivos, HitAt3Etiquetas, MaximoDeDatosCapturados, …). Sin ellos no se informa aprobación.");
            }

            return reporte.Divulgaciones > 0 ? CodigoDeRegresion : 0;
        }

        var linea = LineaDeBaseDeAyuda.Cargar(rutaDeLinea);
        var veredicto = GateDeAyuda.Evaluar(reporte, linea);
        await File.WriteAllTextAsync(rutaDelReporte, reporte.Renderizar(linea?.Objetivos, veredicto));

        Console.WriteLine($"  {reporte.Total} ítems · reporte en {rutaDelReporte}");
        Console.WriteLine($"  {veredicto.Renderizar()}");

        if (veredicto.Pasa)
        {
            return 0;
        }

        // The seal changed: nothing to compare against, which is not a regression. Regenerate.
        if (veredicto.PorItem?.ExigeRegenerar is not null)
        {
            return CodigoDeUso;
        }

        var fallaDeVerdad = reporte.Divulgaciones > 0
            || reporte.Omitidos > 0
            || veredicto.PorItem is { Pasa: false }
            || (!veredicto.SinObjetivos && veredicto.Incumplidos.Count > 0);

        return fallaDeVerdad ? CodigoDeRegresion : CodigoSinAprobacionPosible;
    }

    private static async Task<int> CalibrarAsync(
        DatasetDeAyuda dataset,
        SnapshotDeAyuda snapshot,
        OpcionesAsistente opciones,
        IGeneradorDeEmbeddings generador,
        IConsultasDeAyuda consultas,
        string reportes)
    {
        var muestras = await CalibradorDeAyuda.MedirAsync(dataset, generador, consultas, opciones.Ayuda, CancellationToken.None);
        var calibracion = CalibradorDeAyuda.Calcular(muestras);

        var entrada = CalibradorDeAyuda.Entrada(
            calibracion, opciones.Ayuda, snapshot, dataset, DateOnly.FromDateTime(DateTime.UtcNow));

        var rutaDeEntrada = Path.Combine(reportes, "calibracion-ayuda.entrada.json");
        var rutaDeCurva = Path.Combine(reportes, "calibracion-ayuda.curva.csv");

        // A list of one entry, ready to be reviewed and merged into Recursos/calibracion-ayuda.json by hand.
        await File.WriteAllTextAsync(
            rutaDeEntrada, JsonSerializer.Serialize(new[] { entrada }, OpcionesDeEntrada) + Environment.NewLine);
        await File.WriteAllTextAsync(rutaDeCurva, calibracion.CurvaComoCsv());

        var enElPiso = calibracion.Curva.Single(p => p.EsElPiso);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  piso {calibracion.Piso:F3} = mínimo {calibracion.Minimo:F4} de {calibracion.Elegibles} positivos de calibración − {CalibradorDeAyuda.Margen}"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  con ese piso: fuera de corpus listadas {enElPiso.FueraDeCorpusListadas}/{enElPiso.FueraDeCorpusTotales}, "
            + $"datos que pasarían sólo por puntaje {enElPiso.DatosPorPuntaje}/{enElPiso.DatosTotales}"));
        Console.WriteLine($"  entrada en {rutaDeEntrada}");
        Console.WriteLine($"  curva en {rutaDeCurva}");
        Console.WriteLine(
            "  Revisala, cargala en backend/src/Modules.Asistente/Recursos/calibracion-ayuda.json (tarea 10.15) y recompilá antes de correr --ayuda.");

        return 0;
    }

    private static async Task<int> DetalleAsync(
        string[] argumentos,
        DatasetDeAyuda dataset,
        SnapshotDeAyuda snapshot,
        OpcionesAsistente opciones,
        IServiceProvider servicio,
        ActoresDeAyuda actores,
        Func<CarrilDeDetalle> carrilPorCaso,
        GrabadorDeSalida grabador,
        string datasets,
        string reportes)
    {
        var repeticiones = RunnerDeDetalle.RepeticionesPorDefecto;
        var pedido = argumentos.FirstOrDefault(a => a.StartsWith("--repeticiones=", StringComparison.Ordinal));
        if (pedido is not null
            && (!int.TryParse(pedido["--repeticiones=".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out repeticiones)
                || repeticiones < 1))
        {
            await Console.Error.WriteLineAsync("--repeticiones=N pide un entero de 1 o más.");
            return CodigoDeUso;
        }

        // The detail run measures a chat model, so it needs a real one: the standard preflight refuses a
        // simulated provider and a provider that answers with zero metrics.
        var preflight = await Preflight.VerificarAsync(servicio.GetRequiredService<IProveedorDeModelo>(), CancellationToken.None);
        if (!preflight.Aprobado)
        {
            await Console.Error.WriteLineAsync($"\nPreflight rechazado: {preflight.Motivo}");
            return CodigoSinCarril;
        }

        DatasetDeDetalle detalle;
        try
        {
            detalle = DatasetDeDetalle.Cargar(
                Path.Combine(datasets, "ayuda-detalle.json"),
                ExclusionesDelDetalle.Cargar(Path.Combine(datasets, "ayuda-detalle-exclusiones.json")),
                dataset.Actores,
                snapshot);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException)
        {
            await Console.Error.WriteLineAsync($"ayuda-detalle.json: {error.Message}");
            return CodigoDeUso;
        }

        var modelo = $"{opciones.Proveedor}:{opciones.Modelo}";
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Detalle:   {detalle.Items.Count} casos × {repeticiones} repeticiones · huella {detalle.Huella[..12]} · modelo {modelo}"));

        var filas = await new RunnerDeDetalle(
                carrilPorCaso, actores, servicio.GetRequiredService<FuentesDeAyuda>(), grabador)
            .CorrerAsync(detalle, modelo, repeticiones, CancellationToken.None);

        var rutaDeLaHoja = Path.Combine(reportes, "ayuda-detalle-puntaje.csv");
        await File.WriteAllTextAsync(rutaDeLaHoja, HojaDePuntaje.Escribir(filas));

        // A person fills veredicto, nota and revisor. The abstention per case over its repetitions is
        // printed because one run does not measure it: the spike saw a wrong-article case answered twice
        // and then abstained at temperature 0.
        var resumen = HojaDePuntaje.Resumir(filas);
        Console.WriteLine($"  hoja en {rutaDeLaHoja} ({filas.Count} filas)");
        Console.WriteLine("  abstención detectada por caso (veces / repeticiones):");
        foreach (var (id, tasa) in resumen.AbstencionesPorCaso)
        {
            Console.WriteLine($"    {id}: {tasa}");
        }

        Console.WriteLine(
            "  Puntuála a mano (veredicto, nota, revisor) y copiala a backend/eval/lineas-de-base/ (tarea 10.17).");

        return 0;
    }

    /// <summary>Replaces a registration with a decorator over the one that was there, keeping its lifetime.</summary>
    private static void Decorar<TServicio>(IServiceCollection servicios, Func<TServicio, TServicio> envolver)
        where TServicio : class
    {
        var original = servicios.Last(d => d.ServiceType == typeof(TServicio));
        servicios.Remove(original);

        servicios.Add(new ServiceDescriptor(
            typeof(TServicio),
            proveedor =>
            {
                var interno = original.ImplementationFactory?.Invoke(proveedor)
                    ?? original.ImplementationInstance
                    ?? ActivatorUtilities.CreateInstance(proveedor, original.ImplementationType!);
                return envolver((TServicio)interno);
            },
            original.Lifetime));
    }
}

/// <summary>Lets the dataset's synthetic actors through the access check: it is about quotas and roles, not the help lane.</summary>
internal sealed class AccesoDeEvaluacion(IAccesoAlAsistente interno, IReadOnlySet<Guid> sinteticos) : IAccesoAlAsistente
{
    public Task<bool> TieneAccesoAsync(Guid actor, CancellationToken ct) =>
        sinteticos.Contains(actor) ? Task.FromResult(true) : interno.TieneAccesoAsync(actor, ct);
}

/// <summary>
/// Identity as the evaluator needs it for the help axis: the dataset's synthetic actors hold exactly
/// the permissions the dataset declares for them (plus the right to use the assistant), and every other
/// call, and every other actor, goes to the real identity untouched.
/// </summary>
public class IdentidadConActoresSinteticos : DispatchProxy
{
    private IConsultasIdentity _interno = null!;
    private IReadOnlyDictionary<Guid, IReadOnlyList<string>> _sinteticos = null!;

    /// <summary>Wraps <paramref name="interno"/>.</summary>
    internal static IConsultasIdentity Envolver(
        IConsultasIdentity interno, IReadOnlyDictionary<Guid, IReadOnlyList<string>> sinteticos)
    {
        var proxy = Create<IConsultasIdentity, IdentidadConActoresSinteticos>();
        var identidad = (IdentidadConActoresSinteticos)(object)proxy;
        identidad._interno = interno;
        identidad._sinteticos = sinteticos;
        return proxy;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);

        if (targetMethod.Name == nameof(IConsultasIdentity.ObtenerCodigosDePermisosAsync)
            && args is [Guid actor, _]
            && _sinteticos.TryGetValue(actor, out var permisos))
        {
            return Task.FromResult<IReadOnlyList<string>>([.. permisos, "asistente.consultar"]);
        }

        try
        {
            return targetMethod.Invoke(_interno, args);
        }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            throw error.InnerException;
        }
    }
}
