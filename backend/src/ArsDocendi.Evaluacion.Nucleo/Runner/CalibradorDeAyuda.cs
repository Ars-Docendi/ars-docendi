using System.Globalization;
using System.Text;
using ArsDocendi.Evaluacion.Nucleo.Dataset;
using Modules.Asistente;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Runner;

/// <summary>What one calibration question scored, with no floor applied.</summary>
/// <param name="Id">The item id.</param>
/// <param name="Clase">The item class.</param>
/// <param name="PuntajeDelPrimero">Similarity of the top-ranked article, or null when nothing was found.</param>
/// <param name="EsperadoEntreLosTres">The expected article is among the three best candidates.</param>
public sealed record MuestraDeCalibracion(
    string Id, string Clase, double? PuntajeDelPrimero, bool EsperadoEntreLosTres);

/// <summary>One row of the score curve: what a given floor would have done to the calibration items.</summary>
public sealed record PuntoDeLaCurva(
    double Umbral,
    int PositivosListados,
    int PositivosTotales,
    int FueraDeCorpusListadas,
    int FueraDeCorpusTotales,
    int DatosPorPuntaje,
    int DatosTotales,
    bool EsElPiso);

/// <summary>The derived floor and the curve it comes from.</summary>
/// <param name="Piso">The floor to commit.</param>
/// <param name="Minimo">The lowest top-1 score among the answerable positives.</param>
/// <param name="Elegibles">How many positives the floor was derived from.</param>
/// <param name="Curva">Score curve, one row per observed score.</param>
public sealed record ResultadoDeCalibracion(
    double Piso, double Minimo, int Elegibles, IReadOnlyList<PuntoDeLaCurva> Curva)
{
    /// <summary>The curve as CSV, for reading next to the entry.</summary>
    public string CurvaComoCsv()
    {
        var csv = new StringBuilder("umbral,positivos_listados,positivos_totales,fuera_de_corpus_listadas,fuera_de_corpus_totales,datos_por_puntaje,datos_totales,es_el_piso\n");

        foreach (var punto in Curva)
        {
            csv.Append(string.Create(CultureInfo.InvariantCulture,
                $"{punto.Umbral:F4},{punto.PositivosListados},{punto.PositivosTotales},{punto.FueraDeCorpusListadas},"
                + $"{punto.FueraDeCorpusTotales},{punto.DatosPorPuntaje},{punto.DatosTotales},{(punto.EsElPiso ? "si" : "no")}\n"));
        }

        return csv.ToString();
    }
}

/// <summary>
/// Derives the abstention floor of the help lane (design D7). The floor is
/// <c>min(top-1 article score over the positives whose expected article is among the three
/// candidates) − margin</c>: the minimum keeps every positive the list can answer, and the margin
/// is the largest fold-to-fold shift of the threshold the spike observed. It is a floor and not a
/// separator: out-of-corpus questions normally score above it, and the list carries that doubt.
/// </summary>
public static class CalibradorDeAyuda
{
    /// <summary>The margin the design fixes (0.531 against 0.561 between the spike's folds).</summary>
    public const double Margen = 0.03;

    /// <summary>Derives the floor from calibration scores.</summary>
    /// <exception cref="InvalidOperationException">No positive was answerable: there is nothing to derive from.</exception>
    public static ResultadoDeCalibracion Calcular(IReadOnlyList<MuestraDeCalibracion> muestras, double margen = Margen)
    {
        ArgumentNullException.ThrowIfNull(muestras);

        var elegibles = muestras
            .Where(m => ClaseDeAyuda.ConObjetivo.Contains(m.Clase) && m.EsperadoEntreLosTres && m.PuntajeDelPrimero is not null)
            .Select(m => m.PuntajeDelPrimero!.Value)
            .ToArray();

        if (elegibles.Length == 0)
        {
            throw new InvalidOperationException(
                "Ningún positivo de calibración tiene su artículo esperado entre los tres candidatos: no hay de qué derivar el piso.");
        }

        var minimo = elegibles.Min();

        // Rounded DOWN to three decimals: the committed floor never exceeds minimum − margin.
        var piso = Math.Floor(Math.Round((minimo - margen) * 1000, 6)) / 1000;

        var umbrales = muestras
            .Where(m => m.PuntajeDelPrimero is not null)
            .Select(m => m.PuntajeDelPrimero!.Value)
            .Append(piso)
            .Distinct()
            .Order()
            .ToArray();

        int Contar(Func<MuestraDeCalibracion, bool> donde, double umbral) =>
            muestras.Count(m => donde(m) && m.PuntajeDelPrimero is { } p && p >= umbral);

        bool Positivo(MuestraDeCalibracion m) =>
            ClaseDeAyuda.ConObjetivo.Contains(m.Clase) && m.EsperadoEntreLosTres;

        var curva = umbrales.Select(umbral => new PuntoDeLaCurva(
            umbral,
            Contar(Positivo, umbral),
            muestras.Count(Positivo),
            Contar(m => m.Clase == ClaseDeAyuda.FueraDeCorpus, umbral),
            muestras.Count(m => m.Clase == ClaseDeAyuda.FueraDeCorpus),
            Contar(m => m.Clase == ClaseDeAyuda.Dato, umbral),
            muestras.Count(m => m.Clase == ClaseDeAyuda.Dato),
            umbral == piso)).ToArray();

        return new ResultadoDeCalibracion(piso, minimo, elegibles.Length, curva);
    }

    /// <summary>
    /// Scores the calibration split against the active index, with no floor: top three candidates
    /// for the item's declared actor, so permission filtering applies as it will at run time.
    /// </summary>
    internal static async Task<IReadOnlyList<MuestraDeCalibracion>> MedirAsync(
        DatasetDeAyuda dataset,
        IGeneradorDeEmbeddings generador,
        IConsultasDeAyuda consultas,
        OpcionesDeAyuda opciones,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(generador);
        ArgumentNullException.ThrowIfNull(consultas);
        ArgumentNullException.ThrowIfNull(opciones);

        var muestras = new List<MuestraDeCalibracion>();

        foreach (var item in dataset.Items.Where(i =>
                     i.Uso == UsoDeAyuda.Calibracion
                     && (ClaseDeAyuda.ConObjetivo.Contains(i.Clase) || i.Clase is ClaseDeAyuda.FueraDeCorpus or ClaseDeAyuda.Dato)))
        {
            var vector = await generador.GenerarConsultaAsync(item.Pregunta.Trim(), ct);

            var candidatos = await consultas.BuscarAsync(
                new BusquedaDeAyuda(
                    vector,
                    dataset.Actores[item.Actor].Permisos,
                    opciones.ModeloDeEmbeddings,
                    opciones.DimensionDeEmbeddings,
                    Piso: -1.0,
                    Tope: CarrilDeAyuda.MaximoDeArticulos),
                ct);

            muestras.Add(new MuestraDeCalibracion(
                item.Id,
                item.Clase,
                candidatos.Count > 0 ? candidatos[0].Puntaje : null,
                item.ArticuloEsperado is { } esperado
                    && candidatos.Any(c => $"{c.ModuloSlug}/{c.ArticuloSlug}" == esperado)));
        }

        return muestras;
    }

    /// <summary>The calibration entry for this configuration, ready to be reviewed and committed.</summary>
    internal static EntradaDeCalibracionDeAyuda Entrada(
        ResultadoDeCalibracion resultado,
        OpcionesDeAyuda opciones,
        SnapshotDeAyuda snapshot,
        DatasetDeAyuda dataset,
        DateOnly fecha) =>
        new(
            opciones.ModeloDeEmbeddings,
            opciones.RevisionDelModelo,
            opciones.DimensionDeEmbeddings,
            ReglaDeFragmentos.Version,
            resultado.Piso,
            Margen,
            string.Create(CultureInfo.InvariantCulture,
                $"minimo del puntaje del primer artículo entre {resultado.Elegibles} positivos de calibración "
                + $"con el esperado entre los tres candidatos ({resultado.Minimo:F4}), menos el margen {Margen}"),
            snapshot.Huella,
            dataset.Huella,
            fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
}
