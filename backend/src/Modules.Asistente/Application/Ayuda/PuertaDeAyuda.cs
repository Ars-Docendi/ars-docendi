using System.Text.RegularExpressions;

namespace Modules.Asistente.Application;

/// <summary>What the help gate decides about a message (design D7).</summary>
internal enum DecisionDeAyuda
{
    NoAplica,

    Capturar,
}

/// <summary>
/// The lexical gate of the help lane (design D7). DATA WINS: any request for data, any digit, any
/// mention and any catalog entity keeps the message in the SQL lane, even when it also asks how to do
/// something.
/// </summary>
internal static partial class PuertaDeAyuda
{
    private static readonly HashSet<string> PalabrasDeDatos = new(StringComparer.Ordinal)
    {
        "cuanto", "cuanta", "cuantos", "cuantas", "total", "totales", "cantidad", "porcentaje",
        "promedio", "ranking", "maximo", "minimo", "cada", "plantel",
        "listame", "listar", "listado", "mostrame", "muestrame", "dame", "decime", "dime",
    };

    /// <summary>
    /// Interrogatives that, at the start of a clause or after «decime» or «saber», ask for a value and
    /// not for a procedure («¿quién dicta Álgebra?»).
    /// </summary>
    private static readonly string[] InterrogativosDeDatos = ["quien", "quienes", "cual", "cuales"];

    private static readonly string[] SistemasAjenos = ["guarani"];

    private static readonly string[] FrasesDeMarcador =
    [
        "para que sirve", "que significa", "que quiere decir", "que hago", "que tengo que hacer",
        "que formulario", "a quien le pido", "a quien le solicito", "no se puede",
        "no se en que", "no se que", "no se si",
        "no me deja", "no me dejan", "no me aparece", "no me aparecen", "no me sale", "no me salen",
        "no me muestra", "no puedo", "no encuentro", "no veo", "no logro", "no funciona", "sigue sin",
        "no es valido", "me salio un cartel", "el sistema dice",
    ];

    private static readonly HashSet<string> PalabrasDeMarcador = new(StringComparer.Ordinal)
    {
        "explicame", "explicar", "explicas", "explican", "explica", "instructivo", "tutorial",
        "procedimiento",
        "boton", "botones", "campo", "casilla", "pestana", "cartel", "icono", "pantalla",
        "filtro", "filtros", "menu", "sesion", "contrasena", "opcion", "opciones",
    };

    private static readonly HashSet<string> VerbosDeLectura = new(StringComparer.Ordinal)
    {
        "ver", "saber", "consultar", "conocer", "listar", "obtener", "tener", "buscar", "contar",
        "mirar", "revisar",
    };

    private static readonly HashSet<string> Clitico = new(StringComparer.Ordinal)
    {
        "me", "te", "le", "les", "lo", "la", "los", "las", "nos",
    };

    private static readonly HashSet<string> SeguidoDeSaber = new(StringComparer.Ordinal)
    {
        "si", "donde", "como", "cuando",
    };

    private static readonly (string Infinitivo, string Primera, string TerceraRaiz)[] Irregulares =
    [
        ("hacer", "hago", "hac"), ("dar", "doy", "d"), ("pedir", "pido", "pid"), ("ver", "veo", "v"),
        ("encontrar", "encuentro", "encuentr"), ("poner", "pongo", "pon"), ("seguir", "sigo", "sigu"),
        ("aprobar", "apruebo", "aprueb"), ("cerrar", "cierro", "cierr"), ("devolver", "devuelvo", "devuelv"),
        ("empezar", "empiezo", "empiez"), ("mover", "muevo", "muev"), ("corregir", "corrijo", "corrig"),
        ("restablecer", "restablezco", "restablec"), ("reabrir", "reabro", "reabr"),
    ];

    private static readonly HashSet<string> Auxiliar = new(StringComparer.Ordinal)
    {
        "puedo", "podria", "podemos", "debo", "deberia", "quiero", "necesito", "tengo", "que", "para",
    };

    /// <summary>
    /// A comparative, a quantifier or a time anchor after «se» + verb turns the question into one about
    /// records («dónde se registran más inasistencias», «dónde se usa el aula esta semana»).
    /// </summary>
    private static readonly HashSet<string> Calificador = new(StringComparer.Ordinal)
    {
        "mas", "menos", "mayor", "menor", "mejor", "peor", "mucho", "muchos", "mucha", "muchas", "poco",
        "pocos", "poca", "pocas", "hoy", "manana", "ayer", "semana", "semanas", "mes", "meses", "ano",
        "anos", "turno", "noche", "tarde", "proximo", "proxima", "pasado", "pasada", "ultimo", "ultima",
        "lunes", "martes", "miercoles", "jueves", "viernes", "sabado", "sabados", "domingo", "domingos",
        "lunes", "enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre",
        "octubre", "noviembre", "diciembre",
    };

    private static readonly HashSet<string> CalificadorDeLaOperacion =
        Calificador.Where(palabra => palabra is not ("turno" or "noche" or "tarde" or "ano" or "anos")).ToHashSet(StringComparer.Ordinal);

    private static readonly HashSet<string> VerbosDeUbicacion = new(StringComparer.Ordinal)
    {
        "veo", "ver", "encuentro", "encontrar", "ubico", "ubicar", "consulto", "consultar", "busco", "buscar",
    };

    private static readonly string[] CliticoPegado = ["me", "te", "le", "les", "lo", "la", "los", "las", "nos", "se"];

    /// <summary>
    /// The CLOSED set of operations on the system (infinitives), taken from the verbs the Help Center
    /// articles and the help items of the dataset use.
    /// </summary>
    private static readonly string[] OperacionesDelSistema =
    [
        "abrir", "reabrir", "cerrar", "acceder", "activar", "desactivar", "actualizar", "adjuntar",
        "agregar", "anadir", "aprobar", "rechazar", "armar", "asignar", "reasignar", "borrar", "eliminar",
        "quitar", "buscar", "cambiar", "cargar", "completar", "conciliar", "configurar", "confirmar",
        "consultar", "crear", "descargar", "bajar", "subir", "desbloquear", "bloquear", "devolver",
        "editar", "modificar", "empezar", "enviar", "exportar", "importar", "filtrar", "ordenar",
        "generar", "guardar", "hacer", "imprimir", "iniciar", "ingresar", "entrar", "salir", "inscribir",
        "justificar", "marcar", "desmarcar", "pausar", "reanudar", "pedir", "solicitar", "poner",
        "presentar", "registrar", "relacionar", "reservar", "restablecer", "recuperar", "resetear",
        "seguir", "sincronizar", "leer", "ver", "encontrar", "cancelar",
        "anular", "derivar", "notificar", "corregir", "firmar", "gestionar", "habilitar", "deshabilitar",
        "seleccionar", "copiar", "duplicar", "vincular", "desvincular", "publicar", "revisar", "mover",
        "restaurar", "tramitar", "finalizar", "ubicar",
    ];

    private static readonly HashSet<string> Infinitivos = new(OperacionesDelSistema, StringComparer.Ordinal);

    private static readonly HashSet<string> PrimeraPersona = GenerarPrimeraPersona(OperacionesDelSistema);

    private static readonly HashSet<string> OperacionesImpersonales = GenerarImpersonales(
        OperacionesDelSistema.Where(verbo => verbo is not ("ver" or "encontrar" or "ubicar" or "consultar")));

    private static readonly HashSet<string> UbicacionesImpersonales = GenerarImpersonales(
        ["ver", "consultar"]);

    private static readonly HashSet<string> ComportamientoDeLaInterfaz = new(StringComparer.Ordinal)
    {
        "aparece", "aparecen", "deshabilitado", "deshabilitada", "deshabilitados", "deshabilitadas",
        "bloqueado", "bloqueada", "bloqueados", "bloqueadas", "rechaza", "rechazan", "rojo", "roja",
        "gris", "error", "pasa", "falla", "figura", "figurando", "sale", "salen", "oculto", "oculta",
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
    /// Whether the message names a person or a subject of the catalog (the same vocabulary the ambiguity
    /// detector reads).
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

        if (ListaDe().IsMatch(plano) || PorEntidad().IsMatch(plano))
        {
            return true;
        }

        plano = PasosPedidosConCual().Replace(plano, "la forma de ");

        return InterrogativosDeDatos.Any(
            interrogativo => ComienzaUnaClausula(plano, interrogativo)
                || Regex.IsMatch(plano, $@"\b(decime|dime|saber|se)\s+{interrogativo}\b", RegexOptions.CultureInvariant));
    }

    private static bool TieneMarcador(TextoDeLaPregunta texto)
    {
        var palabras = texto.Palabras;
        var plano = Plano(texto);

        if (EtiquetaEntreComillas().IsMatch(texto.Original)
            || PreguntaPorUnaOperacion(texto)
            || PorQueDeLaInterfaz(texto, plano))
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

    /// <summary>
    /// «Cómo» and «dónde» count as a help marker only when what follows is an operation of the user on
    /// the system: a verb in the first person («cómo cargo», «dónde veo»), an infinitive («no sé cómo
    /// hacerlo»), or «se» before an operation verb («cómo se carga», «dónde se configura»).
    /// </summary>
    private static bool PreguntaPorUnaOperacion(TextoDeLaPregunta texto)
    {
        var palabras = Palabras(texto.Original);
        var planas = palabras.Select(palabra => NormalizadorLexico.SinAcentos(palabra)).ToList();

        for (var i = 0; i < planas.Count; i++)
        {
            if (PideLosPasosDeUnProcedimiento(planas, i))
            {
                return true;
            }

            var esComo = planas[i] == "como";
            if (!esComo && planas[i] != "donde")
            {
                if (planas[i] is "manera" or "forma" && i >= 2 && planas[i - 1] == "que" && planas[i - 2] == "de"
                    && SigueUnaOperacion(palabras, planas, i + 1, esComo: true))
                {
                    return true;
                }

                continue;
            }

            if (esComo && !EsComoInterrogativo(planas, i))
            {
                continue;
            }

            if (SigueUnaOperacion(palabras, planas, i + 1, esComo))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// «Forma de cerrar sesión», «pasos para activar…», «qué pasos sigo»: a request for the steps of an
    /// operation.
    /// </summary>
    private static bool PideLosPasosDeUnProcedimiento(IReadOnlyList<string> planas, int i)
    {
        var palabra = planas[i];
        var siguiente = i + 1 < planas.Count ? planas[i + 1] : string.Empty;

        if (palabra is "manera" or "forma" or "paso" or "pasos" && siguiente is "de" or "para")
        {
            return i + 2 < planas.Count && EsInfinitivo(planas[i + 2]);
        }

        return palabra == "pasos" && i > 0 && planas[i - 1] == "que"
            && siguiente is "sigo" or "seguir" or "debo" or "tengo" or "hay";
    }

    private static bool SigueUnaOperacion(IReadOnlyList<string> palabras, IReadOnlyList<string> planas, int desde, bool esComo)
    {
        var i = desde;
        while (i < planas.Count)
        {
            if (Clitico.Contains(planas[i]) || Auxiliar.Contains(planas[i]))
            {
                i++;
                continue;
            }

            // «se» before an operation verb, or «sé» as the first person of «saber» («cómo sé si…»).
            if (planas[i] == "se" && !palabras[i].EndsWith("é", StringComparison.Ordinal))
            {
                var siguiente = i + 1 < planas.Count ? planas[i + 1] : string.Empty;
                return SeguidoDeSaber.Contains(siguiente)
                    || (EsOperacionImpersonal(siguiente, esComo) && !planas.Skip(i + 2).Any(Calificador.Contains));
            }

            if (!EsPrimeraPersona(palabras[i], planas[i]) && !EsInfinitivo(planas[i]))
            {
                return false;
            }

            var cola = planas.Skip(i + 1).ToList();

            if (VerbosDeUbicacion.Contains(planas[i]) && cola.Count > 0 && cola[0] is "a" or "al")
            {
                return false;
            }

            return !cola.Any(CalificadorDeLaOperacion.Contains);
        }

        return false;
    }

    /// <summary>A present first-person form of an operation verb of the closed set («cargo», «veo»).</summary>
    private static bool EsPrimeraPersona(string palabra, string plana) =>
        !palabra.EndsWith("ó", StringComparison.Ordinal) && PrimeraPersona.Contains(plana);

    /// <summary>An infinitive of the closed set, with or without attached pronouns («hacerlo», «reabrirla»).</summary>
    private static bool EsInfinitivo(string plana)
    {
        if (Infinitivos.Contains(plana))
        {
            return true;
        }

        foreach (var clitico in CliticoPegado)
        {
            if (plana.EndsWith(clitico, StringComparison.Ordinal) && Infinitivos.Contains(plana[..^clitico.Length]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EsOperacionImpersonal(string plana, bool esComo)
    {
        if (OperacionesImpersonales.Contains(plana))
        {
            return true;
        }

        return !esComo && UbicacionesImpersonales.Contains(plana);
    }

    private static List<string> Palabras(string original) =>
        TokenDePalabra().Matches(original.ToLowerInvariant()).Select(coincidencia => coincidencia.Value).ToList();

    private static bool EsComoInterrogativo(IReadOnlyList<string> palabras, int i)
    {
        if (i > 0 && (TerminaEnParticipio(palabras[i - 1]) || NoEsInterrogativo.Contains(palabras[i - 1])))
        {
            return false;
        }

        return !(i + 1 < palabras.Count && palabras[i + 1].All(char.IsDigit));
    }

    /// <summary>
    /// «¿Por qué se ven en rojo?» asks about the interface and counts; «¿por qué hay tantas
    /// designaciones vencidas?» asks about the records and does not.
    /// </summary>
    private static bool PorQueDeLaInterfaz(TextoDeLaPregunta texto, string plano) =>
        PorQueDeApertura().IsMatch(plano) && texto.Palabras.Any(ComportamientoDeLaInterfaz.Contains);

    private static HashSet<string> GenerarPrimeraPersona(IEnumerable<string> infinitivos)
    {
        var formas = new HashSet<string>(StringComparer.Ordinal) { "doy", "uso", "utilizo" };

        foreach (var infinitivo in infinitivos)
        {
            formas.Add(infinitivo[..^2] + "o");
        }

        foreach (var (_, primera, _) in Irregulares)
        {
            formas.Add(primera);
        }

        return formas;
    }

    private static HashSet<string> GenerarImpersonales(IEnumerable<string> infinitivos)
    {
        var formas = new HashSet<string>(StringComparer.Ordinal);

        foreach (var infinitivo in infinitivos)
        {
            var vocal = infinitivo.EndsWith("ar", StringComparison.Ordinal) ? "a" : "e";
            var irregular = Irregulares.FirstOrDefault(i => i.Infinitivo == infinitivo);
            var raiz = irregular.Infinitivo is null ? infinitivo[..^2] : irregular.TerceraRaiz;
            formas.Add(raiz + vocal);
            formas.Add(raiz + vocal + "n");
        }

        return formas;
    }

    private static bool TerminaEnParticipio(string palabra) =>
        palabra.EndsWith("ado", StringComparison.Ordinal) || palabra.EndsWith("ada", StringComparison.Ordinal)
        || palabra.EndsWith("ados", StringComparison.Ordinal) || palabra.EndsWith("adas", StringComparison.Ordinal)
        || palabra.EndsWith("ido", StringComparison.Ordinal) || palabra.EndsWith("ida", StringComparison.Ordinal)
        || palabra.EndsWith("idos", StringComparison.Ordinal) || palabra.EndsWith("idas", StringComparison.Ordinal);

    /// <summary>
    /// «Quiero actualizarlo», «necesito darle acceso», «quiero que me suene», «lo puedo corregir»: the
    /// user states what they want to do to the system.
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
                var obligacion = palabra is "tengo" or "hay";
                var objetivo = obligacion ? (i + 2 < palabras.Count ? palabras[i + 2] : string.Empty) : siguiente;
                if (obligacion ? EsInfinitivo(objetivo) : objetivo == "que" || EsVerboDeAccion(objetivo))
                {
                    return true;
                }
            }

            if (LeadsDePosibilidad.Contains(palabra) && EsInfinitivo(siguiente) && !VerbosDeLectura.Contains(siguiente)
                && !(VerbosDeUbicacion.Contains(siguiente) && i + 2 < palabras.Count && palabras[i + 2] is "a" or "al"))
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

    private static bool ComienzaUnaClausula(string plano, string frase) =>
        Regex.IsMatch(
            plano,
            $@"(^|[¿,;:?!.]\s*|\b(y|pero|entonces|ahora)\s+){Regex.Escape(frase)}\b",
            RegexOptions.CultureInvariant);

    [GeneratedRegex(@"[\p{L}\p{N}]+|[,;:.?!¿¡]", RegexOptions.CultureInvariant)]
    private static partial Regex TokenDePalabra();

    [GeneratedRegex(@"\b(la )?lista de\b", RegexOptions.CultureInvariant)]
    private static partial Regex ListaDe();

    [GeneratedRegex(@"\bcual(es)? (es|son) (la|las|el|los) (forma|formas|manera|maneras|paso|pasos) (de|para) ", RegexOptions.CultureInvariant)]
    private static partial Regex PasosPedidosConCual();

    [GeneratedRegex(@"\bpor (cargo|carrera|materia|docente|periodo|departamento|comision)\b", RegexOptions.CultureInvariant)]
    private static partial Regex PorEntidad();

    [GeneratedRegex(@"(^|[¿,;:?!.]\s*|\bno se\s+)por que\b", RegexOptions.CultureInvariant)]
    private static partial Regex PorQueDeApertura();

    [GeneratedRegex("«[^»]{2,}»", RegexOptions.CultureInvariant)]
    private static partial Regex EtiquetaEntreComillas();

    [GeneratedRegex(
        @"\bque (pasa|pasaria|ocurre) (si|cuando)\b",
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
