using Microsoft.Extensions.Logging;
using ArsDocendi.Shared.Identity;
using ArsDocendi.Shared.Persistencia;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Asistente;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;

namespace ArsDocendi.IntegrationTests.Infraestructura;

/// <summary>Arma la capa conversacional completa con un proveedor guionado.</summary>
internal sealed class BancoDelAsistente
{
    public required Func<CapaConversacional> Fabrica { get; init; }

    /// <summary>El proveedor guionado, con el registro de lo que se le pidió.</summary>
    public required ProveedorGuionado Proveedor { get; init; }

    /// <summary>El almacén de hilos, compartido entre turnos.</summary>
    public required IAlmacenDeHilos Hilos { get; init; }

    /// <summary>El breaker, compartido entre turnos.</summary>
    public required BreakerDelProveedor Breaker { get; init; }

    /// <summary>La cuota, compartida entre turnos.</summary>
    public required ICuotaDelActor Cuota { get; init; }

    /// <summary>El tope organizacional, compartido entre turnos.</summary>
    public required IPresupuestoOrganizacional PresupuestoOrganizacional { get; init; }

    /// <summary>El candado de turno en curso, compartido entre turnos.</summary>
    public required ICandadoDelTurno CandadoDelTurno { get; init; }

    /// <summary>El modo mantenimiento, compartido entre turnos.</summary>
    public required IDisponibilidadDelModulo DisponibilidadDelModulo { get; init; }

    /// <summary>Identidad falsa, para fijar permisos/roles por actor.</summary>
    public required ConsultasIdentityFalsa Identidad { get; init; }

    /// <summary>El catálogo de capacidades, compartido entre turnos.</summary>
    public required ICatalogoDeCapacidades Capacidades { get; init; }

    /// <summary>La configuración con la que se armó.</summary>
    public required OpcionesAsistente Opciones { get; init; }

    /// <summary>El registro del turno, sea el de memoria o el real.</summary>
    public required IRegistroDelTurno Registro { get; init; }

    /// <summary>El escritor del historial propio, sea el de memoria o el real.</summary>
    public required IRegistroDeHistorial Historial { get; init; }

    /// <summary>
    /// The feedback token store, shared across turns — the same instance the registered turn used
    /// to mint its token, so a test can build a feedback endpoint call against a token that is actually live.
    /// </summary>
    public required IValidezDeRetroalimentacion ValidezDeRetroalimentacion { get; init; }

    /// <summary>Un turno nuevo, con su propio contador de llamadas.</summary>
    public CapaConversacional Capa() => Fabrica();

    /// <summary>Arma el banco contra una base de prueba.</summary>
    public static BancoDelAsistente Armar(
        CadenaSoloLectura basica,
        CadenaSoloLecturaPii conDatosPersonales,
        IClasificadorDeSensibilidad clasificador,
        AperturaDeLectura apertura,
        OpcionesAsistente? configuracion = null,
        IAlmacenDeHilos? hilos = null,
        TimeProvider? reloj = null,
        ProveedorGuionado? proveedor = null,
        IRegistroDelTurno? registro = null,
        IRegistroDeHistorial? historial = null,
        IValidezDeRetroalimentacion? validezDeRetroalimentacionCompartida = null,
        Func<IProveedorDeModelo, IProveedorDeModelo>? envolver = null,
        IResolutorDeVinculos? vinculos = null,
        IProveedorDeFichas? fichas = null,
        ILogger<CapaConversacional>? logCapa = null,
        int cupoDiario = 0,
        decimal topeOrganizacional = 0,
        DisponibilidadDelModuloFalsa? disponibilidadDelModuloFalsa = null,
        ConsultasIdentityFalsa? identidadFalsa = null,
        IAccesoAlAsistente? acceso = null,
        CarrilDeAyuda? carrilDeAyuda = null,
        Func<IProveedorDeModelo, CarrilDeDetalle>? carrilDeDetalle = null,
        params string[] guion)
    {
        var valores = configuracion ?? new OpcionesAsistente();
        var opciones = Options.Create(valores);
        var elReloj = reloj ?? TimeProvider.System;
        var elProveedor = proveedor ?? new ProveedorGuionado(guion);

        // Sin adaptador compuesto, igual que el módulo sin el Host: los turnos
        // responden y no ofrecen vínculos. Un test que quiera vínculos pasa el suyo.
        var losVinculos = vinculos ?? new SinVinculos();
        var lasFichas = fichas ?? new SinFichas();

        // El envoltorio permite meter un medidor entre el guionado y el pipeline.
        var visto = envolver is null ? (IProveedorDeModelo)elProveedor : envolver(elProveedor);

        var breaker = new BreakerDelProveedor(
            opciones, elReloj, NullLogger<BreakerDelProveedor>.Instance);

        var cuota = new CuotaDeActorFalsa(cupoDiario, elReloj);
        var presupuestoOrganizacional = new PresupuestoOrganizacionalFalso(topeOrganizacional);
        var candadoDelTurno = new CandadoDelTurnoFalso();
        var disponibilidadDelModulo = disponibilidadDelModuloFalsa ?? new DisponibilidadDelModuloFalsa();
        var identidad = identidadFalsa ?? new ConsultasIdentityFalsa();
        var disponibilidad = new DisponibilidadDelModeloReal(
            acceso ?? new AccesoAlAsistenteFalso(), cuota, presupuestoOrganizacional, disponibilidadDelModulo, breaker);
        var losHilos = hilos ?? new AlmacenDeHilosEnMemoria(opciones, elReloj);
        var elRegistro = registro ?? new RegistroEnMemoria();
        var elHistorial = historial ?? new HistorialEnMemoria();
        // Reemplazo (design.md D9 de asistente-rediseno-v3): un test que verifica la revocación del
        // token viejo necesita que las dos llamadas — la que lo mintea y la que lo reemplaza —
        // consulten el MISMO almacén, igual que ya pasa en producción (un singleton del proceso).
        var validezDeRetroalimentacion =
            validezDeRetroalimentacionCompartida ?? new ValidezDeRetroalimentacionEnMemoria(opciones);

        // El índice se comparte entre turnos, igual que en producción: es un caché,
        // y uno por turno no cachearía nada.
        var indice = new IndiceDeEntidades(apertura);

        // El catálogo de capacidades también se comparte: cachea por rol, y uno por
        // turno no cachearía nada.
        var catalogo = new CatalogoDeCapacidades(
            apertura,
            new ConsultorDeAlcance(apertura),
            new SelectorDeEjemplos(),
            new CacheDeCapacidades(),
            disponibilidad,
            disponibilidadDelModulo,
            cuota,
            identidad,
            NullLogger<CatalogoDeCapacidades>.Instance);

        return new BancoDelAsistente
        {
            Proveedor = elProveedor,
            Hilos = losHilos,
            Breaker = breaker,
            Cuota = cuota,
            PresupuestoOrganizacional = presupuestoOrganizacional,
            CandadoDelTurno = candadoDelTurno,
            DisponibilidadDelModulo = disponibilidadDelModulo,
            Identidad = identidad,
            Capacidades = catalogo,
            Opciones = valores,
            Registro = elRegistro,
            Historial = elHistorial,
            ValidezDeRetroalimentacion = validezDeRetroalimentacion,
            Fabrica = () =>
            {
                var contador = new ContadorDeLlamadasDelTurno(valores.MaximoDeLlamadasPorTurno);

                var conBreaker = new ProveedorConBreaker(
                    visto,
                    breaker,
                    TimeSpan.FromSeconds(valores.TimeoutDeLlamadaSegundos),
                    elReloj);

                var conTecho = new ProveedorConTechoDeLlamadas(conBreaker, contador);

                var carril = ArmarCarrilSql(
                    basica,
                    conDatosPersonales,
            apertura,
                    new EjecutorDeConsulta(apertura,clasificador, opciones),
                    conTecho,
                    contador,
                    opciones,
                    catalogo,
                    NullLogger<CarrilSql>.Instance);

                return new CapaConversacional(
                    losHilos,
                    indice,
                    new ReescritorDePreguntas(conTecho, Options.Create(new OpcionesAsistente())),
                    carril,
                    catalogo,
                    conTecho,
                    elRegistro,
                    elHistorial,
                    validezDeRetroalimentacion,
                    disponibilidad,
                    disponibilidadDelModulo,
                    identidad,
                    cuota,
                    presupuestoOrganizacional,
                    candadoDelTurno,
                    losVinculos,
                    lasFichas,
                    // Unless a test brings a lane that can run, the lane is the one a deployment without
                    // an index has: the index state never leaves its initial value, so it is skipped.
                    carrilDeAyuda ?? CarrilDeAyudaSinIndice(identidad),
                    // The detail lane takes the same chain as every other call of the turn, so the
                    // test bank builds it per turn; without one it has no index to read.
                    carrilDeDetalle?.Invoke(conTecho) ?? CarrilDeDetalleSinIndice(conTecho, identidad),
                    contador,
                    opciones,
                    elReloj,
                    logCapa ?? NullLogger<CapaConversacional>.Instance);
            },
        };
    }

    /// <summary>A help lane whose index is not ready: every captured question skips it.</summary>
    internal static CarrilDeAyuda CarrilDeAyudaSinIndice(IConsultasIdentity identidad) =>
        new(
            new EstadoDelIndiceDeAyuda(),
            new GeneradorDeEmbeddingsDePrueba(),
            new ConsultasDeAyudaQueNoSeUsan(),
            new FuentesDeAyuda(RecursosDeAyuda.LeerSnapshot, RecursosDeAyuda.LeerCalibracion),
            identidad,
            NullLogger<CarrilDeAyuda>.Instance);

    /// <summary>A detail lane with no index behind it: a test that asks for detail brings its own.</summary>
    internal static CarrilDeDetalle CarrilDeDetalleSinIndice(IProveedorDeModelo conTecho, IConsultasIdentity identidad) =>
        new(
            conTecho,
            new ConsultasDeAyudaQueNoSeUsan(),
            new FuentesDeAyuda(RecursosDeAyuda.LeerSnapshot, RecursosDeAyuda.LeerCalibracion),
            identidad,
            Options.Create(new OpcionesAsistente()),
            NullLogger<CarrilDeDetalle>.Instance);

    private sealed class ConsultasDeAyudaQueNoSeUsan : IConsultasDeAyuda
    {
        public Task<bool> EsVisibleAsync(
            string moduloSlug, string articuloSlug, IReadOnlyList<string> permisos, CancellationToken ct) =>
            throw new InvalidOperationException("The help index is not ready: the lane must not query.");

        public Task<IReadOnlyList<CandidatoDeAyuda>> BuscarAsync(BusquedaDeAyuda busqueda, CancellationToken ct) =>
            throw new InvalidOperationException("The help index is not ready: the lane must not query.");
    }

    /// <summary>
    /// La fecha contra la que resuelven «el año pasado», «este cuatrimestre» y demás.
    /// </summary>
    internal static readonly DateOnly FechaDeReferencia = new(2026, 8, 25);

    /// <summary>
    /// Arma el grafo del carril SQL: generador, ejecutor, alcance, redactor, ejemplos y cobertura.
    /// </summary>
    internal static CarrilSql ArmarCarrilSql(
        CadenaSoloLectura basica,
        CadenaSoloLecturaPii conDatosPersonales,
        AperturaDeLectura apertura,
        IEjecutorDeConsulta ejecutor,
        IProveedorDeModelo conTecho,
        ContadorDeLlamadasDelTurno contador,
        IOptions<OpcionesAsistente> opcionesDelGenerador,
        ICatalogoDeCapacidades? capacidades = null,
        ILogger<CarrilSql>? log = null,
        CacheDeConsultasGeneradas? cache = null,
        IOptions<OpcionesAsistente>? opcionesDelRedactor = null,
        CarrilDelPlan? plan = null,
        IEnmascaradoDelTurno? enmascarado = null,
        IConsultorDeCobertura? cobertura = null) =>
        new(
            new GeneradorDeSql(
                new ProveedorDeEsquema(apertura),
                new SelectorDeEjemplos(),
                conTecho,
                new FechaDeReferenciaFija(FechaDeReferencia),
                opcionesDelGenerador,
                NullLogger<GeneradorDeSql>.Instance,
                cache),
            ejecutor,
            new ConsultorDeAlcance(apertura),
            new RedactorDeRespuesta(conTecho, opcionesDelRedactor ?? Options.Create(new OpcionesAsistente())),
            cobertura ?? new ConsultorDeCobertura(apertura),
            new BuscadorDeMenciones(apertura),
            contador,
            // Un catálogo real por omisión, sobre la misma base: un test que no pasa el suyo sigue
            // pudiendo ejercitar un rechazo con áreas, en vez de forzar a cada llamador a construir uno a mano.
            capacidades ?? new CatalogoDeCapacidades(
                apertura,
                new ConsultorDeAlcance(apertura),
                new SelectorDeEjemplos(),
                new CacheDeCapacidades(),
                new DisponibilidadDelModeloReal(
                    new AccesoAlAsistenteFalso(),
                    new CuotaDeActorFalsa(0, TimeProvider.System),
                    new PresupuestoOrganizacionalFalso(0),
                    new DisponibilidadDelModuloFalsa(),
                    new BreakerDelProveedor(
                        opcionesDelGenerador, TimeProvider.System, NullLogger<BreakerDelProveedor>.Instance)),
                new DisponibilidadDelModuloFalsa(),
                new CuotaDeActorFalsa(0, TimeProvider.System),
                new ConsultasIdentityFalsa(),
                NullLogger<CatalogoDeCapacidades>.Instance),
            opcionesDelRedactor ?? Options.Create(new OpcionesAsistente()),
            log ?? NullLogger<CarrilSql>.Instance,
            // Unit-level default: the environment decides, as it did before the
            // runtime selection. The real composition is tested through DI.
            enmascarado ?? new EnmascaradoDelEntorno(opcionesDelRedactor ?? Options.Create(new OpcionesAsistente())),
            plan);

    internal sealed class EnmascaradoDelEntorno(IOptions<OpcionesAsistente> opciones) : IEnmascaradoDelTurno
    {
        public Task<bool> RedaccionSinEnmascararAsync(CancellationToken ct) =>
            Task.FromResult(opciones.Value.RedaccionSinEnmascararVigente);
    }
}
