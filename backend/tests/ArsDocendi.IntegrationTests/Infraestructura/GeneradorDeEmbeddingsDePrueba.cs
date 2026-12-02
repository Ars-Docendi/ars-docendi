using System.Security.Cryptography;
using System.Text;
using Modules.Asistente.Application;

namespace ArsDocendi.IntegrationTests.Infraestructura;

/// <summary>
/// Embedding generator for tests: no network and no model, so CI never downloads one. The vector
/// of a text is chosen by the test (<see cref="Vectores"/>) or, by default, derived from the text
/// itself, so the same text always maps to the same unit vector and tests control similarity
/// exactly.
/// </summary>
internal sealed class GeneradorDeEmbeddingsDePrueba(
    int dimension = 8, string modelo = "modelo-de-prueba", string? revision = null) : IGeneradorDeEmbeddings
{
    private readonly Lock _candado = new();
    private readonly List<string> _textosDePasajes = [];
    private readonly List<string> _consultas = [];
    private int _lotes;
    private int _consultasHechas;

    /// <summary>Chooses the vector of a text; returning null falls back to the default derivation.</summary>
    public Func<string, float[]?>? Vectores { get; set; }

    /// <summary>Decides, by the ordinal of the passage batch (1-based, across attempts), whether it fails.</summary>
    public Func<int, bool>? FallarEnElLote { get; set; }

    /// <summary>Makes every call fail as if the runtime were down.</summary>
    public bool Caido { get; set; }

    /// <summary>Makes every question embedding fail with this reason (the passage path is unaffected).</summary>
    public MotivoDeFalloDeEmbeddings? FalloDeLaConsulta { get; set; }

    /// <summary>The model identifier the fake runtime reports.</summary>
    public string Modelo { get; set; } = modelo;

    /// <summary>The revision the fake runtime reports (null: started without a pinned revision).</summary>
    public string? Revision { get; set; } = revision;

    /// <summary>How many passage batches were requested.</summary>
    public int LotesDePasajes
    {
        get
        {
            lock (_candado)
            {
                return _lotes;
            }
        }
    }

    /// <summary>How many questions were embedded.</summary>
    public int Consultas
    {
        get
        {
            lock (_candado)
            {
                return _consultasHechas;
            }
        }
    }

    /// <summary>Every passage text received, in order.</summary>
    public IReadOnlyList<string> TextosDePasajes
    {
        get
        {
            lock (_candado)
            {
                return [.. _textosDePasajes];
            }
        }
    }

    public Task<float[]> GenerarConsultaAsync(string texto, CancellationToken ct)
    {
        lock (_candado)
        {
            _consultasHechas++;
            _consultas.Add(texto);
        }

        if (FalloDeLaConsulta is { } motivo)
        {
            throw new FalloDeEmbeddingsException(motivo, $"Falla simulada de la consulta ({motivo}).");
        }

        return Task.FromResult(Elegir(texto));
    }

    public Task<IReadOnlyList<float[]>> GenerarPasajesAsync(IReadOnlyList<string> textos, CancellationToken ct)
    {
        int lote;
        lock (_candado)
        {
            lote = ++_lotes;
            _textosDePasajes.AddRange(textos);
        }

        if (Caido || FallarEnElLote?.Invoke(lote) == true)
        {
            throw new FalloDeEmbeddingsException(
                MotivoDeFalloDeEmbeddings.Runtime, $"Falla simulada en el lote {lote}.");
        }

        return Task.FromResult<IReadOnlyList<float[]>>([.. textos.Select(Elegir)]);
    }

    public Task<InfoDelRuntimeDeEmbeddings> ConsultarInfoAsync(CancellationToken ct) =>
        Caido
            ? throw new FalloDeEmbeddingsException(MotivoDeFalloDeEmbeddings.Runtime, "Runtime caído simulado.")
            : Task.FromResult(new InfoDelRuntimeDeEmbeddings(Modelo, Revision));

    private float[] Elegir(string texto) => Vectores?.Invoke(texto) ?? Derivar(texto, dimension);

    /// <summary>A deterministic unit vector for a text.</summary>
    internal static float[] Derivar(string texto, int dimension)
    {
        var vector = new float[dimension];
        var semilla = SHA256.HashData(Encoding.UTF8.GetBytes(texto));
        double suma = 0;

        for (var i = 0; i < dimension; i++)
        {
            vector[i] = (semilla[i % semilla.Length] + 1) / 256f;
            suma += vector[i] * vector[i];
        }

        var norma = (float)Math.Sqrt(suma);
        for (var i = 0; i < dimension; i++)
        {
            vector[i] /= norma;
        }

        return vector;
    }
}
