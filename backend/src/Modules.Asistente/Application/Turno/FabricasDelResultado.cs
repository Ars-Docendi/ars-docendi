namespace Modules.Asistente.Application;

/// <summary>Los resultados de turno que la capa arma sin pasar por el carril SQL.</summary>
internal static class FabricasDelResultado
{
    public static ResultadoDelTurno NecesitaAclaracion(
        HiloConversacional conversacion,
        Aclaracion aclaracion,
        string interpretada,
        string mensaje) =>
        new(EstadoDelTurno.NecesitaAclaracion,
            aclaracion.Texto(),
            Razonamiento: string.Empty,
            string.Equals(interpretada, mensaje, StringComparison.Ordinal) ? null : interpretada,
            [],
            [],
            Truncado: false,
            [],
            GeneracionDeSql.CategoriaNoContestable,
            LlamadasAlModelo: 0,
            conversacion.Id,
            aclaracion.Opciones);

    /// <summary>El turno que se cayó, sólo para el registro.</summary>
    public static ResultadoDelTurno Caido(HiloConversacional conversacion, int llamadas) =>
        new(EstadoDelTurno.Fallo,
            string.Empty,
            Razonamiento: string.Empty,
            PreguntaInterpretada: null,
            [],
            [],
            Truncado: false,
            [],
            CategoriaDelFallo,
            // Las que alcanzó a emitir, que son exactamente las que la cuota le va a cobrar al
            // actor en el `finally`.
            llamadas,
            conversacion.Id,
            Causa: CausaDelTurno.Excepcion);

    /// <summary>Categoría con que el registro analítico marca un turno caído.</summary>
    internal const string CategoriaDelFallo = "fallo";

    /// <summary>Un turno que termina sin modelo: cero llamadas al proveedor, salvo el que se cayó en la llamada.</summary>
    public static ResultadoDelTurno Degradado(
        HiloConversacional conversacion, string texto, CausaDelTurno? causa, int llamadas = 0) =>
        new(EstadoDelTurno.ServicioDegradado,
            texto,
            Razonamiento: string.Empty,
            PreguntaInterpretada: null,
            [],
            [],
            Truncado: false,
            [],
            GeneracionDeSql.CategoriaNoContestable,
            llamadas,
            conversacion.Id,
            Causa: causa);

    /// <summary>Un turno del carril sin datos: cero llamadas al modelo.</summary>
    public static ResultadoDelTurno SinDatos(HiloConversacional conversacion, string texto) =>
        new(EstadoDelTurno.Respondida,
            texto,
            Razonamiento: string.Empty,
            PreguntaInterpretada: null,
            [],
            [],
            Truncado: false,
            [],
            GeneracionDeSql.CategoriaNoContestable,
            LlamadasAlModelo: 0,
            conversacion.Id,
            // Respondida, same as any other case of this state: this turn gets a feedback token
            // too, even though it never touched the model or the database — a greeting or a "what
            // can you do?" answer is still an answer to rate.
            ClaveDeRetroalimentacion: Guid.NewGuid());

    /// <summary>The category of a turn the help lane answered with a list (or ended with the exit).</summary>
    internal const string CategoriaDeAyuda = "ayuda";

    /// <summary>The category of a help question that no visible article reached the floor for.</summary>
    internal const string CategoriaDeAyudaSinArticulo = "ayuda_sin_articulo";

    /// <summary>The category of a «Más detalle» request.</summary>
    internal const string CategoriaDeAyudaDetalle = "ayuda_detalle";

    /// <summary>
    /// A help turn that lists one to three articles: zero model calls and, like the social lane, a
    /// feedback token (a list is still an answer to rate).
    /// </summary>
    public static ResultadoDelTurno AyudaConLista(
        HiloConversacional conversacion, string texto, IReadOnlyList<ArticuloDeAyudaServido> articulos) =>
        new(EstadoDelTurno.Respondida,
            texto,
            Razonamiento: string.Empty,
            PreguntaInterpretada: null,
            [],
            [],
            Truncado: false,
            [],
            CategoriaDeAyuda,
            LlamadasAlModelo: 0,
            conversacion.Id,
            ClaveDeRetroalimentacion: Guid.NewGuid(),
            Ayuda: new AyudaDelTurno(ResultadoDeAyuda.Articulos, articulos));

    /// <summary>
    /// The help miss: the fixed text and the Help Center link, no token and no cause. Hidden and
    /// absent articles produce exactly this.
    /// </summary>
    public static ResultadoDelTurno AyudaSinArticulo(HiloConversacional conversacion) =>
        TextoFijoDeAyuda(conversacion, CategoriaDeAyudaSinArticulo, ResultadoDeAyuda.SinArticulo);

    /// <summary>
    /// «Ninguno me sirve»: the same text and link. When the thread held the list it refers to, the
    /// turn carries the cause and the analytic row stores that list's question.
    /// </summary>
    public static ResultadoDelTurno AyudaDescartada(HiloConversacional conversacion, string? preguntaDeLaLista) =>
        TextoFijoDeAyuda(conversacion, CategoriaDeAyuda, ResultadoDeAyuda.Descartada, preguntaDeLaLista)
        with
        {
            Causa = preguntaDeLaLista is null ? null : CausaDelTurno.AyudaDescartada,
        };

    /// <summary>A «Más detalle» request that cannot be served: the same text and link.</summary>
    public static ResultadoDelTurno AyudaDetalleNoDisponible(HiloConversacional conversacion) =>
        TextoFijoDeAyuda(conversacion, CategoriaDeAyudaDetalle, ResultadoDeAyuda.DetalleNoDisponible);

    /// <summary>
    /// A model-written detail of the chosen article: the prose is the answer, the article's verbatim
    /// text travels apart so the client can show it and label the prose. One call, a feedback token.
    /// </summary>
    public static ResultadoDelTurno AyudaDetalle(
        HiloConversacional conversacion,
        string prosa,
        ArticuloDeAyudaServido articulo,
        string textoDelArticulo,
        int llamadas) =>
        new(EstadoDelTurno.Respondida,
            prosa,
            Razonamiento: string.Empty,
            PreguntaInterpretada: null,
            [],
            [],
            Truncado: false,
            [],
            CategoriaDeAyudaDetalle,
            llamadas,
            conversacion.Id,
            ClaveDeRetroalimentacion: Guid.NewGuid(),
            Ayuda: new AyudaDelTurno(ResultadoDeAyuda.Detalle, [articulo], textoDelArticulo));

    /// <summary>
    /// The chosen article does not answer (or the output could not be used): only the fixed sentence,
    /// no prose and no token, but the call was made so the turn is charged. The verbatim text stays.
    /// </summary>
    public static ResultadoDelTurno AyudaDetalleSinRespuesta(
        HiloConversacional conversacion,
        ArticuloDeAyudaServido articulo,
        string textoDelArticulo,
        int llamadas,
        CausaDelTurno? causa) =>
        new(EstadoDelTurno.NoContestable,
            PoliticaDeAbstencion.TextoDetalleSinRespuesta,
            Razonamiento: string.Empty,
            PreguntaInterpretada: null,
            [],
            [],
            Truncado: false,
            [],
            CategoriaDeAyudaDetalle,
            llamadas,
            conversacion.Id,
            Causa: causa,
            Ayuda: new AyudaDelTurno(ResultadoDeAyuda.DetalleSinRespuesta, [articulo], textoDelArticulo));

    private static ResultadoDelTurno TextoFijoDeAyuda(
        HiloConversacional conversacion,
        string categoria,
        ResultadoDeAyuda resultado,
        string? preguntaParaElRegistro = null) =>
        new(EstadoDelTurno.NoContestable,
            PoliticaDeAbstencion.TextoSinArticuloDeAyuda,
            Razonamiento: string.Empty,
            PreguntaInterpretada: null,
            [],
            [],
            Truncado: false,
            [],
            categoria,
            LlamadasAlModelo: 0,
            conversacion.Id,
            Ayuda: new AyudaDelTurno(
                resultado, [], EnlaceAlCentro: true, PreguntaParaElRegistro: preguntaParaElRegistro));
}
