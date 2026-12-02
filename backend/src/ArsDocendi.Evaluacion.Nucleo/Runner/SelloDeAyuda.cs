using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ArsDocendi.Evaluacion.Nucleo.Dataset;
using Modules.Asistente;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Runner;

/// <summary>
/// The seal of the help axis, with the same three-hash scheme as the SQL axes
/// (<see cref="SelloDeIdentidad"/>): the prefix hashes everything that decides what the lane does
/// (embedding model and revision, dimension, both prefixes, chunk rule, abstention floor) and the
/// «Más detalle» instructions; the dataset hashes <c>ayuda.json</c>; the fixture slot holds the
/// snapshot fingerprint. The four SQL axes are sealed by other inputs and are not touched.
/// </summary>
public static class SelloDeAyuda
{
    /// <summary>The seal for a run with this configuration and floor.</summary>
    internal static SelloDeIdentidad Calcular(
        DatasetDeAyuda dataset, SnapshotDeAyuda snapshot, OpcionesDeAyuda opciones, double piso)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(snapshot);

        return new SelloDeIdentidad(Prefijo(opciones, piso), dataset.Huella, snapshot.Huella);
    }

    /// <summary>The prefix hash: a change of model, revision, rule, floor or detail instructions changes it.</summary>
    public static string Prefijo(OpcionesDeAyuda opciones, double piso) =>
        Prefijo(opciones, piso, HuellaDeLasInstrucciones());

    /// <summary>The prefix hash with the detail-instructions fingerprint given (tests vary it).</summary>
    internal static string Prefijo(OpcionesDeAyuda opciones, double piso, string huellaDeLasInstrucciones)
    {
        ArgumentNullException.ThrowIfNull(opciones);

        var canonico = string.Join(
            '\n',
            $"modelo={opciones.ModeloDeEmbeddings}",
            $"revision={opciones.RevisionDelModelo}",
            string.Create(CultureInfo.InvariantCulture, $"dimension={opciones.DimensionDeEmbeddings}"),
            $"prefijo_de_consulta={opciones.PrefijoDeConsulta}",
            $"prefijo_de_pasaje={opciones.PrefijoDePasaje}",
            string.Create(CultureInfo.InvariantCulture, $"regla_de_fragmentos={ReglaDeFragmentos.Version}"),
            string.Create(CultureInfo.InvariantCulture, $"piso={piso:F6}"),
            $"instrucciones_del_detalle={huellaDeLasInstrucciones}");

        return Sha256(canonico);
    }

    /// <summary>SHA-256 of the «Más detalle» system message.</summary>
    internal static string HuellaDeLasInstrucciones() => Sha256(InstruccionesDelDetalle.Texto);

    /// <summary>
    /// SHA-256 over the rendering of every article of the snapshot, as the detail call grounds on
    /// it: it changes when the renderer or the corpus does, with no version number to forget.
    /// </summary>
    internal static string HuellaDelRenderizado(SnapshotDeAyuda snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var modulos = snapshot.Modulos.ToDictionary(m => m.Slug, StringComparer.Ordinal);
        var texto = string.Join(
            "\n\u001e\n",
            snapshot.Articulos.Select(a => RenderizadorDeArticulo.Renderizar(a, modulos[a.ModuloSlug])));

        return Sha256(texto);
    }

    private static string Sha256(string texto) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(texto)));
}
