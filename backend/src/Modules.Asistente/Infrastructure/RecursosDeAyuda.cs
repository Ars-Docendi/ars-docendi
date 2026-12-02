using System.Text;
using Modules.Asistente.Application;

namespace Modules.Asistente.Infrastructure;

/// <summary>
/// The two embedded files of the help index: the article snapshot and the calibration list. Both
/// travel with the assembly, so reading them never depends on the deployment layout.
/// </summary>
internal static class RecursosDeAyuda
{
    /// <summary>Logical name of the embedded article snapshot.</summary>
    public const string RecursoSnapshot = "Modules.Asistente.Recursos.centro-de-ayuda.json";

    /// <summary>Logical name of the embedded calibration list.</summary>
    public const string RecursoCalibracion = "Modules.Asistente.Recursos.calibracion-ayuda.json";

    /// <summary>Reads and parses the snapshot. Throws <see cref="InvalidOperationException"/> when it is malformed.</summary>
    public static SnapshotDeAyuda LeerSnapshot() => SnapshotDeAyuda.Interpretar(Leer(RecursoSnapshot));

    /// <summary>Reads and parses the calibration. Throws <see cref="InvalidOperationException"/> when it is malformed.</summary>
    public static CalibracionDeAyuda LeerCalibracion() => CalibracionDeAyuda.Interpretar(Leer(RecursoCalibracion));

    /// <summary>
    /// Parses both files. This is what <c>--validar-recursos</c> runs, so a malformed file fails the
    /// build or the deploy instead of the first start.
    /// </summary>
    public static void Validar()
    {
        _ = LeerSnapshot();
        _ = LeerCalibracion();
    }

    private static string Leer(string recurso)
    {
        var assembly = typeof(RecursosDeAyuda).Assembly;

        using var flujo = assembly.GetManifestResourceStream(recurso)
            ?? throw new InvalidOperationException(
                $"No se encontró el recurso embebido '{recurso}'. "
                + $"Recursos disponibles: {string.Join(", ", assembly.GetManifestResourceNames())}");

        using var lector = new StreamReader(flujo, Encoding.UTF8);
        return lector.ReadToEnd();
    }
}
