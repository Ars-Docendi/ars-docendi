-- 013_asistente_ayuda.sql
--
-- Help Center index of the assistant (change asistente-centro-de-ayuda, design D4): the active
-- generation pointer and the embedded fragments, plus the widened cause vocabulary.
--
-- THE `vector` EXTENSION IS NOT CREATED HERE. An administrator installs it (provision-db.sh,
-- restore-storage.sh), because the application role cannot (the extension is not trusted). The
-- two tables are created only when the type is present; without it this script creates nothing
-- that needs it and still applies the cause CHECK, so the application starts with the help lane
-- unavailable (spec asistente-indice-de-ayuda). MigradorAsistente includes the presence of the
-- type in the fingerprint it registers, so a run without the extension is never final: once the
-- administrator installs it, the next migration run converges to the full schema.
--
-- CONVERGENT: `CREATE TABLE IF NOT EXISTS`, and a replaced CHECK (ratified in
-- ArquitecturaAsistenteTests.ReemplazosDeCheckRatificados). Both tables live inside the
-- `asistente` schema, already denied wholesale to both read-only roles, so they need no grant
-- and no manifest entry.

DO $asistente_ayuda$
BEGIN
    IF to_regtype('public.vector') IS NULL THEN
        RAISE NOTICE 'asistente 013: the vector extension is not installed; help tables skipped until an administrator installs it';
        RETURN;
    END IF;

    CREATE TABLE IF NOT EXISTS asistente.ayuda_indice (
        unica               boolean     PRIMARY KEY DEFAULT true CHECK (unica),
        generacion          uuid        NOT NULL,
        modelo              text        NOT NULL,
        dimension           integer     NOT NULL CHECK (dimension > 0),
        huella_corpus       text        NOT NULL,
        regla_de_fragmentos integer     NOT NULL,
        revision_del_modelo text        NOT NULL,
        prefijo_de_pasaje   text        NOT NULL,
        construido_en       timestamptz NOT NULL DEFAULT now()
    );

    CREATE TABLE IF NOT EXISTS asistente.ayuda_fragmento (
        generacion        uuid    NOT NULL,
        id                text    NOT NULL,
        modulo_slug       text    NOT NULL,
        articulo_slug     text    NOT NULL,
        tipo              text    NOT NULL CHECK (tipo IN ('articulo', 'paso', 'pregunta', 'despues')),
        posicion          integer NOT NULL,
        permisos_modulo   text[]  NOT NULL,
        permisos_articulo text[]  NOT NULL,
        modelo            text    NOT NULL,
        dimension         integer NOT NULL,
        embedding         public.vector NOT NULL,
        PRIMARY KEY (generacion, id),
        CHECK (public.vector_dims(embedding) = dimension)
    );

    COMMENT ON TABLE asistente.ayuda_indice IS
        'Single-row pointer to the active generation of the Help Center index, with the model, its revision, dimension, passage prefix, corpus fingerprint and chunk rule it was built from.';
    COMMENT ON TABLE asistente.ayuda_fragmento IS
        'Embedded Help Center fragments, one generation at a time. Queries must filter by model and dimension and join the active generation: the column is dimensionless.';
END
$asistente_ayuda$;

-- The vocabulary of 010 plus `ayuda_descartada` (design D8): the user dismissed the help list.
-- Replaced rather than appended: PostgreSQL cannot widen a CHECK in place. 010's guarded block
-- skips when the constraint exists, so each run ends with this one.
ALTER TABLE asistente.registro_analitico DROP CONSTRAINT IF EXISTS registro_analitico_causa_valida;
ALTER TABLE asistente.registro_analitico ADD CONSTRAINT registro_analitico_causa_valida CHECK (causa IS NULL OR causa IN ('proveedor_no_disponible', 'proveedor_saturado', 'timeout_proveedor', 'credencial_rechazada', 'modelo_no_encontrado', 'error_del_proveedor', 'techo_de_llamadas', 'presupuesto_del_turno', 'generacion_cortada', 'respuesta_ininteligible', 'validador_rechazo', 'plan_invalido', 'sin_privilegio_de_datos', 'error_del_motor', 'timeout_de_sentencia', 'excepcion', 'resultado_vacio', 'cupo_agotado', 'tope_organizacional', 'mantenimiento', 'acceso_revocado', 'turno_concurrente', 'ayuda_descartada'));
