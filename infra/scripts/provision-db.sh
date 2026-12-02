#!/usr/bin/env bash
# Aprovisiona la base AISLADA de un ambiente (D7: una base por ambiente) y los
# roles que deben existir ANTES que cualquier tabla.
# Idempotente: si la base/roles ya existen, no falla.
#
# Uso:
#   provision-db.sh <ambiente>
#
# Variables requeridas:
#   PGHOST PGPORT PGUSER PGPASSWORD   credenciales ADMIN de Postgres (libpq)
#   APP_DB_USER                       rol de la app para este ambiente (p. ej. app_pr_123)
#   APP_DB_PASSWORD                   password del rol de la app (inyectado en runtime)
#   ASISTENTE_RO_PASSWORD             password del rol de lectura del asistente
#   ASISTENTE_RO_PII_PASSWORD         password del rol de lectura con datos personales
#
# ALCANCE: acá va SOLO lo que debe existir antes que las tablas — CREATE ROLE,
# GRANT CONNECT y search_path. Los GRANT USAGE / GRANT SELECT del asistente van
# en una migración del módulo, NO acá: spin-up.sh corre este script en el paso 1
# sobre una base VACÍA, así que un `GRANT ... ON ALL TABLES` escrito acá otorgaría
# exactamente nada y no fallaría — el asistente arrancaría y PostgreSQL devolvería
# `permission denied` en cada consulta. (change asistente-fundaciones, decisión D8.)

source "$(dirname "$0")/_comun.sh"

ambiente="${1:-}"
validar_ambiente "$ambiente"
: "${APP_DB_USER:?msg=\"falta APP_DB_USER\"}"
: "${APP_DB_PASSWORD:?msg=\"falta APP_DB_PASSWORD\"}"
: "${ASISTENTE_RO_PASSWORD:?msg=\"falta ASISTENTE_RO_PASSWORD\"}"
: "${ASISTENTE_RO_PII_PASSWORD:?msg=\"falta ASISTENTE_RO_PII_PASSWORD\"}"
[[ "$APP_DB_USER" == "app_${ambiente//-/_}" ]] ||
  fatal "msg=\"APP_DB_USER no corresponde al ambiente\" ambiente=\"${ambiente}\""

base="$(nombre_base "$ambiente")"
rol_ro="$(rol_asistente "$ambiente" basico)"
rol_ro_pii="$(rol_asistente "$ambiente" pii)"

log_info msg="aprovisionando ambiente" ambiente="$ambiente" base="$base" \
  rol="$APP_DB_USER" rol_asistente="$rol_ro" rol_asistente_pii="$rol_ro_pii"

# --- Roles (objetos de cluster: van antes que la base) ---

# Rol de la app: dueño de la base, con privilegios plenos sobre ella.
asegurar_rol_login "$APP_DB_USER" "$APP_DB_PASSWORD"

# Roles de solo lectura del asistente. Sin privilegios sobre ningún objeto
# todavía: acá solo nacen. Ver ATRIBUTOS_ROL_ASISTENTE en _comun.sh.
asegurar_rol_login "$rol_ro"     "$ASISTENTE_RO_PASSWORD"     "$ATRIBUTOS_ROL_ASISTENTE"
asegurar_rol_login "$rol_ro_pii" "$ASISTENTE_RO_PII_PASSWORD" "$ATRIBUTOS_ROL_ASISTENTE"

# --- Base de datos (CREATE DATABASE no admite IF NOT EXISTS: chequeamos antes) ---
if existe_base "$base"; then
  log_info msg="base ya existe, no se recrea" base="$base"
else
  psql_admin --set=app_db_user="$APP_DB_USER" \
    --set=base="$base" <<'SQL'
CREATE DATABASE :"base" OWNER :"app_db_user";
SQL
  log_info msg="base creada" base="$base"
  # Autorización persistente sólo emitida por la rama que creó esta base.
  psql_en_docker -e "PGDATABASE=$base" "$IMAGEN_PSQL" psql -v ON_ERROR_STOP=1 \
    --set=ambiente="$ambiente" <<'SQL'
CREATE TABLE public.bootstrap_metadata (
  id boolean PRIMARY KEY DEFAULT true CHECK (id),
  ambiente text NOT NULL,
  origen text NOT NULL CHECK (origen = 'provision-db/v1'),
  estado text NOT NULL CHECK (estado IN ('autorizado', 'completado')),
  huella_inicial text,
  creado_en timestamptz NOT NULL DEFAULT now()
);
INSERT INTO public.bootstrap_metadata (ambiente, origen, estado)
VALUES (:'ambiente', 'provision-db/v1', 'autorizado');
SQL
fi

# --- Privilegios a nivel BASE (idempotente) ---

# PUBLIC trae CONNECT y TEMPORARY sobre toda base nueva. Sin este REVOKE:
#   1. el `GRANT CONNECT` de abajo es decorativo — cualquier rol del cluster,
#      incluido el de OTRO ambiente, ya podía conectarse a esta base;
#   2. el asistente podría crear tablas temporales, y pg_temp se busca ANTES
#      que el search_path para resolver relaciones: una tabla temporal puede
#      tapar a una real y cambiar lo que una consulta lee.
# El rol de la app no se ve afectado: recibe sus privilegios explícitamente abajo.
psql_admin -c "REVOKE ALL ON DATABASE \"${base}\" FROM PUBLIC;"
psql_admin -c "GRANT ALL PRIVILEGES ON DATABASE \"${base}\" TO \"${APP_DB_USER}\";"

# Al asistente, CONNECT y nada más: ni CREATE ni TEMPORARY.
psql_admin -c "GRANT CONNECT ON DATABASE \"${base}\" TO \"${rol_ro}\", \"${rol_ro_pii}\";"

# search_path vacío: todo nombre de objeto debe ir calificado con su schema.
# Es la contrapartida del REVOKE de arriba — deja sin efecto cualquier intento de
# resolver un nombre por ambiente en vez de por schema, y hace que la SQL generada
# sea explícita sobre qué tabla toca. Consecuencia para quien escriba consultas:
# también las funciones de extensiones se llaman calificadas (`public.unaccent(...)`).
psql_admin -c "ALTER ROLE \"${rol_ro}\"     IN DATABASE \"${base}\" SET search_path = '';"
psql_admin -c "ALTER ROLE \"${rol_ro_pii}\" IN DATABASE \"${base}\" SET search_path = '';"

# Cota de tiempo DEL LADO DEL SERVIDOR para los dos roles de lectura.
#
# El ejecutor del carril ya fija `statement_timeout` transaction-local en cada
# consulta generada, pero es la única de las cuatro conexiones de lectura del
# módulo que lo hace: el proveedor de esquema, el índice de entidades y el
# catálogo de capacidades corren con el default de Npgsql —30 s, el doble del
# `TimeoutDeComandoSegundos` que el propio módulo eligió—. Acá la cota deja de
# depender de que cada consumidor se acuerde de ponerla.
#
# Va como atributo del ROL y no en el DDL del módulo: `PrivilegiosAsistente`
# corre con la cadena del dueño, y el dueño no puede `ALTER ROLE` de otro rol
# —los dos de lectura son NOSUPERUSER NOCREATEROLE, ver `_comun.sh`—.
#
# 8 s, el mismo valor que `TimeoutDeSentenciaMs`: un turno que tarda más que eso
# ya perdió, y una consulta generada con un producto cartesiano ocuparía un
# backend mucho después de que el cliente se haya ido. Un ambiente que necesite
# otro valor lo cambia acá, no en veinte lugares.
psql_admin -c "ALTER ROLE \"${rol_ro}\"     IN DATABASE \"${base}\" SET statement_timeout = '8s';"
psql_admin -c "ALTER ROLE \"${rol_ro_pii}\" IN DATABASE \"${base}\" SET statement_timeout = '8s';"

# pgvector, created here as admin and in the app database. The extension is not
# trusted, so the app role cannot create it (`permission denied to create extension`),
# and the Asistente migration 013 only finds it ready here. IF NOT EXISTS makes the
# step idempotent. It must be in `public`: the read-only roles run with an empty
# search_path and nothing in the `asistente` schema depends on it being elsewhere.
# Sin pgvector en el servidor (imagen `postgres:18-alpine` pelada) CREATE EXTENSION
# fallaría con un error de libpq poco claro: se corta antes, sin tocar nada, diciendo
# qué imagen hace falta.
if [[ "$(psql_base "$base" -c "SELECT 1 FROM pg_available_extensions WHERE name = 'vector';")" != "1" ]]; then
  fatal "msg=\"el servidor no trae pgvector: usá la imagen arsdocendi-postgres:18-pgvector0.8.7 (infra/postgres/Dockerfile); ver infra/README.md, sección 2a\" base=\"${base}\""
fi
psql_base "$base" -c "CREATE EXTENSION IF NOT EXISTS vector WITH SCHEMA public;"

log_info msg="aprovisionamiento OK" ambiente="$ambiente" base="$base"
