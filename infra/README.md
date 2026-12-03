# Infra — ambientes persistentes y previews con teardown explícito

Plataforma temporal de dos hosts aislados: la PC Debian **principal** y una VM
Proxmox **secundaria**. `prod` (desde `main`) corre **sólo en Debian**, en
`https://<DOMINIO>`; `staging` (desde `develop`) y `pr-N` (uno por PR) corren
**sólo en Proxmox**, en `staging.<DOMINIO>` y `pr-N.<DOMINIO>`. Cada host tiene
su propio PostgreSQL, SeaweedFS, ClamAV y redes Docker. No hay LB, deploy dual,
replicación ni failover: una caída de Debian deja producción indisponible.
El proyecto Compose `prod`, la base `arsdocendi_prod` y el Environment `prod`
conservan sus nombres. Esta es la topología objetivo, no evidencia de activación.

Stack: **Docker Compose + Traefik + Cloudflare Tunnel**. Topología completa en
[docs/architecture/infrastructure.md](../docs/architecture/infrastructure.md).

## Layout

| Carpeta        | Contenido                                                                                                                                        |
| -------------- | ------------------------------------------------------------------------------------------------------------------------------------------------ |
| `compose/`     | Servicios parametrizados por ambiente (`compose.base.yml`), SeaweedFS (`compose.storage.yml`), ClamAV (`compose.antivirus.yml`) y `.env.example` |
| `traefik/`     | Config estática y dinámica de Traefik; convención de labels en su README                                                                         |
| `cloudflared/` | Ingress del túnel de Proxmox (`config.yml`) y de Debian (`config-principal.yml`)                                                                 |
| `scripts/`     | Provisioning, seed, spin-up/teardown, backups y smoke. El encabezado de cada script documenta su uso                                             |
| `ollama/`      | Instancia Docker independiente de Ollama                                                                                                         |
| `runners/`     | Runner efímero de GitHub Actions y su unit systemd                                                                                               |
| `tests/`       | Tests (`node --test`) de los scripts de infraestructura                                                                                          |
| `Makefile`     | Atajos de operación manual (`up`, `down`, `logs`, `ps` y operaciones explícitas de datos)                                                        |

CI relacionada en `.github/workflows/`: `deploy-prod`, `deploy-staging`,
`pr-env-deploy`, `pr-env-teardown`.

La matriz de variables, secrets y gates de GitHub está en
[`docs/operations/github-pr-deploy.md`](../docs/operations/github-pr-deploy.md).

La instancia Docker independiente de Ollama se instala siguiendo
[`docs/operations/ollama-compartido.md`](../docs/operations/ollama-compartido.md),
sin modificar los despliegues de las aplicaciones.

## Operación manual

```bash
cd infra
# (exportar antes las variables de .env.example raíz)
make up   AMBIENTE=pr-123
make logs AMBIENTE=pr-123
make ps   AMBIENTE=pr-123
make down AMBIENTE=pr-123
```

El Makefile también define `reset`, `backup`, `backups` y `restore`; son operaciones explícitas, no parte del deploy.

---

# Runbook — provisioning del host (una sola vez)

Pasos **manuales** para dejar cada host listo para que CI despliegue. Se hacen
una vez por host, en orden; los pasos de previews se hacen sólo en Proxmox.
La configuración de Cloudflare DNS/túneles y el registro de runners son
responsabilidad exclusiva del operador, fuera del repositorio. La topología está en
[docs/architecture/infrastructure.md](../docs/architecture/infrastructure.md).

Orden de dependencias: redes → Postgres → Traefik → cloudflared → runners.
Traefik debe estar arriba **antes** que cualquier ambiente (los rutea); y
cloudflared **después** de Traefik (lo tiene como upstream).

## 1. Hosts de aplicación

La PC principal usa Debian nativo; la secundaria corre en una **VM Proxmox**
(no LXC). Debian requiere recursos para producción (PostgreSQL, SeaweedFS
prod y ClamAV); Proxmox para staging/previews (PostgreSQL, SeaweedFS no-prod
y ClamAV). No aprovisionar staging/previews en Debian ni prod nuevo en la VM.

1. Preparar ambos hosts con CPU/RAM y Docker Engine + Compose plugin; dimensionar
   Proxmox también para los `pr-N` esperados.
2. Crear **en cada host** las redes locales que comparten sus contenedores:
   ```bash
   docker network create traefik
   docker network create arsdocendi-datos
   ```
3. Clonar el repo en `/opt/ars-docendi/repo` en la rama **`main`** (línea estable)
   en ambos hosts.
   De este checkout salen los configs montados de Traefik, las plantillas de
   cloudflared (materializadas fuera de Git) y las unidades de los runners → debe ser código revisado de `main`, nunca
   una rama de trabajo. La CI **no** usa este checkout (cada job hace su propio
   `checkout`).

   Re-sincronizar tras cambios de infra:

   ```bash
   git -C /opt/ars-docendi/repo pull --ff-only origin main
   ```

   Si cambian las unidades de runners, el operador recarga/reinicia los servicios
   conforme a su política de administración; no ejecutar tareas privilegiadas
   desde esta aplicación del cambio.

## 2. PostgreSQL por host

En **cada host**, una instancia local para sus ambientes, en la red
`arsdocendi-datos`, nombre `arsdocendi-postgres` (= `PGHOST`) y volumen
persistente **local**. Sólo Proxmox aloja las bases `pr-N`. El usuario **admin**
(`CREATE/DROP DATABASE`) es distinto del de la app; su password es secret.

> **Frontera de red**: NO se publica 5432 (sin `-p`). Postgres solo es alcanzable
> por la red interna de Docker, nunca por el host público ni el túnel.

```bash
read -rs PGADMIN_PASSWORD && export PGADMIN_PASSWORD   # no queda en el historial

docker run -d \
  --name arsdocendi-postgres \
  --network arsdocendi-datos \
  --restart unless-stopped \
  -e POSTGRES_USER=postgres \
  -e POSTGRES_PASSWORD="${PGADMIN_PASSWORD}" \
  -e POSTGRES_DB=postgres \
  -v arsdocendi-pgdata:/var/lib/postgresql \
  --health-cmd='pg_isready -U postgres' \
  --health-interval=10s --health-timeout=5s --health-retries=5 \
  postgres:18-alpine

docker inspect -f '{{.State.Health.Status}}' arsdocendi-postgres   # -> healthy
docker port arsdocendi-postgres                                    # -> (vacío)
```

### 2a. Imagen de PostgreSQL con pgvector

Los hosts siguen corriendo `postgres:18-alpine` tal cual: no hay imagen propia publicada ni
cambio de contenedor. El deploy (`spin-up.sh` -> `provision-db.sh`) instala pgvector 0.8.7
en el servidor **en marcha** cuando falta, sin reiniciarlo.

Cómo funciona (`asegurar_pgvector` en [`scripts/_comun.sh`](scripts/_comun.sh)):

1. Si `pg_available_extensions` ya lista `vector`, no hace nada (idempotente).
2. Construye localmente [`infra/postgres/Dockerfile`](postgres/Dockerfile) (misma base
   Alpine/musl y mismo major de PostgreSQL; pgvector compilado del tag con su commit
   fijado, `OPTFLAGS=""` para correr en cualquier x86-64) y copia `vector.so` y los
   archivos de la extensión al contenedor, a `/var/lib/postgresql/extensiones` **dentro
   del volumen de datos**.
3. Ejecuta `ALTER SYSTEM SET extension_control_path` y `dynamic_library_path` apuntando a
   ese directorio, más `pg_reload_conf()`. PostgreSQL 18 los toma sin reinicio, y como los
   archivos viven en el volumen, sobreviven a recrear el contenedor.
4. `provision-db.sh` crea luego `vector` como admin (`CREATE EXTENSION IF NOT EXISTS`);
   `restore-storage.sh` hace lo mismo en el destino, así que restaurar sobre un servidor
   nuevo y vacío también funciona.

- **`CONTENEDOR_POSTGRES`** (`scripts/_comun.sh`, por defecto `arsdocendi-postgres`): nombre
  del contenedor que recibe los archivos. Cambiarlo sólo si el servidor corre con otro nombre
  (los ensayos de `infra/tests/` pasan el de su contenedor descartable).
- **Sólo staging y prod instalan.** Un ambiente de PR (`pr-N`) comparte el servidor con
  staging: si falta la extensión, sólo verifica y aborta con
  `el servidor no trae pgvector y un ambiente de PR no lo instala`. Desplegar staging primero.
- **Dev**: `docker-compose.yml`, los tests de backend y `scripts/eval-ollama.sh` construyen
  `infra/postgres` y lo corren directamente (la capa cacheada hace instantáneos los builds
  siguientes). Los tests de infra usan `postgres:18-alpine` y ejercitan la instalación.
- **`IMAGEN_PSQL`** (`scripts/_comun.sh`) sigue siendo `postgres:18-alpine`: sólo se usa
  como cliente `psql`/`pg_restore`.
- **La extensión la crea un administrador**: `vector` no es una extensión de confianza,
  así que el rol de la app no puede crearla (`permission denied to create extension`). Con
  la extensión ya creada, el `CREATE EXTENSION IF NOT EXISTS` que luego ejecute el rol de
  la app es un no-op (verificado).
- **Rollback**: `ALTER SYSTEM RESET extension_control_path;`,
  `ALTER SYSTEM RESET dynamic_library_path;`, `SELECT pg_reload_conf();` y borrar
  `/var/lib/postgresql/extensiones` dentro del contenedor. Antes, `DROP EXTENSION vector`
  en cada base que la haya creado (si no, PostgreSQL no podrá cargar `vector.so`). El
  cluster no se modifica: sólo se agregaron archivos al volumen.
- **Actualizar PostgreSQL a otro major** (p. ej. 19) exige reconstruir: el `vector.so` está
  compilado contra el major instalado. Actualizar el `FROM` del Dockerfile, borrar el
  directorio de extensiones y dejar que el siguiente deploy lo regenere.
- **Actualizar pgvector**: cambiar `PGVECTOR_VERSION` y `PGVECTOR_COMMIT` en el Dockerfile,
  borrar el directorio de extensiones, desplegar y ejecutar
  `ALTER EXTENSION vector UPDATE` como admin en cada base.

Si `docker port arsdocendi-postgres` muestra `0.0.0.0:5432` o `[::]:5432`, el
host **no** cumple la frontera de red: corregir la publicación del contenedor
en una ventana de mantenimiento, preservando el volumen y verificando antes
un backup/restauración. No confundir un firewall externo con la ausencia de un
puerto Docker publicado ni recrear PostgreSQL sin plan de recuperación.

Credenciales admin para scripts/CI: `PGHOST=arsdocendi-postgres`, `PGPORT=5432`,
`PGUSER=postgres`, `PGPASSWORD=<el de arriba>` (secret de GitHub). Aislamiento:
**una base por ambiente y por host** (D7), `arsdocendi_<env>`; las crea/borra
`provision-db.sh` / `drop-db.sh`. La misma contraseña de GitHub debe ser válida
en ambas instancias independientes antes de activar cada destino. Debian usa
SeaweedFS `prod`; Proxmox usa `nonprod`. Sus volúmenes son locales: **no
montarlos mediante una ruta al otro host**. Conservar el storage productivo
anterior de la VM hasta la aceptación del corte y autorización de su tratamiento.

> **psql vía contenedor**: como 5432 no se publica y `arsdocendi-postgres` solo
> resuelve dentro de `arsdocendi-datos`, los scripts NO usan un `psql` del host —
> corren el cliente en un contenedor efímero adjunto a esa red (`psql_en_docker`
> en `scripts/_comun.sh`). El host del runner solo necesita Docker, no
> `postgresql-client`. Override: `RED_DATOS`, `IMAGEN_PSQL`.

### 2b. Roles de solo lectura del asistente

`provision-db.sh` crea, además del rol de la app, **dos roles por ambiente** para
el asistente conversacional:

| Rol                           | Para qué                                            |
| ----------------------------- | --------------------------------------------------- |
| `asistente_ro_<ambiente>`     | Lectura sin columnas de datos personales            |
| `asistente_ro_pii_<ambiente>` | Lectura incluyendo las columnas de datos personales |

**Un par por ambiente y no un par global**: los roles son objetos de **cluster** y
la instancia es una sola con una base por ambiente. Un rol único sería el mismo
principal —y la misma contraseña— para producción y para cada ambiente efímero de
PR, que corre código arbitrario de un pull request sobre la misma red de datos.

**Qué hace el provisioning y qué no**: acá solo nacen los roles, con `LOGIN`,
`GRANT CONNECT`, `search_path` vacío y `statement_timeout`. Los `GRANT USAGE` / `GRANT SELECT` por
columna van en una migración del módulo, porque `spin-up.sh` corre el provisioning
en el paso 1 sobre una base **vacía**: un `GRANT ... ON ALL TABLES` escrito acá
otorgaría exactamente nada y no fallaría.

El `statement_timeout = '8s'` va como atributo del **rol en esta base**, y no en
el DDL del módulo, por una razón mecánica: `PrivilegiosAsistente` corre con la
cadena del dueño, y el dueño no puede hacer `ALTER ROLE` sobre otro rol —los dos de
lectura son `NOSUPERUSER NOCREATEROLE`—. Cierra un hueco real: el ejecutor del
carril ya fijaba el timeout transaction-local en cada consulta generada, pero era
la única de las cuatro conexiones de lectura del módulo que lo hacía; el proveedor
de esquema, el índice de entidades y el catálogo de capacidades corrían con el
default de Npgsql, 30 s. Como vive en `pg_db_role_setting` —clave `(base, rol)`—
una base nueva **no lo hereda**, y por eso `verificar-roles-asistente.sh` lo cuenta
igual que al `search_path`. El rol de la app no se toca: sigue sin límite.

El provisioning también hace `REVOKE ALL ON DATABASE ... FROM PUBLIC`. Sin eso, el
`GRANT CONNECT` sería decorativo —PUBLIC trae `CONNECT` sobre toda base nueva, así
que el rol de otro ambiente ya podía conectarse— y el asistente podría crear tablas
temporales, que se resuelven **antes** que el `search_path` y pueden tapar una tabla
real. El rol de la app no se ve afectado: recibe `ALL PRIVILEGES` explícitamente.

**Secrets de CI** (uno por clase de ambiente, además de los de la app):

```
ASISTENTE_RO_PASSWORD_PROD        ASISTENTE_RO_PII_PASSWORD_PROD
ASISTENTE_RO_PASSWORD_STAGING     ASISTENTE_RO_PII_PASSWORD_STAGING
ASISTENTE_RO_PASSWORD_PREVIEW     ASISTENTE_RO_PII_PASSWORD_PREVIEW
```

**El proveedor del modelo va aparte, y por defecto es el simulado.** El backend
recibe `Asistente__Proveedor` y `Asistente__ClaveDelProveedor` desde
`ASISTENTE_PROVEEDOR` y `ASISTENTE_CLAVE`; sin la segunda, `spin-up.sh` **degrada a
`simulado`** en vez de levantar un ambiente que falla recién cuando alguien
pregunta. En los ambientes de PR los dos vienen del environment `pr-preview`, con
los nombres de secret `ASISTENTE__PROVEEDOR` y `ASISTENTE__CLAVEDELPROVEEDOR`.

> **Por qué el default es el simulado y no un descuido.** El job de
> `pr-env-deploy.yml` hace checkout del SHA del PR y corre `spin-up.sh` **desde ese
> checkout**, con los secrets del environment a la vista. Quien pueda abrir un PR y
> conseguir la label `deploy-preview` puede editar ese script. Las dos compuertas
> —la label y los required reviewers del environment— autorizan el **deploy**, no
> auditan el **diff del script**. Una clave real acá tiene que tener presupuesto
> acotado propio; la alternativa más barata es dejar el asistente real sólo en
> staging, que no ejecuta código venido de un PR.

> **Límite conocido**: igual que `APP_DB_PASSWORD_PREVIEW`, los dos secrets
> `*_PREVIEW` los comparten **todos** los pr-N. Los nombres de rol sí son distintos
> por ambiente, y el `REVOKE ... FROM PUBLIC` impide que un pr-N alcance la base de
> otro, pero la contraseña es la misma. Cerrarlo requiere derivar una contraseña por
> ambiente desde un secret base; queda fuera del alcance de esta tarea.

**Baja**: `drop-db.sh` elimina los dos roles con `DROP OWNED BY` + `DROP ROLE` al
destruir la base. Los roles sobreviven a un `DROP DATABASE` —son de cluster—, así
que hay que darlos de baja explícitamente. El rol de la app, en cambio, sigue sin
darse de baja (comportamiento previo, no lo cambia esta tarea).

**Test de humo**: `verificar-roles-asistente.sh <ambiente>` es read-only y comprueba
que los roles existen, que no tienen privilegios de cluster (en particular
`NOBYPASSRLS`, sin el cual las policies de RLS no los contienen), que tienen
`CONNECT` pero no `CREATE` ni `TEMPORARY`, y que no acumularon ningún privilegio de
mutación. `spin-up.sh` lo corre dos veces: después del provisioning y después de las
migraciones.

> No es verificable desde el cluster que dos ambientes no compartan contraseña:
> SCRAM guarda un hash con salt propio por rol, así que dos contraseñas iguales
> producen verificadores distintos. Esa garantía depende de qué valores se inyectan.

### 2c. Runtime de embeddings del índice de ayuda

El índice de ayuda del asistente necesita un modelo de embeddings (`BAAI/bge-m3`, 1024
dimensiones). Corre en su propio contenedor, **una instancia por host**, definido en
[`compose/compose.embeddings.yml`](compose/compose.embeddings.yml): Text Embeddings
Inference `cpu-1.10` fijada por digest, con la revisión del modelo fijada en el comando
(el runtime no la informa).

**Lo inicia el deploy.** `spin-up.sh` llama a `asegurar_embeddings` (`scripts/_comun.sh`)
después de las migraciones y antes de levantar el ambiente: ejecuta el `up -d --no-recreate`
de abajo, así que un contenedor que ya corre no se toca. No lo inician los ambientes de PR
(usan el del host si existe) ni un ambiente con `ASISTENTE_URL_EMBEDDINGS` vacía o apuntando
a otro runtime. Si el arranque falla, el deploy sigue con una advertencia: el carril de ayuda
queda omitido y el indexador del backend reintenta solo hasta que el runtime responda. El
comando manual queda para verificar o para aplicar un cambio planificado:

```bash
docker compose -p embeddings -f infra/compose/compose.embeddings.yml up -d
docker inspect -f '{{.State.Health.Status}}' arsdocendi-embeddings   # -> healthy
docker port arsdocendi-embeddings                                    # -> (vacío)
```

- **Sólo CPU, nunca en el Ollama compartido ni en la GPU**: la 5070 ya está ocupada por el
  modelo de chat. El compose no declara `gpus`, `devices` ni `runtime` y deja
  `CUDA_VISIBLE_DEVICES` vacío; `infra/tests/embeddings.test.mjs` falla si eso cambia.
- **RAM**: `--max-batch-tokens 2048` es obligatorio. Sin él `bge-m3` residente ronda los
  10 GiB; con él, unos 3,1 GiB, con vectores idénticos y arranque en caliente de unos 9 s
  (medido en el spike). El compose limita el contenedor a **4 GiB**
  (`mem_limit`/`memswap_limit`) y a `EMBEDDINGS_LIMITE_CPU` CPUs (4 por defecto). Antes de
  arrancarlo, verificar en cada host que hay esa RAM libre además de PostgreSQL y los
  backends.
- **Acceso sólo interno**: no publica ningún puerto. Vive en la red `arsdocendi-datos` y los
  backends lo alcanzan como `http://arsdocendi-embeddings:80`; `compose.base.yml` se lo
  entrega con `Asistente__Ayuda__UrlDeEmbeddings` (override: `ASISTENTE_URL_EMBEDDINGS`;
  definida y vacía significa runtime ausente, y el carril de ayuda se omite).
- **Primer arranque**: descarga los pesos (unos 2,2 GB) al volumen `arsdocendi-embeddings-hf`;
  tarda unos 2 a 3 minutos (126 s medidos en la PC de desarrollo) y el healthcheck espera hasta 5. Los siguientes arrancan en segundos.
  El host necesita salida a `huggingface.co` sólo en ese primer arranque.
- **Verificación**: `GET /health` responde 200 al estar listo y `GET /info` informa
  `model_id: BAAI/bge-m3`. La memoria residente se mira con `docker stats --no-stream
arsdocendi-embeddings`.
- **Cambiar modelo o revisión** obliga a reindexar la ayuda; no se hace sobre un host en uso
  sin ese plan. Por eso el deploy usa `--no-recreate`: un cambio en el compose no reemplaza
  el contenedor en marcha; se aplica a mano con `up -d`. Detenerlo es seguro (el carril de
  ayuda se omite mientras no responda), pero el próximo deploy de staging o prod lo vuelve a
  iniciar; para dejarlo apagado, definir `ASISTENTE_URL_EMBEDDINGS` vacía en ese ambiente.

## 3. Traefik (reverse proxy interno)

Rutea el túnel hacia el contenedor de cada ambiente leyendo sus labels vía el
Docker provider. Corre como su propio contenedor en la red `traefik`. No gestiona
TLS (lo termina Cloudflare). Detalle en [traefik/README.md](traefik/README.md).

```bash
docker run -d \
  --name traefik \
  --network traefik \
  --restart unless-stopped \
  -p 127.0.0.1:8080:8080 \
  -v /var/run/docker.sock:/var/run/docker.sock:ro \
  -v /opt/ars-docendi/repo/infra/traefik/traefik.yml:/etc/traefik/traefik.yml:ro \
  -v /opt/ars-docendi/repo/infra/traefik/dynamic:/etc/traefik/dynamic:ro \
  traefik:v3
```

> El entrypoint `web` (:80) **no** se publica al host: su único upstream es
> cloudflared por la red interna. El dashboard queda en `127.0.0.1:8080` (solo
> loopback); para verlo, SSH port-forward (ver [traefik/README.md](traefik/README.md)).

Verificar: `docker logs traefik` sin errores y el contenedor `healthy`/`Up`.

## 4. Cloudflare Tunnel + cloudflared

Un túnel por host: `principal` sólo admite el dominio raíz de producción;
`secundaria` admite staging y wildcard de previews, con rechazo exacto
`prod.<DOMINIO> -> http_status:404` **antes del wildcard**. Apex CNAME `@`
apunta al UUID de Debian; `*` y, opcionalmente, `staging` al UUID de Proxmox,
con proxy y flattening del apex. No crear LB ni Worker DNS. Detalle, secuencia
de corte y rollback en [cloudflared/README.md](cloudflared/README.md).

1. Identificar el UUID del túnel que ya sirve Proxmox y **reutilizarlo como
   secundario** si está operativo. Crear un UUID distinto para Debian; no
   cambiar el DNS público hasta validar ambos orígenes. En Debian partir de
   `config-principal.yml`; en Proxmox, de `config.yml`. Reemplazar `example.net`
   y cada UUID en copias protegidas **fuera del repositorio**, materializadas
   como `/etc/cloudflared/config.yml` en cada host, si los túneles son locales.
   No montar el YAML de Git con placeholders. Su `credentials-file` debe ser
   `/etc/cloudflared/credentials.json`, coincidiendo con el montaje siguiente.
   Si el existente es gestionado remotamente con token, configurar las mismas
   rutas en el panel: los YAML son referencia, no se cargan allí.
2. Levantar `cloudflared` en la red `traefik` de **cada host**, con sus
   credenciales de servicio respectivas (ejemplo para un host nuevo; adaptar
   la instalación existente de Proxmox sin reemplazarla a ciegas, **sólo para
   un túnel local con JSON de credenciales**):
   ```bash
   docker run -d \
     --name cloudflared \
     --network traefik \
     --restart unless-stopped \
     -v /etc/cloudflared/config.yml:/etc/cloudflared/config.yml:ro \
     -v /etc/cloudflared/credentials.json:/etc/cloudflared/credentials.json:ro \
     cloudflare/cloudflared:latest tunnel --config /etc/cloudflared/config.yml run
   ```
   Este runbook usa ingress **local**: no sustituir el archivo de configuración
   por un simple `tunnel run --token` salvo que las rutas estén gestionadas y
   comprobadas en el panel de Cloudflare.
3. Programar la actualización de la imagen en **cada host** con
   [`scripts/actualizar-cloudflared.sh`](scripts/actualizar-cloudflared.sh): hace
   `pull`, sale sin cambios si la imagen es la misma, valida el ingress con la
   imagen nueva, recrea el contenedor con los argumentos del paso 2 y restaura
   el anterior si el nuevo no queda corriendo. El corte dura unos segundos.
   Crear `/etc/cron.d/cloudflared` (root, porque usa Docker), con un horario
   distinto en cada host para no cortar ambos túneles a la vez:

   ```cron
   # Debian: lunes 04:17. En Proxmox usar otro minuto/hora, p. ej. 04:47.
   17 4 * * 1 root /opt/ars-docendi/repo/infra/scripts/actualizar-cloudflared.sh >> /var/log/cloudflared-actualizacion.log 2>&1
   ```

   Probarlo una vez a mano con el mismo comando y revisar el log. Sólo aplica
   al túnel local del paso 2; si el contenedor se creó con otros argumentos,
   adaptar el script antes de programarlo. Para fijar una versión en lugar de
   `latest`, exportar `CLOUDFLARED_IMAGEN=cloudflare/cloudflared:<versión>` en
   la línea de cron.

4. Verificar si **Cloudflare Access** ya protege staging y `pr-N`; si no, definir
   la restricción al equipo según la política institucional (panel Zero Trust).
   Los smoke checks deben usar acceso autorizado, sin abrir staging/previews
   para sortear la política institucional.

Verificar rutas y conectividad de cada túnel, DNS público y el hostname de
cada ambiente. La respuesta HTTP por sí sola no demuestra el destino físico:
correlacionarla con logs y contenedores del host previsto. Debian debe rechazar
staging/previews; Proxmox debe rechazar raíz y, tras el corte, `prod.<DOMINIO>`.
No hay simulacro de failover ni conmutación automática.

## 5. Runners self-hosted

Los jobs de deploy corren comandos locales (`docker compose`, `spin-up.sh`, el
Postgres interno), así que cada host tiene un runner confiable. GitHub debe
seleccionar **todas** las etiquetas de la fila correspondiente:

| Host / pool         | Labels requeridas                                | Workflows                         |
| ------------------- | ------------------------------------------------ | --------------------------------- |
| Debian / confiable  | `self-hosted, arsdocendi, confiable, principal`  | deploy `prod`                     |
| Proxmox / confiable | `self-hosted, arsdocendi, confiable, secundaria` | deploy `staging`, teardown `pr-N` |
| Proxmox / efímero   | `self-hosted, arsdocendi, efimero, secundaria`   | build y deploy `pr-N`             |

El build/push de `prod` y `staging` corre **una sola vez por SHA** en un runner
GitHub-hosted. Cada workflow permanente tiene un único deploy local: prod
en principal, staging en secundaria, sin matriz de ubicaciones. Las imágenes
por SHA y los scopes de secretos GitHub existentes se conservan. No dejar un
runner viejo con sólo etiquetas genéricas como destino accidental del teardown.

El efímero usa `--ephemeral` (1 job y se desregistra): obligatorio porque
`pr-env-deploy` corre código de PR con secrets, sin reutilizar workspace ni
credenciales entre jobs.

`config.sh`/`run.sh` salen del **paquete del runner** (_repo → Settings → Actions →
Runners → New self-hosted runner_). El **registration-token** (vida ~1h, un uso) se
copia de ahí o se pide a la API con un **PAT fine-grained** (`Administration: RW`):

```bash
curl -fsS -X POST \
  -H "Authorization: Bearer <GH_PAT>" -H "Accept: application/vnd.github+json" \
  "https://api.github.com/repos/<owner>/<repo>/actions/runners/registration-token" \
  | jq -r .token
```

### 5a. Runners confiables por host (una vez)

```bash
# Ejecutar sobre la PC Debian:
cd /opt/actions-runner-confiable     # paquete ya descomprimido
./config.sh --url https://github.com/<org>/<repo> --token <RUNNER_TOKEN> \
            --name arsdocendi-confiable-principal \
            --labels arsdocendi,confiable,principal --unattended
# El operador instala/inicia el servicio según su política de administración.

# En la VM Proxmox, usar su propia instalación del runner:
./config.sh --url https://github.com/<org>/<repo> --token <RUNNER_TOKEN> \
            --name arsdocendi-confiable-secundaria \
            --labels arsdocendi,confiable,secundaria --unattended
# El operador instala/inicia el servicio según su política de administración.
```

Si un runner ya está registrado, actualizarlo según el procedimiento oficial
de GitHub (no ejecutar `config.sh` dos veces en la misma instalación). Verificar
en **Settings → Actions → Runners** cuál es cada host antes de cambiar las
etiquetas. No inferirlo únicamente del nombre anterior.

### 5b. Pool efímero (auto-respawn, sin tocar nada por PR)

[`respawn-efimero.sh`](runners/respawn-efimero.sh) pide un token fresco, registra
con `--ephemeral`, corre 1 job y sale; el unit template
[`arsdocendi-runner-efimero@.service`](runners/arsdocendi-runner-efimero@.service)
(`Restart=always`) lo relanza. El `@` permite N instancias en paralelo
(`@1`, `@2`, …) → la concurrencia de pr-N es cuántas instancias activás.

Configuración **a cargo del operador, sólo en Proxmox**:

1. Provisionar `/etc/ars-docendi/runner.env` protegido (modo 600, fuera del
   repo), con `GH_OWNER`, `GH_REPO`, `GH_PAT` y
   `RUNNER_LABELS=arsdocendi,efimero,secundaria`; no imprimir sus valores.
2. Preparar un directorio del paquete por instancia, por ejemplo
   `/opt/actions-runners/efimero-1`, con permisos para `arsdocendi-runner`.
3. Instalar la unidad revisada y activar la cantidad de instancias aprobada
   mediante el procedimiento de administración del host. Verificar estado
   del servicio y runners online sin ejecutar trabajos privilegiados aquí.
4. Después de un job, verificar que el runner nuevo conserva `secundaria`: una
   etiqueta aplicada sólo al ID anterior no garantiza persistencia.

> **Aislamiento**: estos runners corren código de PRs en la misma VM que staging,
> no que producción tras aceptar el corte y retirar el runtime antiguo. Lo
> efímero evita el estado residual entre jobs pero no aísla a nivel host; si el riesgo
> lo amerita, mover el pool efímero a una VM aparte.

### 5c. Gates de seguridad pr-N (en GitHub, no en el host)

- Label `deploy-preview` (la aplica un maintainer) — primer gate.
- Environment `pr-preview` con **required reviewers** — segundo gate (aprobación manual).
- Nunca `pull_request_target` (evita filtrar secrets a código de forks).

El cierre del PR dispara `pr-env-teardown` **sólo en Proxmox**. Si el evento
de cierre se pierde, un operador debe ejecutar `infra/scripts/teardown.sh pr-N`
en esa VM tras comprobar el estado del PR; no existe limpieza periódica.

## 6. Verificación end-to-end

Con todo preparado, verificar un deploy productivo autorizado **sólo en Debian**,
y staging más un ciclo `pr-N`/teardown **sólo en Proxmox**. Esto requiere evidencia
del operador; una validación local no lo certifica. Comprobar por host:

```bash
docker network inspect traefik arsdocendi-datos >/dev/null
docker inspect -f '{{.State.Health.Status}}' arsdocendi-postgres
docker port arsdocendi-postgres # sin puertos publicados
docker compose ls --all        # Debian sólo prod; Proxmox staging/pr-N tras el corte
```

Luego comprobar el camino HTTP, respetando Access:

```bash
# Sólo en Proxmox, o disparar deploy-staging desde CI:
make up AMBIENTE=staging
curl -I https://staging.<dominio>                    # frontend vía túnel
curl -fsS https://staging.<dominio>/api/designaciones/ping # GET del backend (200)
```

> Seed: `spin-up.sh` evalúa `seed.sh` sólo en ambientes **no-prod**. Inicializa
> una vez mediante bootstrap reconocido y marcador transaccional; redeploy no
> pisa ediciones. Nunca copia prod ni SGA a staging/pr-N.

### Corte productivo reversible (operador)

Antes de cambiar DNS, registrar decisión explícita de **transferir base y
objetos con backup/restore verificable** o **iniciar vacío con aprobación**.
Acordar ventana de mantenimiento, controlar escrituras del origen y revisar
callbacks SSO/allowed origins/enlaces reales, sin inventar callbacks. Verificar
frontend, API, login, escrituras y adjuntos de Debian antes de aceptar el corte.

Aceptado el corte, bloquear `prod.<DOMINIO>` antes del wildcard de Proxmox y
retirar su runtime, **preservando base, volúmenes, objetos y backups hasta
autorización**. No usar teardown/reset de previews para retirar producción.
Rollback: restaurar DNS/ingress y workflow anteriores de forma coordinada;
si Debian recibió escrituras, resolver su recuperación antes de reabrir el
prod anterior. No hay sincronización ni failover que resuelva ese problema.
El procedimiento está en el [runbook de storage](../docs/operations/storage-runbook.md#corte-de-producción-de-proxmox-a-debian).

El retiro futuro de Proxmox requiere decidir el destino de staging/previews
y tratar sus datos antes de apagar wildcard/túnel/runners/VM. No se trasladan
implícitamente a Debian ni afectan la independencia de producción.

### Persistencia, backup y recuperación

El deploy ordinario conserva filas, auditoría, buckets y adjuntos. No ejecuta
`drop-db.sh`, `purge-storage.sh` ni `down -v`. El lock atómico del daemon se
comparte con teardown/backup/seed/reset y no depende del filesystem del runner.
Con pendientes sobre base existente, primero detiene backend y obtiene backup
conjunto verificable; luego revalida estado/preview, migra, inicializa seed sólo
si corresponde y exige smoke de SHA, pings, DB read-only y cero pendientes.
Una falla no restaura ni reconstruye automáticamente; se preserva recuperación.

```bash
# Redeploy persistente (credenciales inyectadas, imágenes por SHA completo).
infra/scripts/spin-up.sh staging
# Reset explícito, destructivo, sólo no-prod; backups se conservan.
RESET_AUTHORIZED=pr-123 infra/scripts/reset.sh pr-123
# Backup privado, con escritores detenidos.
infra/scripts/backup-storage.sh staging
infra/scripts/backup-volume.sh staging list
# Recovery en destino nuevo y sin ingress, mismo host.
RECOVERY_AUTHORIZED=recovery-ensayo infra/scripts/restore-storage.sh \
  recovery-ensayo volume:staging:<snapshot>
```

El seed declara su versión pero una versión nueva no provoca reseed. Una base
poblada sin autorización o con marca inconsistente falla cerrado. El setup
local mantiene sintético+SGA privados juntos y exige marca completa, nunca sólo
existencia de una tabla. No leer/versionar SGA ni usarlo fuera de dev local.

Los backups van por stdio a `arsdocendi-backups-<env>`; ningún bind de workspace.
Retención default 7 días positivos sólo para snapshots completos de deploys
exitosos; fallidos/incompletos requieren limpieza manual. Teardown no borra
backups y no existe reaper. Recovery directo de prod está prohibido; datos prod
sólo pueden ir a `recovery-*` autorizado en principal, no a previews públicos.

Runbooks: [migraciones/persistencia](../docs/operations/migrations-persistence.md),
[storage](../docs/operations/storage-runbook.md),
[scopes y gates](../docs/operations/github-pr-deploy.md).
Las garantías, límites y comandos de ensayo están detallados allí.

## Empaquetado de la app

El empaquetado que esta plataforma consume vive en el repo:

- `backend/Dockerfile` (+ `.dockerignore`) → imagen `arsdocendi-backend`, escucha en `8080`.
- `frontend/Dockerfile` (+ `.dockerignore` + `nginx.conf`) → imagen `arsdocendi-frontend`, sirve el SPA en `80`.
- El backend soporta el comando de migraciones one-shot que invoca `spin-up.sh`
  (`dotnet ArsDocendi.Host.dll --migrate`), estado JSON (`--estado-migraciones`)
  y preview SQL/manifiesto/tar (`--script-migraciones -`). Terminan sin listener,
  incluyen Identity/Audit y Storage antes de consumidores y rechazan historia
  incompatible. El arranque normal no migra.

Detalle del contrato app↔infra (clave de connection string `ArsDocendi`, mecanismo
`--migrate`) en [docs/architecture/data-model.md](../docs/architecture/data-model.md).
