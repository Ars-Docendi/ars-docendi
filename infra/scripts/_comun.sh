#!/usr/bin/env bash
# Helpers compartidos por los scripts de infra. Se sourcea, no se ejecuta.
#
#   source "$(dirname "$0")/_comun.sh"
#
# Convenciones:
#   - Credenciales admin de Postgres por libpq: PGHOST, PGPORT, PGUSER, PGPASSWORD.
#   - El ambiente se identifica por su nombre determinístico: prod | staging | pr-<N>.

set -euo pipefail
declare -a LOCKS_ADQUIRIDOS=()

# --- Logging estructurado (clave=valor, parseable) ---
_log() {
  local nivel="$1"; shift
  local ts; ts="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
  echo "ts=${ts} nivel=${nivel} $*" >&2
}
log_info()  { _log INFO  "$@"; }
log_warn()  { _log WARN  "$@"; }
log_error() { _log ERROR "$@"; }
fatal()     { log_error "$@"; exit 1; }

# Configuración no secreta, validada antes de aprovisionar o parar servicios.
exigir_configuracion_backups() {
  BACKUP_VOLUME_PREFIX="${BACKUP_VOLUME_PREFIX:-arsdocendi-backups}"
  BACKUP_RETENTION_DAYS="${BACKUP_RETENTION_DAYS:-7}"
  [[ "$BACKUP_VOLUME_PREFIX" =~ ^[a-zA-Z0-9][a-zA-Z0-9_.-]*$ ]] || fatal 'msg="BACKUP_VOLUME_PREFIX inválido"'
  [[ "$BACKUP_RETENTION_DAYS" =~ ^[1-9][0-9]*$ ]] || fatal 'msg="BACKUP_RETENTION_DAYS debe ser entero positivo"'
  export BACKUP_VOLUME_PREFIX BACKUP_RETENTION_DAYS
}

# Reserva atómica en el daemon, no en /tmp del runner efímero. Una interrupción
# externa deja el lock cerrado: el operador verifica escritores y lo libera.
adquirir_lock_ambiente() {
  local ambiente="$1"
  [[ "$ambiente" =~ ^recovery-[a-z0-9][a-z0-9-]{0,30}$ ]] || validar_ambiente "$ambiente"
  local prefijo="${LOCK_PREFIX:-arsdocendi-lock}"
  [[ "$prefijo" =~ ^[a-zA-Z0-9][a-zA-Z0-9_.-]*$ ]] || fatal 'msg="prefijo de lock inválido"'
  local nombre="$prefijo-$ambiente"
  if [[ "${ARS_LOCK_AMBIENTE:-}" == "$ambiente" && -n "${ARS_LOCK_TOKEN:-}" ]]; then
    local propietario
    propietario="$(docker inspect --format '{{ index .Config.Labels "arsdocendi.lock-owner" }}' "$nombre")"
    [[ "$propietario" == "$ARS_LOCK_TOKEN" ]] || fatal 'msg="lock heredado inválido"'
    return
  fi
  local token
  token="$(openssl rand -hex 16)"
  while ! docker create --name "$nombre" --label "arsdocendi.lock=$ambiente" \
    --label "arsdocendi.lock-owner=$token" "$IMAGEN_PSQL" true >/dev/null 2>&1; do
    docker inspect "$nombre" >/dev/null 2>&1 || fatal 'msg="no se pudo adquirir lock Docker"'
    sleep 2
  done
  LOCKS_ADQUIRIDOS+=("$nombre")
  LOCK_AMBIENTE="$nombre"
  export ARS_LOCK_AMBIENTE="$ambiente" ARS_LOCK_TOKEN="$token"
}
liberar_lock_ambiente() {
  local nombre
  for nombre in "${LOCKS_ADQUIRIDOS[@]}"; do docker rm "$nombre" >/dev/null; done
  LOCKS_ADQUIRIDOS=()
}

# Nombre de la base aislada del ambiente: arsdocendi_<ambiente con '-' -> '_'>.
# pr-123 -> arsdocendi_pr_123 ; staging -> arsdocendi_staging ; prod -> arsdocendi_prod
nombre_base() {
  local ambiente="$1"
  [[ -n "$ambiente" ]] || fatal "msg=\"ambiente vacío\""
  echo "arsdocendi_$(echo "$ambiente" | tr '-' '_')"
}

# Valida que el nombre de ambiente tenga forma esperada (prod|staging|presentacion|pr-<N>).
validar_ambiente() {
  local ambiente="$1"
  if [[ ! "$ambiente" =~ ^(prod|staging|presentacion|pr-[0-9]+)$ ]]; then
    fatal "msg=\"ambiente inválido\" ambiente=\"${ambiente}\" esperado=\"prod|staging|presentacion|pr-<N>\""
  fi
}

# Hostname público: prod conserva su identidad interna, pero usa el dominio raíz.
hostname_publico() {
  local ambiente="$1" dominio="$2"
  validar_ambiente "$ambiente"
  if [[ "$ambiente" == "prod" ]]; then
    printf '%s' "$dominio"
  else
    printf '%s.%s' "$ambiente" "$dominio"
  fi
}

# Solo permite operaciones DESTRUCTIVAS sobre ambientes descartables.
# prod NUNCA es destruible por estos scripts; solo staging y pr-N.
exigir_ambiente_destruible() {
  local ambiente="$1"
  validar_ambiente "$ambiente"
  if [[ "$ambiente" == "prod" ]]; then
    fatal "msg=\"operación destructiva PROHIBIDA sobre prod\" ambiente=\"prod\""
  fi
  if [[ ! "$ambiente" =~ ^(staging|pr-[0-9]+)$ ]]; then
    fatal "msg=\"ambiente no destruible\" ambiente=\"${ambiente}\""
  fi
}

# Red Docker interna donde vive Postgres (no expuesto al host: ver infra/README §2)
# e imagen que trae el cliente psql (pin a la versión del server). Override por env.
RED_DATOS="${RED_DATOS:-arsdocendi-datos}"
IMAGEN_PSQL="${IMAGEN_PSQL:-postgres:18-alpine}"

SEAWEEDFS_IMAGE="${SEAWEEDFS_IMAGE:-chrislusf/seaweedfs@sha256:ce9e796f1fe6f06968f4c04bdaf8f678dad9c8acdfef3d244133d71bfa6bf882}"
AWS_CLI_IMAGE="${AWS_CLI_IMAGE:-amazon/aws-cli@sha256:406f8b70a2b145be023df0d26088b796e36c4b8664b3bb00e037bfc2eb54561d}"

storage_scope_for() {
  local ambiente="$1"
  if [[ "$ambiente" == "prod" ]]; then
    printf 'prod'
  else
    printf 'shared-nonprod'
  fi
}

storage_scope_suffix_for() {
  printf '%s' "$(storage_scope_for "$1")" | tr '-' '_'
}

# En el host no-prod cada bucket de staging/PR usa su propia colección/volumen.
# El máximo automático basado en disco libre bloqueaba nuevas PR al llegar a 4.
seaweedfs_volume_max_for() {
  if [[ "$1" == prod ]]; then printf '0'; else printf '8'; fi
}
seaweedfs_volume_size_limit_for() {
  if [[ "$1" == prod ]]; then printf '1024'; else printf '128'; fi
}
configurar_capacidad_seaweedfs() {
  local ambiente="$1"
  SEAWEEDFS_VOLUME_MAX="${SEAWEEDFS_VOLUME_MAX:-$(seaweedfs_volume_max_for "$ambiente")}"
  SEAWEEDFS_VOLUME_SIZE_LIMIT_MB="${SEAWEEDFS_VOLUME_SIZE_LIMIT_MB:-$(seaweedfs_volume_size_limit_for "$ambiente")}"
  [[ "$SEAWEEDFS_VOLUME_MAX" =~ ^(0|[1-9][0-9]*)$ ]] || fatal 'msg="SEAWEEDFS_VOLUME_MAX inválido"'
  [[ "$SEAWEEDFS_VOLUME_SIZE_LIMIT_MB" =~ ^[1-9][0-9]*$ ]] || fatal 'msg="SEAWEEDFS_VOLUME_SIZE_LIMIT_MB inválido"'
}

storage_project_for() {
  local ambiente="$1"
  if [[ "$ambiente" == "prod" ]]; then
    printf 'arsdocendi-storage-prod'
  else
    printf 'arsdocendi-storage-nonprod'
  fi
}

antivirus_project() {
  printf 'arsdocendi-antivirus-shared'
}

seaweedfs_host_for() {
  local ambiente="$1"
  if [[ "$ambiente" == "prod" ]]; then
    printf 'seaweedfs-prod'
  else
    printf 'seaweedfs-nonprod'
  fi
}

clamav_host_for() {
  printf 'clamav-shared'
}

seaweedfs_app_access_for() {
  local ambiente="$1"
  printf 'app_%s' "${ambiente//-/_}"
}

seaweedfs_app_user_for() {
  seaweedfs_app_access_for "$1"
}

seaweedfs_app_secret_for() {
  local ambiente="$1" root_secret="$2"
  printf 'arsdocendi/seaweedfs/%s:%s' "$ambiente" "$root_secret" | sha256sum | cut -d' ' -f1
}

# Ejecuta comandos administrativos de SeaweedFS dentro del contenedor activo.
# La salida puede contener credenciales; los consumidores deben redirigirla.
seaweedfs_shell() {
  local container_id="$1" command="$2"
  printf '%s\n' "$command" | docker exec -i "$container_id" weed shell
}

seaweedfs_configure_app() {
  local container_id="$1" access_key="$2" secret_key="$3" bucket="$4"
  seaweedfs_shell "$container_id" \
    "s3.configure -access_key=$access_key -secret_key=$secret_key -user=$access_key -buckets=$bucket -actions=Read,Write,List,Tagging -apply"
}

seaweedfs_remove_app() {
  local container_id="$1" access_key="$2"
  seaweedfs_shell "$container_id" \
    "s3.configure -access_key=$access_key -user=$access_key -delete -apply"
}

# Ejecuta AWS CLI contra el endpoint S3 privado sin exponerlo al host.
# Las credenciales viajan como variables de entorno y nunca forman parte de la URL.
seaweedfs_aws() {
  local network="$1" access_key="$2" secret_key="$3" endpoint_host="$4"
  shift 4
  docker run --rm -i --network "$network" \
    -e "AWS_ACCESS_KEY_ID=$access_key" \
    -e "AWS_SECRET_ACCESS_KEY=$secret_key" \
    -e AWS_DEFAULT_REGION=us-east-1 \
    -e AWS_S3_ADDRESSING_STYLE=path \
    "$AWS_CLI_IMAGE" \
    --endpoint-url "http://$endpoint_host:8333" "$@"
}

# Corre psql en un contenedor efímero adjunto a la red de datos. El host del runner
# NO trae cliente psql ni alcanza a 'arsdocendi-postgres' (5432 sin publicar), así
# que toda invocación a psql pasa por acá. Reenvía credenciales libpq por -e.
# Los args extra de `docker run` (p. ej. -e PGDATABASE=... o -v para montar un .sql)
# van ANTES de la imagen:
#   psql_en_docker [args-docker...] "$IMAGEN_PSQL" psql [args-psql...]
psql_en_docker() {
  docker run --rm -i --network "$RED_DATOS" \
    -e PGHOST -e PGPORT -e PGUSER -e PGPASSWORD \
    "$@"
}

# psql como admin contra la base 'postgres' (para CREATE/DROP DATABASE).
psql_admin() {
  psql_en_docker -e PGDATABASE=postgres "$IMAGEN_PSQL" \
    psql -v ON_ERROR_STOP=1 -tA "$@"
}

# ¿Existe la base?  existe_base <nombre_base> -> 0 si existe
existe_base() {
  local base="$1"
  local res
  res="$(psql_admin -c "SELECT 1 FROM pg_database WHERE datname = '${base}';")"
  [[ "$res" == "1" ]]
}
# ¿Existe el rol?  existe_rol <nombre_rol> -> 0 si existe
# Los roles son objetos de CLUSTER: viven fuera de cualquier base y sobreviven
# a un DROP DATABASE. Por eso el alta y la baja se manejan explícitamente.
existe_rol() {
  local rol="$1"
  local res
  res="$(psql_admin -c "SELECT 1 FROM pg_roles WHERE rolname = '${rol}';")"
  [[ "$res" == "1" ]]
}

# psql como admin contra la base de UN ambiente (para DDL que debe ejecutarse
# dentro de esa base, p. ej. DROP OWNED BY).  psql_base <base> [args-psql...]
psql_base() {
  local base="$1"; shift
  psql_en_docker -e "PGDATABASE=${base}" "$IMAGEN_PSQL" \
    psql -v ON_ERROR_STOP=1 -tA "$@"
}

# Installs pgvector into the running PostgreSQL server when it is missing, without
# changing its image or restarting it. The extension files are compiled from
# infra/postgres/Dockerfile and copied into the data volume; PostgreSQL 18 loads them
# from there through extension_control_path and dynamic_library_path, so they survive
# recreating the container. Idempotent: does nothing when `vector` is already available.
# PR environments never install: they share the server with staging and only verify.
#   asegurar_pgvector <ambiente>
CONTENEDOR_POSTGRES="${CONTENEDOR_POSTGRES:-arsdocendi-postgres}"
DIR_EXTENSIONES="/var/lib/postgresql/extensiones"
asegurar_pgvector() {
  local ambiente="$1" imagen="arsdocendi-pgvector:build" raiz
  local disponible="SELECT 1 FROM pg_available_extensions WHERE name = 'vector';"
  [[ "$(psql_admin -c "$disponible")" == "1" ]] && return 0
  [[ "$ambiente" =~ ^pr- ]] &&
    fatal "msg=\"el servidor no trae pgvector y un ambiente de PR no lo instala: desplegar staging primero\" ambiente=\"${ambiente}\""
  raiz="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
  log_info msg="instalando pgvector en el servidor" contenedor="$CONTENEDOR_POSTGRES"
  docker build -q -t "$imagen" "$raiz/postgres" >/dev/null
  docker run --rm --entrypoint sh "$imagen" -c \
    'cd /usr/local && tar c lib/postgresql/vector.so share/postgresql/extension/vector*' |
    docker exec -i "$CONTENEDOR_POSTGRES" sh -c \
      "mkdir -p '$DIR_EXTENSIONES' && tar x -C '$DIR_EXTENSIONES'"
  psql_admin -c "ALTER SYSTEM SET extension_control_path = '${DIR_EXTENSIONES}/share/postgresql:\$system';"
  psql_admin -c "ALTER SYSTEM SET dynamic_library_path = '${DIR_EXTENSIONES}/lib/postgresql:\$libdir';"
  psql_admin -c "SELECT pg_reload_conf();" >/dev/null
  local intento
  for intento in 1 2 3 4 5; do
    [[ "$(psql_admin -c "$disponible")" == "1" ]] && return 0
    sleep 1
  done
  fatal "msg=\"pgvector no quedó disponible tras instalarlo\" contenedor=\"${CONTENEDOR_POSTGRES}\""
}

# Starts the embeddings runtime of the help index (compose.embeddings.yml), one instance per
# host shared by every environment on it. Idempotent, and --no-recreate on purpose: a running
# instance is never replaced by a deploy, because a new model or revision means a planned
# re-embed. Never fatal: without the runtime the help lane is skipped and the turn goes on, and
# the backend indexer retries on its own until the runtime answers (the first start downloads
# the model). PR environments never start it; neither does an environment whose
# ASISTENTE_URL_EMBEDDINGS is empty (lane off) or points somewhere else.
#   asegurar_embeddings <ambiente>
URL_EMBEDDINGS_POR_DEFECTO="http://arsdocendi-embeddings:80"
asegurar_embeddings() {
  local ambiente="$1" raiz
  [[ "$ambiente" =~ ^pr- ]] && return 0
  [[ "${ASISTENTE_URL_EMBEDDINGS-$URL_EMBEDDINGS_POR_DEFECTO}" == "$URL_EMBEDDINGS_POR_DEFECTO" ]] || return 0
  raiz="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
  if docker compose -p embeddings -f "$raiz/compose/compose.embeddings.yml" up -d --no-recreate >&2; then
    log_info msg="runtime de embeddings en marcha" contenedor="arsdocendi-embeddings"
  else
    log_warn msg="no se pudo iniciar el runtime de embeddings; el carril de ayuda queda omitido" ambiente="$ambiente"
  fi
}

# Escapa un valor para interpolarlo como literal SQL: duplica las comillas
# simples y devuelve el literal ya entrecomillado.
#
# Por qué NO alcanza con "'${valor}'": una contraseña con una comilla simple
# corta la sentencia y el resto se interpreta como SQL. Con standard_conforming_strings
# (default desde PostgreSQL 9.1) duplicar la comilla es el único escape necesario.
#
# Gotcha: este literal NO puede ir dentro de un bloque $$ ... $$. En un string
# dollar-quoted un '$$' en el valor cerraría la cita antes de tiempo. Por eso las
# sentencias de rol de acá son CREATE/ALTER planos, no un DO.
sql_literal() {
  local valor="$1"
  printf "'%s'" "${valor//\'/\'\'}"
}

# Sufijo determinístico del ambiente para nombres de objeto: '-' -> '_'.
# pr-123 -> pr_123 ; staging -> staging ; prod -> prod
sufijo_ambiente() {
  local ambiente="$1"
  [[ -n "$ambiente" ]] || fatal "msg=\"ambiente vacío\""
  echo "$ambiente" | tr '-' '_'
}

# Nombre de un rol de solo lectura del asistente para un ambiente.
#   rol_asistente <ambiente> <basico|pii>
#   prod   -> asistente_ro_prod   / asistente_ro_pii_prod
#   pr-123 -> asistente_ro_pr_123 / asistente_ro_pii_pr_123
#
# Un par de roles POR AMBIENTE y no uno global: los roles son objetos de cluster
# y la instancia es una sola con una base por ambiente. Un rol único sería el
# mismo principal —y la misma contraseña— para producción y para cada ambiente
# efímero de PR, que corre código arbitrario de un pull request sobre la misma
# red de datos. (change asistente-fundaciones, decisión D9.)
rol_asistente() {
  local ambiente="$1"
  local variante="${2:-}"
  local sufijo
  sufijo="$(sufijo_ambiente "$ambiente")"
  case "$variante" in
    basico) echo "asistente_ro_${sufijo}" ;;
    pii)    echo "asistente_ro_pii_${sufijo}" ;;
    *)      fatal "msg=\"variante de rol inválida\" variante=\"${variante}\" esperado=\"basico|pii\"" ;;
  esac
}

# Atributos con los que se crean AMBOS roles del asistente. Explícitos aunque
# varios coincidan con el default: son la frontera del módulo y se leen acá.
#   NOBYPASSRLS  el asistente queda sujeto a las policies de RLS — es el
#                mecanismo de contención de alcance por actor, no una decoración.
#   NOINHERIT    si mañana alguien le da membresía en otro rol, no hereda sus
#                privilegios de forma implícita.
ATRIBUTOS_ROL_ASISTENTE="NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT"

# Alta o actualización idempotente de un rol con LOGIN.
#   asegurar_rol_login <rol> <password> [atributos]
# Nunca loguea la contraseña.
asegurar_rol_login() {
  local rol="$1"
  local password="$2"
  local atributos="${3:-}"
  local literal
  literal="$(sql_literal "$password")"

  if existe_rol "$rol"; then
    psql_admin -c "ALTER ROLE \"${rol}\" WITH LOGIN PASSWORD ${literal} ${atributos};"
    log_info msg="rol actualizado" rol="$rol"
  else
    psql_admin -c "CREATE ROLE \"${rol}\" WITH LOGIN PASSWORD ${literal} ${atributos};"
    log_info msg="rol creado" rol="$rol"
  fi
}
