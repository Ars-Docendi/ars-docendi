using System.Text.Json;
using ArsDocendi.Shared.Persistencia;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Asistente;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;

namespace ArsDocendi.IntegrationTests.Infraestructura;

/// <summary>
/// A small Help Center corpus, an embedding generator that places every fragment where the test
/// wants it, and the machinery to index it and build a lane over it. Vectors are built by hand
/// (one axis per article), so similarities are exact and no model is involved.
/// </summary>
internal sealed class AyudaDePrueba
{
    public const string Modelo = "modelo-de-prueba";
    public const int Dimension = 32;
    public const double Piso = 0.3;

    /// <summary>The articles, in axis order: article <c>i</c> sits on axis <c>i</c>.</summary>
    public static readonly string[] Articulos =
    [
        "general/abierto",            // 0: nobody is excluded
        "general/solo-roles",         // 1: needs roles.ver
        "general/uno-u-otro",         // 2: needs auditoria.ver OR personas.ver
        "restringido/en-el-modulo",   // 3: no article permission, but the module needs sistema.estado.ver
        "general/otro-abierto",       // 4: nobody is excluded
        "general/abierto-tres",       // 5: nobody is excluded
    ];

    /// <summary>First axis never used by any article: a question there matches nothing.</summary>
    public const int EjeSinArticulo = 30;

    private readonly Dictionary<string, float[]> _preguntas = new(StringComparer.Ordinal);

    public AyudaDePrueba(double piso = Piso, bool conCalibracion = true)
    {
        Snapshot = SnapshotDeAyuda.Interpretar(CorpusJson());
        Fuentes = new FuentesDeAyuda(
            Snapshot,
            new CalibracionDeAyuda(conCalibracion
                ?
                [
                    new EntradaDeCalibracionDeAyuda(
                        Modelo, "revision-de-prueba", Dimension, ReglaDeFragmentos.Version, piso, 0.03,
                        "prueba", Snapshot.Huella, "prueba", "2026-12-02"),
                ]
                : []));

        var ejePorTexto = Fuentes.Fragmentos.ToDictionary(
            f => f.Texto,
            f => (Eje: Array.IndexOf(Articulos, $"{f.ModuloSlug}/{f.ArticuloSlug}"), Ruido: f.Id.GetHashCode(StringComparison.Ordinal)),
            StringComparer.Ordinal);

        Generador = new GeneradorDeEmbeddingsDePrueba(Dimension, Modelo)
        {
            Vectores = texto =>
            {
                if (_preguntas.TryGetValue(texto, out var vector))
                {
                    return vector;
                }

                // A fragment: its article's axis plus a little noise on a private axis.
                var (eje, ruido) = ejePorTexto[texto];
                var v = new float[Dimension];
                v[eje] = 1f;
                v[16 + (Math.Abs(ruido) % 8)] = 0.05f;
                return Normalizar(v);
            },
        };
    }

    public SnapshotDeAyuda Snapshot { get; }

    public FuentesDeAyuda Fuentes { get; }

    public GeneradorDeEmbeddingsDePrueba Generador { get; }

    /// <summary>Declares what a question embeds to: weights by article index (or axis).</summary>
    public string Pregunta(string texto, params (int Eje, float Peso)[] pesos)
    {
        var v = new float[Dimension];
        foreach (var (eje, peso) in pesos)
        {
            v[eje] = peso;
        }

        _preguntas[texto] = Normalizar(v);
        return texto;
    }

    public OpcionesAsistente Opciones() => new()
    {
        Ayuda =
        {
            UrlDeEmbeddings = "http://127.0.0.1:1",
            ModeloDeEmbeddings = Modelo,
            RevisionDelModelo = "revision-de-prueba",
            DimensionDeEmbeddings = Dimension,
        },
    };

    /// <summary>Builds the index in the given database and returns the state the lane reads.</summary>
    public async Task<EstadoDelIndiceDeAyuda> IndexarAsync(string cadena, OpcionesAsistente? opciones = null)
    {
        var estado = new EstadoDelIndiceDeAyuda();
        var indexador = new IndexadorDeAyuda(
            Generador,
            Options.Create(opciones ?? Opciones()),
            new CadenaDuena(cadena),
            estado,
            Fuentes,
            TimeProvider.System,
            NullLogger<IndexadorDeAyuda>.Instance);

        using var limite = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limite.CancelAfter(TimeSpan.FromSeconds(60));

        await indexador.StartAsync(limite.Token);
        try
        {
            await estado.EsperarAsync(s => s.IndiceListo || s.Motivo is not (MotivoDeIndisponibilidad.Iniciando or MotivoDeIndisponibilidad.Construyendo), limite.Token);
        }
        finally
        {
            await indexador.StopAsync(CancellationToken.None);
        }

        return estado;
    }

    public CarrilDeAyuda Carril(string cadena, EstadoDelIndiceDeAyuda estado, ArsDocendi.Shared.Identity.IConsultasIdentity identidad) =>
        new(
            estado,
            Generador,
            new ConsultasDeAyuda(new CadenaDuena(cadena)),
            Fuentes,
            identidad,
            NullLogger<CarrilDeAyuda>.Instance);

    /// <summary>The «Más detalle» lane over the same index and corpus, for a bank that builds it per turn.</summary>
    public Func<IProveedorDeModelo, CarrilDeDetalle> Detalle(
        string cadena, ArsDocendi.Shared.Identity.IConsultasIdentity identidad) =>
        conTecho => new CarrilDeDetalle(
            conTecho,
            new ConsultasDeAyuda(new CadenaDuena(cadena)),
            Fuentes,
            identidad,
            Options.Create(new OpcionesAsistente()),
            NullLogger<CarrilDeDetalle>.Instance);

    private static float[] Normalizar(float[] v)
    {
        var norma = (float)Math.Sqrt(v.Sum(x => x * x));
        return [.. v.Select(x => x / norma)];
    }

    private static string CorpusJson()
    {
        object Articulo(string modulo, string slug, string titulo, string[] permisos) => new
        {
            slug,
            moduloSlug = modulo,
            titulo,
            ruta = $"/ayuda/{modulo}/{slug}",
            resumen = $"Summary of {titulo}.",
            introduccion = $"Introduction to {titulo}.",
            permisos,
            palabrasClave = new[] { slug },
            pasos = new[]
            {
                new { ancla = "paso-1", titulo = $"First step of {titulo}", cuerpo = $"Body of the first step of {titulo}.", nota = (object?)null },
                new { ancla = "paso-2", titulo = $"Second step of {titulo}", cuerpo = $"Body of the second step of {titulo}.", nota = (object?)null },
            },
            despues = (object?)null,
            preguntas = new[] { new { pregunta = $"A question about {titulo}?", respuesta = $"The answer about {titulo}." } },
        };

        return JsonSerializer.Serialize(new
        {
            modulos = new object[]
            {
                new { slug = "general", titulo = "General", permisos = Array.Empty<string>() },
                new { slug = "restringido", titulo = "Restringido", permisos = new[] { "sistema.estado.ver" } },
            },
            articulos = new[]
            {
                Articulo("general", "abierto", "Open article", []),
                Articulo("general", "solo-roles", "Roles only article", ["roles.ver"]),
                Articulo("general", "uno-u-otro", "Either permission article", ["auditoria.ver", "personas.ver"]),
                Articulo("restringido", "en-el-modulo", "Restricted module article", []),
                Articulo("general", "otro-abierto", "Another open article", []),
                Articulo("general", "abierto-tres", "Third open article", []),
            },
        });
    }
}
