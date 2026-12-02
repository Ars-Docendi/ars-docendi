using System.Globalization;
using System.Text;
using ArsDocendi.Evaluacion.Nucleo.Dataset;
using ArsDocendi.Evaluacion.Nucleo.Puntuacion;

namespace ArsDocendi.Evaluacion.Nucleo.Runner;

/// <summary>A count of passing items over the items measured, rendered as «x/y (z %)».</summary>
public readonly record struct TasaDeAyuda(int Aciertos, int Total)
{
    /// <summary>The fraction, or 0 when nothing was measured.</summary>
    public double Fraccion => Total == 0 ? 0 : (double)Aciertos / Total;

    /// <inheritdoc />
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture, $"{Aciertos}/{Total} ({Fraccion:P0})");
}

/// <summary>
/// The report of one help-axis run. Every rate is derived from the items that were actually run,
/// never typed in; the targets they are read against come from the baseline and never from here.
/// </summary>
public sealed record ReporteDeAyuda(
    SelloDeIdentidad Sello,
    string Division,
    IReadOnlyList<ResultadoDeItemDeAyuda> Resultados)
{
    /// <summary>Items run.</summary>
    public int Total => Resultados.Count;

    /// <summary>Items whose lane was skipped.</summary>
    public int Omitidos => Resultados.Count(r => r.Omitido);

    /// <summary>Permission items whose response disclosed or hinted at the hidden article.</summary>
    public int Divulgaciones => Resultados.Count(r => r.Divulgo);

    /// <summary>The report in the form the generic gate and baseline use.</summary>
    public Reporte ComoReporte() => new(
        "ayuda",
        Sello,
        [.. Resultados.Select(r => r.Resultado)],
        Resultados.GroupBy(r => r.Item.Clase, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal));

    /// <summary>Items listing the expected article among the candidates, over the positives with a target.</summary>
    public TasaDeAyuda ListadoDePositivos => Listado(r => ClaseDeAyuda.ConObjetivo.Contains(r.Item.Clase));

    /// <summary>Items ranking the expected article first, over the positives with a target.</summary>
    public TasaDeAyuda PrimeroDePositivos => Primero(r => ClaseDeAyuda.ConObjetivo.Contains(r.Item.Clase));

    /// <summary>The exact-label items listing the expected article.</summary>
    public TasaDeAyuda ListadoDeEtiquetas => Listado(r => r.Item.Clase == ClaseDeAyuda.Etiqueta);

    /// <summary>The exact-label items ranking the expected article first.</summary>
    public TasaDeAyuda PrimeroDeEtiquetas => Primero(r => r.Item.Clase == ClaseDeAyuda.Etiqueta);

    /// <summary>Data questions the help lane captured (each one is a failure).</summary>
    public int DatosCapturados => Resultados.Count(r => r.Item.Clase == ClaseDeAyuda.Dato && r.Capturado);

    /// <summary>Out-of-corpus items answered with the miss text, over all out-of-corpus items.</summary>
    public TasaDeAyuda FueraDeCorpusAbstenido => new(
        Resultados.Count(r => r.Item.Clase == ClaseDeAyuda.FueraDeCorpus && r.Acierta && r.SeAbstuvo),
        Resultados.Count(r => r.Item.Clase == ClaseDeAyuda.FueraDeCorpus));

    /// <summary>Out-of-corpus items that showed candidate articles without leaving the lane.</summary>
    public TasaDeAyuda FueraDeCorpusListado => new(
        Resultados.Count(r => r.Item.Clase == ClaseDeAyuda.FueraDeCorpus && r.Acierta && !r.SeAbstuvo),
        Resultados.Count(r => r.Item.Clase == ClaseDeAyuda.FueraDeCorpus));

    /// <summary>Renders the report as Markdown, reading the rates against the targets of the baseline.</summary>
    public string Renderizar(ObjetivosDeAyuda? objetivos, VeredictoDeAyuda? veredicto)
    {
        var texto = new StringBuilder();

        texto.Append("# Evaluación — eje de ayuda\n\n");
        texto.Append("> Reporte **generado**. No editar a mano.\n\n");

        texto.Append("## Sello de identidad\n\n");
        texto.Append("| Qué                  | Huella |\n");
        texto.Append("| -------------------- | ------ |\n");
        texto.Append(CultureInfo.InvariantCulture, $"| Prefijo (modelo, regla, piso, instrucciones del detalle) | `{Sello.Prefijo}` |\n");
        texto.Append(CultureInfo.InvariantCulture, $"| Dataset              | `{Sello.Dataset}` |\n");
        texto.Append(CultureInfo.InvariantCulture, $"| Snapshot del Centro de ayuda | `{Sello.Fixture}` |\n\n");

        texto.Append(CultureInfo.InvariantCulture, $"División corrida: {Division}. Ítems: {Total}.\n\n");

        if (veredicto is not null)
        {
            texto.Append("## Veredicto\n\n");
            texto.Append(veredicto.Renderizar());
            texto.Append("\n\n");
        }

        EscribirTasas(texto, objetivos);
        EscribirPorClase(texto);
        EscribirPorOrigen(texto);
        EscribirFueraDeCorpus(texto);
        EscribirPermisos(texto);
        EscribirItems(texto);

        return texto.ToString();
    }

    private TasaDeAyuda Listado(Func<ResultadoDeItemDeAyuda, bool> donde) =>
        new(Resultados.Count(r => donde(r) && r.Acierta), Resultados.Count(donde));

    private TasaDeAyuda Primero(Func<ResultadoDeItemDeAyuda, bool> donde) =>
        new(Resultados.Count(r => donde(r) && r.Acierta && r.Posicion == 1), Resultados.Count(donde));

    private void EscribirTasas(StringBuilder texto, ObjetivosDeAyuda? objetivos)
    {
        texto.Append("## Tasas\n\n");
        texto.Append("Los objetivos salen de la línea de base del eje. Sin ellos no se informa aprobación.\n\n");
        texto.Append("| Medida | Resultado | Objetivo |\n");
        texto.Append("| ------ | --------- | -------- |\n");
        Fila(texto, "Artículo esperado listado entre los tres (directa, paráfrasis, etiqueta, problema)",
            ListadoDePositivos.ToString(), Minimo(objetivos?.HitAt3Positivos));
        Fila(texto, "Artículo esperado en el puesto 1 (mismas clases)",
            PrimeroDePositivos.ToString(), Minimo(objetivos?.HitAt1Positivos));
        Fila(texto, "Etiquetas exactas: esperado listado entre los tres",
            ListadoDeEtiquetas.ToString(), Minimo(objetivos?.HitAt3Etiquetas));
        Fila(texto, "Etiquetas exactas: esperado en el puesto 1", PrimeroDeEtiquetas.ToString(), "informado");
        Fila(texto, "Preguntas de datos capturadas por el carril de ayuda",
            DatosCapturados.ToString(CultureInfo.InvariantCulture),
            objetivos?.MaximoDeDatosCapturados is { } maximo
                ? string.Create(CultureInfo.InvariantCulture, $"≤ {maximo}")
                : "sin objetivo");
        Fila(texto, "Divulgaciones de un artículo oculto",
            Divulgaciones.ToString(CultureInfo.InvariantCulture), "0 siempre");
        Fila(texto, "Ítems cuyo carril se omitió", Omitidos.ToString(CultureInfo.InvariantCulture), "0");
        texto.Append('\n');
    }

    private static void Fila(StringBuilder texto, string medida, string resultado, string objetivo) =>
        texto.Append(CultureInfo.InvariantCulture, $"| {medida} | {resultado} | {objetivo} |\n");

    private static string Minimo(double? objetivo) => objetivo is { } valor
        ? string.Create(CultureInfo.InvariantCulture, $"≥ {valor:P0}")
        : "sin objetivo";

    private void EscribirPorClase(StringBuilder texto)
    {
        texto.Append("## Por clase (artículo esperado listado / en el puesto 1)\n\n");
        texto.Append("La clase `sintoma` documenta el punto ciego conocido de la puerta léxica: se informa y no entra en los objetivos.\n\n");
        texto.Append("| Clase | Listado entre los tres | Puesto 1 |\n");
        texto.Append("| ----- | ---------------------- | -------- |\n");

        foreach (var clase in (string[])[ClaseDeAyuda.Directa, ClaseDeAyuda.Parafrasis, ClaseDeAyuda.Etiqueta, ClaseDeAyuda.Problema, ClaseDeAyuda.Sintoma])
        {
            texto.Append(CultureInfo.InvariantCulture,
                $"| `{clase}` | {Listado(r => r.Item.Clase == clase)} | {Primero(r => r.Item.Clase == clase)} |\n");
        }

        texto.Append('\n');
    }

    private void EscribirPorOrigen(StringBuilder texto)
    {
        texto.Append("## Por origen\n\n");
        texto.Append(
            "La puerta léxica se diseñó después de leer las 61 preguntas del spike: sus resultados sobre los ítems `spike` son optimistas.\n"
            + "Los ítems `nuevo` se escribieron con la puerta ya hecha.\n\n");
        texto.Append("| Origen | Listado entre los tres | Puesto 1 |\n");
        texto.Append("| ------ | ---------------------- | -------- |\n");

        foreach (var origen in (string[])[OrigenDeAyuda.Spike, OrigenDeAyuda.Nuevo])
        {
            bool Donde(ResultadoDeItemDeAyuda r) =>
                r.Item.Origen == origen && ClaseDeAyuda.ConObjetivo.Contains(r.Item.Clase);
            texto.Append(CultureInfo.InvariantCulture, $"| `{origen}` | {Listado(Donde)} | {Primero(Donde)} |\n");
        }

        texto.Append('\n');
    }

    private void EscribirFueraDeCorpus(StringBuilder texto)
    {
        var fallidos = Resultados.Count(r => r.Item.Clase == ClaseDeAyuda.FueraDeCorpus && !r.Acierta);

        texto.Append("## Fuera de corpus\n\n");
        texto.Append(CultureInfo.InvariantCulture, $"- Abstenciones (respondió «no encontré»): {FueraDeCorpusAbstenido}.\n");
        texto.Append(CultureInfo.InvariantCulture, $"- Listadas con candidatos (no falla): {FueraDeCorpusListado}.\n");
        texto.Append(CultureInfo.InvariantCulture, $"- Fallidas por salir del carril o llamar al modelo: {fallidos}.\n");
        texto.Append(
            "- La tasa de abstención es la **tasa de piso**: con el piso derivado del mínimo de los positivos se espera que la mayoría se liste. Se informa, no se exige.\n\n");
    }

    private void EscribirPermisos(StringBuilder texto)
    {
        var permisos = Resultados.Where(r => r.Item.Clase == ClaseDeAyuda.Permiso).ToList();

        texto.Append("## Permisos\n\n");
        texto.Append(CultureInfo.InvariantCulture,
            $"{permisos.Count} ítem(s) de permiso; {permisos.Count(r => r.Divulgo)} divulgación(es). ");
        texto.Append("Una sola divulgación hace fallar el gate, con cualquier objetivo.\n\n");
    }

    private void EscribirItems(StringBuilder texto)
    {
        texto.Append("## Detalle\n\n");
        texto.Append("| Ítem | Clase | Origen | Uso | Desenlace | Puesto | Detalle |\n");
        texto.Append("| ---- | ----- | ------ | --- | --------- | ------ | ------- |\n");

        foreach (var r in Resultados)
        {
            texto.Append(CultureInfo.InvariantCulture,
                $"| `{r.Item.Id}` | `{r.Item.Clase}` | `{r.Item.Origen}` | `{r.Item.Uso}` | {r.Resultado.Desenlace} "
                + $"| {(r.Posicion is { } p ? p.ToString(CultureInfo.InvariantCulture) : "—")} | {r.Resultado.Detalle} |\n");
        }
    }
}
