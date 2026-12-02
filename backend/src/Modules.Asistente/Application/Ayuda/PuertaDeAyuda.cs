using System.Text.RegularExpressions;

namespace Modules.Asistente.Application;

/// <summary>What the help gate decides about a message (design D7).</summary>
internal enum DecisionDeAyuda
{
    /// <summary>The message is not a how-to question: the turn continues to the SQL lane.</summary>
    NoAplica,

    /// <summary>The message asks how to do something in the system: the help lane takes it.</summary>
    Capturar,
}

/// <summary>
/// The lexical gate of the help lane (design D7). It captures a message only when it carries a
/// procedural marker and none of the vetoes. DATA WINS: any request for data, any digit, any
/// mention and any catalog entity keeps the message in the SQL lane, even when it also asks how to
/// do something. A wrong skip costs one SQL-lane answer; a wrong capture would answer a data
/// question with a list of articles.
/// </summary>
/// <remarks>
/// Markers fall in six classes: an interrogative «cómo» or «dónde», a purpose or meaning question
/// («para qué sirve», «qué significa»), a statement of intent to act («quiero», «necesito» followed
/// by a verb that is not a reading verb), a symptom («no me deja», «no carga»), a named piece of
/// the interface (botón, pestaña, a quoted label) and a request for the way to do it («manera de»,
/// «qué pasa si»). Work on plain text without accents: the user may or may not type them.
/// </remarks>
internal static partial class PuertaDeAyuda
{
    /// <summary>Words that ask for data or aggregate it. Their presence always vetoes.</summary>
    private static readonly HashSet<string> PalabrasDeDatos = new(StringComparer.Ordinal)
    {
        "cuanto", "cuanta", "cuantos", "cuantas", "total", "totales", "cantidad", "porcentaje",
        "promedio", "ranking", "maximo", "minimo", "cada", "plantel",
        "listame", "listar", "listado", "mostrame", "muestrame", "dame", "decime", "dime",
    };

    /// <summary>
    /// Interrogatives that, at the start of a clause or after «decime» or «saber», ask for a value
    /// and not for a procedure («¿quién dicta Álgebra?»). Inside a how-to sentence they are
    /// harmless («a quién le pido»), so they only veto in that position.
    /// </summary>
    private static readonly string[] InterrogativosDeDatos = ["quien", "quienes", "cual", "cuales"];

    /// <summary>
    /// Systems that are not this one. How to use them is not in the Help Center, and the SQL lane
    /// already answers with its own refusal.
    /// </summary>
    private static readonly string[] SistemasAjenos = ["guarani"];

    private static readonly string[] FrasesDeMarcador =
    [
        // purpose and meaning
        "para que sirve", "que significa", "que quiere decir", "que hago", "que tengo que hacer",
        "que formulario", "a quien le pido", "a quien le solicito", "no se puede",
        // «no sé» followed by a question
        "no se como", "no se donde", "no se en que", "no se que", "no se si", "no se por que",
        // symptoms
        "no me deja", "no me dejan", "no me aparece", "no me aparecen", "no me sale", "no me salen",
        "no me muestra", "no puedo", "no encuentro", "no veo", "no logro", "no funciona", "sigue sin",
        "no es valido", "me salio un cartel", "el sistema dice",
    ];

    private static readonly HashSet<string> PalabrasDeMarcador = new(StringComparer.Ordinal)
    {
        // a request to be shown how
        "explicame", "explicar", "explicas", "explican", "explica", "instructivo", "tutorial",
        "procedimiento",
        // named pieces of the interface
        "boton", "botones", "campo", "casilla", "pestana", "cartel", "icono", "pantalla",
        "filtro", "filtros", "menu", "sesion", "contrasena", "opcion", "opciones",
    };

    private static readonly HashSet<string> VerbosDeLectura = new(StringComparer.Ordinal)
    {
        "ver", "saber", "consultar", "conocer", "listar", "obtener", "tener", "buscar", "contar",
        "mirar", "revisar",
    };

    private static readonly HashSet<string> NoEsInterrogativo = new(StringComparer.Ordinal)
    {
        "tal", "tan", "tanto", "tanta", "asi", "igual", "mismo", "mismos", "misma", "mismas", "tales",
    };

    private static readonly HashSet<string> LeadsDeIntencion = new(StringComparer.Ordinal)
    {
        "quiero", "necesito", "quisiera", "queria", "debo",
    };

    private static readonly HashSet<string> LeadsDePosibilidad = new(StringComparer.Ordinal)
    {
        "puedo", "podria", "podemos", "puede",
    };

    /// <summary>
    /// Decides whether the help lane takes the message. <paramref name="tieneMenciones"/> says the
    /// turn carries a mention of a person, a subject or another entity (a data reference).
    /// </summary>
    public static DecisionDeAyuda Evaluar(TextoDeLaPregunta texto, bool tieneMenciones)
    {
        ArgumentNullException.ThrowIfNull(texto);

        if (tieneMenciones || TieneVeto(texto))
        {
            return DecisionDeAyuda.NoAplica;
        }

        return TieneMarcador(texto) ? DecisionDeAyuda.Capturar : DecisionDeAyuda.NoAplica;
    }

    /// <summary>
    /// Whether the message names a person or a subject of the catalog (the same vocabulary the
    /// ambiguity detector reads). Checked after <see cref="Evaluar"/> because it needs the catalog.
    /// </summary>
    public static bool NombraUnaEntidad(TextoDeLaPregunta texto, CatalogoDeEntidades catalogo)
    {
        ArgumentNullException.ThrowIfNull(texto);
        ArgumentNullException.ThrowIfNull(catalogo);

        var enmarcado = $" {string.Join(' ', texto.Palabras)} ";
        return catalogo.Terminos.Any(termino => enmarcado.Contains($" {termino} ", StringComparison.Ordinal));
    }

    private static bool TieneVeto(TextoDeLaPregunta texto)
    {
        var palabras = texto.Palabras;

        if (palabras.Any(palabra => palabra.Any(char.IsDigit)))
        {
            return true;
        }

        if (palabras.Any(PalabrasDeDatos.Contains) || texto.ContieneAlguna(SistemasAjenos))
        {
            return true;
        }

        var plano = Plano(texto);

        // «la lista de docentes» is data; «si no está en la lista» is the interface.
        if (ListaDe().IsMatch(plano) || PorEntidad().IsMatch(plano))
        {
            return true;
        }

        return InterrogativosDeDatos.Any(
            interrogativo => ComienzaUnaClausula(plano, interrogativo)
                || Regex.IsMatch(plano, $@"\b(decime|dime|saber|se)\s+{interrogativo}\b", RegexOptions.CultureInvariant));
    }

    private static bool TieneMarcador(TextoDeLaPregunta texto)
    {
        var palabras = texto.Palabras;
        var plano = Plano(texto);

        if (EtiquetaEntreComillas().IsMatch(texto.Original)
            || EsComoInterrogativo(palabras)
            || palabras.Contains("donde")
            || PorQueDeApertura().IsMatch(plano))
        {
            return true;
        }

        if (texto.ContieneAlguna(FrasesDeMarcador)
            || palabras.Any(PalabrasDeMarcador.Contains)
            || Procedimiento().IsMatch(plano)
            || SintomaDeLaInterfaz().IsMatch(plano)
            || plano.Contains("barra lateral", StringComparison.Ordinal))
        {
            return true;
        }

        return ExpresaLaIntencionDeActuar(palabras);
    }

    /// <summary>«Cómo» as a question, not as «tal como», «marcadas como urgentes» or «tan … como».</summary>
    private static bool EsComoInterrogativo(IReadOnlyList<string> palabras)
    {
        for (var i = 0; i < palabras.Count; i++)
        {
            if (palabras[i] != "como")
            {
                continue;
            }

            if (i > 0 && (TerminaEnParticipio(palabras[i - 1]) || NoEsInterrogativo.Contains(palabras[i - 1])))
            {
                continue;
            }

            if (i + 1 < palabras.Count && palabras[i + 1].All(char.IsDigit))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static bool TerminaEnParticipio(string palabra) =>
        palabra.EndsWith("ado", StringComparison.Ordinal) || palabra.EndsWith("ada", StringComparison.Ordinal)
        || palabra.EndsWith("ados", StringComparison.Ordinal) || palabra.EndsWith("adas", StringComparison.Ordinal)
        || palabra.EndsWith("ido", StringComparison.Ordinal) || palabra.EndsWith("ida", StringComparison.Ordinal)
        || palabra.EndsWith("idos", StringComparison.Ordinal) || palabra.EndsWith("idas", StringComparison.Ordinal);

    /// <summary>
    /// «Quiero actualizarlo», «necesito darle acceso», «quiero que me suene», «lo puedo corregir»:
    /// the user states what they want to do to the system. Reading verbs («quiero ver», «puedo
    /// consultar») ask for data and do not count.
    /// </summary>
    private static bool ExpresaLaIntencionDeActuar(IReadOnlyList<string> palabras)
    {
        for (var i = 0; i < palabras.Count; i++)
        {
            var palabra = palabras[i];
            var siguiente = i + 1 < palabras.Count ? palabras[i + 1] : string.Empty;

            var quiere = LeadsDeIntencion.Contains(palabra)
                || (palabra is "tengo" or "hay" && siguiente == "que");
            if (quiere)
            {
                var objetivo = palabra is "tengo" or "hay" ? (i + 2 < palabras.Count ? palabras[i + 2] : string.Empty) : siguiente;
                if (objetivo == "que" || EsVerboDeAccion(objetivo))
                {
                    return true;
                }
            }

            if (LeadsDePosibilidad.Contains(palabra) && EsVerboDeAccion(siguiente))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EsVerboDeAccion(string palabra) =>
        Infinitivo().IsMatch(palabra) && !VerbosDeLectura.Contains(palabra);

    private static string Plano(TextoDeLaPregunta texto) =>
        NormalizadorLexico.SinAcentos(texto.Original.ToLowerInvariant());

    /// <summary>The word opens the text or follows punctuation or «y», «pero», «entonces».</summary>
    private static bool ComienzaUnaClausula(string plano, string frase) =>
        Regex.IsMatch(
            plano,
            $@"(^|[¿,;:?!.]\s*|\b(y|pero|entonces|ahora)\s+){Regex.Escape(frase)}\b",
            RegexOptions.CultureInvariant);

    [GeneratedRegex(@"\b(la )?lista de\b", RegexOptions.CultureInvariant)]
    private static partial Regex ListaDe();

    [GeneratedRegex(@"\bpor (cargo|carrera|materia|docente|periodo|departamento|comision)\b", RegexOptions.CultureInvariant)]
    private static partial Regex PorEntidad();

    // «¿Por qué se ven en rojo?» asks about the interface; «… y por qué motivo» continues a data question.
    [GeneratedRegex(@"(^|[¿,;:?!.]\s*)por que\b", RegexOptions.CultureInvariant)]
    private static partial Regex PorQueDeApertura();

    [GeneratedRegex("«[^»]{2,}»", RegexOptions.CultureInvariant)]
    private static partial Regex EtiquetaEntreComillas();

    [GeneratedRegex(
        @"\b(manera|forma|pasos?) (de|para)\b|\bque (pasa|pasaria|ocurre) (si|cuando)\b",
        RegexOptions.CultureInvariant)]
    private static partial Regex Procedimiento();

    [GeneratedRegex(
        @"\bno (me )?(carga|abre|anda|responde|guarda|funciona|llega|llegan)\b"
        + @"|\bno se (guarda|ve|ven|carga)\b"
        + @"|\bme (aparece|salta|sale|muestra|tira|da) (un |una )?(error|mensaje|cartel|aviso|advertencia)\b",
        RegexOptions.CultureInvariant)]
    private static partial Regex SintomaDeLaInterfaz();

    [GeneratedRegex("^[a-z]+(ar|er|ir)(se|me|te|le|lo|la|los|las|les|nos)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Infinitivo();
}
