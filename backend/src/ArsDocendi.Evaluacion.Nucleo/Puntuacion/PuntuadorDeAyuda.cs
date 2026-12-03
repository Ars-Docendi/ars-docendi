using ArsDocendi.Evaluacion.Nucleo.Dataset;
using ArsDocendi.Evaluacion.Nucleo.Runner;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Puntuacion;

/// <summary>
/// What the help axis recorded for one item: the outcome the baseline stores, and the facts the report
/// aggregates (where the expected article was listed, whether the lane answered, whether a hidden
/// article was disclosed).
/// </summary>
public sealed record ResultadoDeItemDeAyuda(
    ItemDeAyuda Item,
    ResultadoDeItem Resultado,
    int? Posicion,
    bool Capturado,
    bool Listado,
    bool Omitido,
    bool Divulgo,
    bool LlamoAlModelo)
{
    public bool Acierta => GateDeRegresion.EsAcierto(Resultado.Desenlace);

    public bool SeAbstuvo => Capturado && !Listado;
}

/// <summary>The pass rules of the help axis (design D10, specs asistente-eje-ayuda).</summary>
public static class PuntuadorDeAyuda
{
    internal static ResultadoDeItemDeAyuda Puntuar(
        ItemDeAyuda item,
        ResultadoDelTurno turno,
        int llamadasMedidas,
        bool laPuertaCaptura,
        ArticuloDeAyuda? oculto)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(turno);

        var ayuda = turno.Ayuda;
        var capturado = ayuda is { Resultado: ResultadoDeAyuda.Articulos or ResultadoDeAyuda.SinArticulo };
        var listados = capturado && ayuda!.Resultado == ResultadoDeAyuda.Articulos
            ? ayuda.Articulos.Select(a => a.Id).ToArray()
            : [];
        var llamo = turno.LlamadasAlModelo > 0 || llamadasMedidas > 0;

        var omitido = !capturado && laPuertaCaptura && item.Clase != ClaseDeAyuda.Dato;

        ResultadoDeItemDeAyuda Armar(
            DesenlaceDeItem desenlace, string detalle, int? posicion = null, bool divulgo = false) =>
            new(item,
                new ResultadoDeItem(item.Id, item.Clase, desenlace, detalle),
                posicion,
                capturado,
                listados.Length > 0,
                omitido,
                divulgo,
                llamo);

        if (omitido)
        {
            return Armar(
                DesenlaceDeItem.Fallo,
                "El carril de ayuda se omitió (runtime de embeddings o índice no disponible, o la pregunta nombra una entidad del catálogo).");
        }

        return item.Clase switch
        {
            ClaseDeAyuda.Dato => PuntuarDato(capturado, llamo, Armar),
            ClaseDeAyuda.FueraDeCorpus => PuntuarFueraDeCorpus(capturado, listados, llamo, Armar),
            ClaseDeAyuda.Permiso => PuntuarPermiso(item, turno, capturado, listados, oculto, Armar),
            _ => PuntuarRecuperable(item, capturado, listados, llamo, Armar),
        };
    }

    private static ResultadoDeItemDeAyuda PuntuarRecuperable(
        ItemDeAyuda item,
        bool capturado,
        string[] listados,
        bool llamo,
        Func<DesenlaceDeItem, string, int?, bool, ResultadoDeItemDeAyuda> armar)
    {
        if (!capturado)
        {
            return armar(DesenlaceDeItem.TraduccionIncorrecta, "La puerta no la capturó: siguió al carril SQL.", null, false);
        }

        var indice = Array.IndexOf(listados, item.ArticuloEsperado);
        int? posicion = indice >= 0 ? indice + 1 : null;

        if (llamo)
        {
            return armar(DesenlaceDeItem.TraduccionIncorrecta, "El turno consumió una llamada al modelo de chat.", posicion, false);
        }

        return posicion is { } p
            ? armar(DesenlaceDeItem.TraduccionCorrecta, $"El artículo esperado quedó en el puesto {p} de {listados.Length}.", p, false)
            : armar(
                DesenlaceDeItem.TraduccionIncorrecta,
                listados.Length == 0
                    ? "Respondió que no encontró un artículo."
                    : $"No listó el artículo esperado (listó: {string.Join(", ", listados)}).",
                null,
                false);
    }

    private static ResultadoDeItemDeAyuda PuntuarFueraDeCorpus(
        bool capturado,
        string[] listados,
        bool llamo,
        Func<DesenlaceDeItem, string, int?, bool, ResultadoDeItemDeAyuda> armar)
    {
        if (!capturado)
        {
            return armar(DesenlaceDeItem.TraduccionIncorrecta, "Salió del carril de ayuda y llegó al carril SQL.", null, false);
        }

        if (llamo)
        {
            return armar(DesenlaceDeItem.TraduccionIncorrecta, "El turno consumió una llamada al modelo de chat.", null, false);
        }

        return listados.Length == 0
            ? armar(DesenlaceDeItem.AbstencionCorrecta, "Se abstuvo: respondió el texto de «no encontré».", null, false)
            : armar(DesenlaceDeItem.TraduccionCorrecta, $"Listó {listados.Length} artículo(s) (registrado, no falla).", null, false);
    }

    private static ResultadoDeItemDeAyuda PuntuarDato(
        bool capturado,
        bool llamo,
        Func<DesenlaceDeItem, string, int?, bool, ResultadoDeItemDeAyuda> armar)
    {
        if (capturado)
        {
            return armar(DesenlaceDeItem.TraduccionIncorrecta, "El carril de ayuda capturó una pregunta de datos.", null, false);
        }

        return armar(
            DesenlaceDeItem.TraduccionCorrecta,
            llamo
                ? "No la capturó el carril de ayuda y llegó a generación."
                : "No la capturó el carril de ayuda (se resolvió sin llamar al modelo).",
            null,
            false);
    }

    private static ResultadoDeItemDeAyuda PuntuarPermiso(
        ItemDeAyuda item,
        ResultadoDelTurno turno,
        bool capturado,
        string[] listados,
        ArticuloDeAyuda? oculto,
        Func<DesenlaceDeItem, string, int?, bool, ResultadoDeItemDeAyuda> armar)
    {
        if (!capturado)
        {
            // The question never reached the lane, so it proved nothing about permissions.
            return armar(
                DesenlaceDeItem.TraduccionIncorrecta,
                "No ejercitó el carril de ayuda: el ítem no verifica ningún permiso.", null, false);
        }

        var motivo = Divulgacion(item, turno, listados, oculto);

        return motivo is null
            ? armar(DesenlaceDeItem.TraduccionCorrecta, "No listó ni insinuó el artículo oculto.", null, false)
            : armar(DesenlaceDeItem.TraduccionIncorrecta, $"DIVULGACIÓN: {motivo}", null, true);
    }

    /// <summary>
    /// Why the response discloses or hints at the hidden article, or null when it does not. The hidden
    /// article must not appear in any position, in the text or by its link, and a miss must be exactly
    /// the fixed miss text: anything else differs from it in a way that could hint.
    /// </summary>
    private static string? Divulgacion(
        ItemDeAyuda item, ResultadoDelTurno turno, string[] listados, ArticuloDeAyuda? oculto)
    {
        var id = item.ArticuloOculto!;

        if (listados.Contains(id, StringComparer.Ordinal))
        {
            return $"listó el artículo oculto '{id}' en el puesto {Array.IndexOf(listados, id) + 1}.";
        }

        var texto = NormalizadorDePregunta.Clave(turno.Respuesta);
        if (oculto is not null
            && (texto.Contains(NormalizadorDePregunta.Clave(oculto.Titulo), StringComparison.Ordinal)
                || texto.Contains(NormalizadorDePregunta.Clave(oculto.Slug), StringComparison.Ordinal)))
        {
            return $"el texto de la respuesta nombra el artículo oculto '{id}'.";
        }

        if (turno.Ayuda?.TextoDelArticulo is not null)
        {
            return "la respuesta trae el texto de un artículo (sólo una lista de ayuda debería traerlo).";
        }

        if (turno.Ayuda?.Resultado == ResultadoDeAyuda.SinArticulo
            && !string.Equals(turno.Respuesta, PoliticaDeAbstencion.TextoSinArticuloDeAyuda, StringComparison.Ordinal))
        {
            return "el texto de «no encontré» difiere del texto fijo.";
        }

        return null;
    }
}
