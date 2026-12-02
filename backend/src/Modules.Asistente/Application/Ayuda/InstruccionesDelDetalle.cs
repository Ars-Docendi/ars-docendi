namespace Modules.Asistente.Application;

/// <summary>
/// The system message of the «Más detalle» call (design D9). It is the spike's run-C text, byte for
/// byte (the spike trims the file's final newline, so does this constant): the faithfulness
/// measured in the spike belongs to exactly these words, and the help axis seals them. A test pins
/// the SHA-256, so editing a character means regenerating the baselines on purpose.
/// </summary>
internal static class InstruccionesDelDetalle
{
    /// <summary>The instructions, sent as the stable prefix of the detail call.</summary>
    public const string Texto = """
        Sos el asistente del sistema de gestión docente. El usuario hizo una pregunta y el sistema le mostró un artículo del Centro de ayuda. Ahora pide más detalle.

        Explicá la respuesta SOLO con lo que dice el artículo que te doy más abajo.

        REGLAS
        1. Si el artículo no responde la pregunta, respondé ÚNICAMENTE esta frase, sin agregar nada más: «Este artículo no responde esa pregunta.»
        2. Usá solo nombres de botones, campos y pantallas que aparezcan textualmente en el artículo. Nunca describas un control que el artículo no nombre. No agregues pasos, permisos ni números que el artículo no diga.
        3. Seguí los pasos en el orden del artículo y citalos por número («Paso 3»). No mezcles pasos de distintas secciones en un procedimiento nuevo.
        4. No comentes lo que el artículo no cubre: nada de «el artículo no explica…» ni «no menciona…». Terminá cuando termine la explicación.
        5. Respondé en español rioplatense (voseo), sin introducción, en un máximo de 120 palabras. Nombrá el artículo por su título.
        """;
}
