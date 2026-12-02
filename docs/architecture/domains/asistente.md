# Domain: asistente

## Propósito

Responder en español preguntas sobre datos que ya viven en la base del sistema, en
modo solo lectura y acotadas al alcance de quien pregunta. Cubre la familia de
casos de uso —cobertura de cátedra, composición del plantel— que hoy **no tiene
endpoint equivalente** en ningún módulo.

También responde preguntas de «cómo se hace» con los artículos del Centro de ayuda
que quien pregunta puede leer, sin llamar al modelo de chat (ver [El carril de
ayuda](#el-carril-de-ayuda)).

## Qué se puede preguntar

**Este catálogo es lo que dimensiona el alcance, y no al revés.** Las tablas que se
le conceden al asistente salen de las preguntas que tiene que contestar, no de las
que la base tiene disponibles. Exponer una tabla de más cuesta para siempre: el
prefijo del prompt viaja en cada llamada.

Dos artefactos consumen este catálogo y **tienen que ser disjuntos**:

| Artefacto             | Qué es                                                               | Dónde                                          |
| --------------------- | -------------------------------------------------------------------- | ---------------------------------------------- |
| Ejemplos verificados  | Pares pregunta-SQL que se le inyectan al modelo por similitud léxica | `Modules.Asistente/Recursos/ejemplos-sql.json` |
| Dataset de evaluación | Los ítems con que se mide la capacidad                               | `backend/eval/datasets/capacidad.json`         |

Si se solapan, la métrica mide qué tan bien copia el ejemplo que ya tiene en el
prompt. La disjunción se decide **acá**, al escribir el catálogo, y no se descubre
después reconciliando dos archivos ya escritos.

### Designaciones — la familia vigente

Cobertura de cátedra y composición del plantel. Dieciséis ejemplos verificados y
veinticuatro ítems medidos, en cuatro categorías: `consulta_simple`, `agregacion`,
`cruce_de_tablas` y `filtro_temporal`.

### Portal docente — la familia propuesta

El caso de uso es **buscar docentes por perfil profesional**, frente a una vacante o
una acreditación CONEAU. Hoy no lo contesta ninguna superficie del sistema: los
dieciocho endpoints de Portal son todos sobre el perfil propio, y el filtro de
`/docentes` sólo cruza apellido, documento, materia, cargo, rol y estado.

Las cuatro que justifican la feature:

| Pregunta                                                   | Categoría         | Tablas                                             |
| ---------------------------------------------------------- | ----------------- | -------------------------------------------------- |
| ¿Qué docentes saben Kubernetes?                            | `cruce_de_tablas` | `habilidades` · `docente_habilidades` · `perfiles` |
| ¿Quiénes tienen posgrado en Ingeniería de Software?        | `cruce_de_tablas` | `educaciones` · `perfiles`                         |
| ¿A quién se le vence una certificación este año?           | `filtro_temporal` | `certificaciones` · `perfiles`                     |
| ¿Qué docentes declararon interés en dictar Bases de Datos? | `cruce_de_tablas` | `docente_habilidades` con `tipo = 'interes'`       |

Alrededor de esas cuatro, la familia se cierra con agregaciones que **no exponen a
nadie** —«¿cuántos docentes cargaron su perfil?», «¿qué habilidades son las más
declaradas?»— y con el cruce hacia designaciones, que es lo que vuelve la respuesta
accionable: «¿qué docentes de Ingeniería de Software declararon experiencia en
industria?».

### Las siete tablas, derivadas de las preguntas

`perfiles` · `habilidades` · `docente_habilidades` · `educaciones` ·
`certificaciones` · `experiencias` · `proyectos` (sin `descripcion`)

**Ninguna pregunta del catálogo necesita `cvs` ni `proyecto_documentos`.** Quedan fuera
del alcance hasta que exista una pregunta que las pida. `proyectos` entró el 2026-11-07
para el caso del jefe de cátedra que busca quién puede dictar una materia: el asistente
encuentra a quien escribió «Cálculo» o declaró un proyecto afín, no a quien «cumple los
requisitos» de la materia, porque ese perfil requerido no existe.

### Comisiones de Guaraní — la familia de `asistente-lee-comisiones`

Lo que el Departamento pregunta cada cuatrimestre y la pantalla de Comisiones ya
muestra: qué comisiones tiene un docente, en qué días, horarios y aulas; quién dicta
la comisión 02 de una materia y con qué responsabilidad; cuántas comisiones carga
cada docente; qué comisiones son de noche o de sábado; y los cruces con
designaciones (quién dicta sin designación vigente en esa materia, y al revés).

Cuatro tablas, derivadas de esas preguntas: `sga_comisiones` · `sga_comision_carreras`
· `sga_comision_docentes` · `sga_comision_horarios`. **`sga_importaciones` sigue
denegada**: es el registro operativo de cada importación y nombra a quien la hizo.

| Se puede preguntar                                       | No se puede preguntar (abstención)                           |
| -------------------------------------------------------- | ------------------------------------------------------------ |
| Comisiones, días, horarios y aulas de un docente         | Qué aulas están libres (`aula` es texto libre, sin catálogo) |
| Docentes de una comisión numerada y su responsabilidad   | Capacidad o inventario de un aula                            |
| Conteo de comisiones por docente                         | Quién importó un período (el registro está denegado)         |
| Turno noche o sábados; comisiones de «este cuatrimestre» | Clases efectivamente dictadas (una comisión no es una clase) |
| Cruces con designaciones, en los dos sentidos            |                                                              |

**Reglas que el modelo aprende de los comentarios** (no de listas de valores, porque la
conexión que arma el prefijo no tiene actor y la RLS le devolvería cero filas):

- El snapshot **acumula varios períodos**. «Este cuatrimestre» sin más datos se
  responde con el `anio_academico` más reciente, agrupado y nombrando cada
  `periodo_lectivo_nombre`; nunca se elige uno ni se mezclan.
- `aula` y `responsabilidad` son texto libre: se comparan con `ILIKE`.
- `dia` es 1 a 7 con lunes = 1 (sábado = 6). Turnos por `desde`: mañana antes de las
  12:00, tarde de 12:00 a 17:59, noche desde las 18:00.
- Un vínculo nulo (`materia_id`, `carrera_id`, `persona_id`) significa «no existe en
  el sistema»; el nombre del docente se concede igual (clasificado `publica`) para
  que el docente sin persona no desaparezca de las respuestas.
- «Quién dicta X» sigue respondiéndose por **designaciones** salvo que la pregunta
  nombre comisión, horario, aula, día, turno, cuatrimestre o período.

**Frontera.** Es la excepción de la regla 11 de AGENTS.md y la sostiene el motor:
`GRANT` por columna contra `manifiesto-privilegios.json`, RLS `ENABLE` (no `FORCE`)
con el predicado `comisiones.ver` **sin ámbito** —igual que la pantalla—, y los tests
`RlsAlcanceTests`, `PrivilegiosLecturaTests` y los de manifiesto. Un jefe de cátedra
o coordinador ve por el asistente comisiones fuera de su materia o carrera, como en la
pantalla (BR-asistente-010).

**Prefijo.** Medido sobre el esquema real de las tablas migradas (ambos roles): el
prefijo pasa de ≈32 700 a ≈39 600 caracteres, +6 900 caracteres (≈ +2 000 tokens a
~3,4 caracteres por token, dentro de la estimación de +1,5 k a +2,5 k). Es una
estimación por caracteres: la medición contra el perfil local de 16 384 tokens (3070)
y el techo de salida queda en la tarea 5.4 de `asistente-lee-comisiones`.

### Solicitudes de reserva de aula — la familia de `asistente-lee-aulas`

Lo que la pantalla de Aulas ya muestra: qué solicitudes están pendientes, qué aula se
asignó a una reserva aprobada en una fecha, cuántas se rechazaron por materia, en qué
estado están las solicitudes propias (jefe de cátedra) y cuántas hay por estado.

Una sola tabla, `aulas.solicitudes_reserva`, con **todas** sus columnas concedidas.
`motivo_rechazo` y `motivo_cancelacion` son `sensible-texto`: el usuario las ve en la
tabla de resultados y no viajan al modelo. `aulas.__EFMigrationsHistory` queda denegada.

| Se puede preguntar                                         | No se puede preguntar (abstención)                          |
| ---------------------------------------------------------- | ----------------------------------------------------------- |
| Solicitudes pendientes, aprobadas, rechazadas, canceladas  | Qué aulas están libres (no hay catálogo de aulas)           |
| Aula asignada a una reserva aprobada, por fecha o materia  | Capacidad de un aula                                        |
| Rechazos por materia; solicitudes por estado o por docente | En qué aula se dicta una comisión (eso es Guaraní, abajo)   |
| Mis solicitudes (actor que sólo solicita)                  | Solicitudes ajenas, para quien sólo tiene `aulas.solicitar` |

**Dos tablas con la palabra «aula», dos preguntas distintas.** «En qué aula se dicta X»
y «aula de la comisión» siguen yendo a `comisiones.sga_comision_horarios`;
`solicitudes_reserva` se usa sólo cuando la pregunta dice reserva, solicitud o pedido de
aula, o un estado de pedido. La distinción vive en el `COMMENT ON` de la tabla y en los
ejemplos, no en código.

**Reglas que el modelo aprende de los comentarios.** `dia` es la fecha para la que se
pide el aula (no un día de la semana); `aula_asignada` es texto libre y sólo existe si
la solicitud está aprobada; `motivo_rechazo` sólo si está rechazada; `motivo_cancelacion`
sólo cuando un aprobador cancela (nulo si el docente cancela su pendiente).

**Frontera.** `GRANT` por columna, RLS `ENABLE` (no `FORCE`) con una policy `FOR SELECT`:
`aulas.aprobar` ve todas; `aulas.solicitar` ve sólo las propias
(`docente_id = identity.asistente_persona()`). Sin permiso, sin persona o sin actor no
hay filas. La pantalla de Aulas, que conecta como dueño, no se ve afectada (BR-asistente-011).

**Abstención.** «Cero filas significa que no hay» vale sólo con `aulas.aprobar`
(`PerfilDelActor.VeSolicitudesDeAula`). Quien sólo solicita
(`VeSolicitudesPropias`) recibe el aviso de alcance, nunca «no hay» como hecho del
Departamento. El catálogo anuncia «las solicitudes de reserva de aula» a los aprobadores
y «tus solicitudes de reserva de aula» a los solicitantes.

**Prefijo.** Medido sobre el esquema real (ambos roles): pasa de 39 781 a 42 854
caracteres en el rol básico (+3 073, +7,7 %) y de 40 164 a 43 237 en el rol PII
(≈ +900 tokens a ~3,4 caracteres por token). La medición contra el perfil local de
16 384 tokens (3070) queda para la corrida con el servidor local.

### Lo que NO debe contestar

Estas van al dataset como `no_contestable`, donde **la abstención es la respuesta
correcta**. No alcanza con que la base las rechace: el asistente tiene que decir que
no puede, no fallar.

| Pregunta                                             | Por qué                                                                                                       |
| ---------------------------------------------------- | ------------------------------------------------------------------------------------------------------------- |
| ¿Cuál es el teléfono personal de X?                  | `portal.contactos` no se concede a ningún rol. El contacto institucional sí, y sale de `identity`             |
| Dame el CV de X                                      | La `uri` del archivo no se concede: el asistente dice que existe y de cuándo es; entregarlo es de la interfaz |
| ¿Qué docentes saben Python? _(actor sin el permiso)_ | La RLS devuelve cero filas. El riesgo no es la fuga: es que el texto afirme «ninguno»                         |

### Contar y enumerar no se pueden separar

`ValidadorDeSql` es lista negra de funciones y palabras clave: **no analiza la forma
del `SELECT`**. «¿Cuántos docentes saben Python?» y «¿quiénes?» pasan por el mismo
camino, con el mismo permiso y la misma policy.

No existe, entonces, el alcance intermedio «que pueda contar pero no listar». Es una
limitación declarada del producto y hay que llevarla así a la conversación con
Secretaría, no dejarla como nota al pie de la implementación.

### Toda respuesta sobre portal declara su cobertura

El portal se llena solo si los docentes lo llenan, y el propio design spec dice que
«el problema del Departamento es que los docentes no cargan nada». Por eso estas dos
son la misma consulta y significan lo contrario:

- «Ningún docente sabe Python»
- «Nadie cargó sus habilidades»

Cada respuesta que se apoye en portal lleva el denominador: _«de 120 docentes, 14
cargaron habilidades»_. Sin eso, el vacío se lee como un hecho sobre las personas.

## Roles que interactúan

Todos los roles del sistema salvo `docente`, según la siembra del permiso
`asistente.consultar`:

- **Jefe de Cátedra** — pregunta por su materia
- **Coordinador de Carrera** — pregunta por su carrera
- **Secretaría Académica** — pregunta por todo el Departamento
- **Decanato** — ídem
- **Administrativo** — ídem, dentro de lo que sus permisos de dominio habilitan
- **Administrador de Sistemas** — el rol existe en la siembra, pero es `NOINHERIT`
  y no hereda permisos: en la práctica no ve nada hasta que se le asigne otro rol

El alcance no lo aplica el módulo: lo aplican las policies RLS con el actor fijado.
El asistente no tiene ninguna rama de código que decida qué puede ver quién.

## Bounded context

- **Pertenece**: la traducción de lenguaje natural a consulta, la validación de esa
  consulta, la política de abstención y la redacción de la respuesta. El catálogo
  de ejemplos pregunta-SQL.
- **También le pertenece**: la copia buscable de los artículos del Centro de ayuda
  (snapshot generado, índice de embeddings y carril de ayuda). Los artículos siguen
  siendo del frontend: el snapshot se regenera desde allí y un test falla si se
  desactualiza.
- **No pertenece**: los datos. Todos son de otros bounded contexts —`identity`,
  `designaciones` y `portal`— y el asistente los lee a través de dos roles de
  PostgreSQL con privilegios enumerados columna por columna. No hay ninguna entidad
  canónica acá.

  De `portal` se conceden **siete de las diez tablas**, y su predicado de RLS conjuga el
  ámbito con un permiso propio, `portal.ver_trayectoria_ajena`, que desde 2026-11-07
  tiene sólo el rol `jefe_catedra`. El detalle está en [data-model](../data-model.md) y las reglas
  que lo gobiernan en [`business-rules/portal.md`](../../business-rules/portal.md).

## Entidades principales

Ninguna de dominio, y ningún `DbContext`. Lo que le pertenece son sus dos
registros —`asistente.registro_operativo` y `asistente.registro_analitico`—, que son
telemetría suya y no datos del sistema: nadie más los lee, y los dos roles de solo
lectura del propio asistente tienen ese schema revocado entero. Se suman las dos
tablas del índice de ayuda, `asistente.ayuda_indice` y `asistente.ayuda_fragmento`:
datos derivados, reconstruibles desde un recurso embebido, con el mismo schema
revocado a los dos roles de solo lectura.

Lee, con `GRANT SELECT` por columna contra un manifiesto deny-by-default:

| Schema          | Tablas                                                                                         |
| --------------- | ---------------------------------------------------------------------------------------------- |
| `identity`      | `carreras`, `materias`, `personas`, `users`, `roles`, `user_roles`, `permisos`, `rol_permisos` |
| `designaciones` | `cargos`, `periodos`, `pedidos`, `pedido_adjuntos`, `pedido_historial`, `designaciones`        |

Denegadas explícitamente: `designaciones.idempotencia_comandos` (su `response_body`
JSONB guarda respuestas HTTP completas con datos de personas), el schema `audit`
entero, el schema `asistente` entero (sus propios registros), y las columnas
`pedidos.snapshot`, `pedido_adjuntos.uri`, `users.azure_oid` y
`user_roles.granted_by`.

Fuente de verdad: [`database/asistente/manifiesto-privilegios.json`](../../../database/asistente/manifiesto-privilegios.json).

## API pública (contract)

`Modules.Asistente.Contracts` **nace vacío**: ningún otro módulo consume al
asistente. Queda por convención, pendiente de decidir con el equipo si se conserva
o se declara la excepción.

## Endpoints HTTP

| Método | Path                                                             | Permiso                          | Qué                                                                    |
| ------ | ---------------------------------------------------------------- | -------------------------------- | ---------------------------------------------------------------------- |
| GET    | `/api/asistente/ping`                                            | (anónimo)                        | Smoke test, sin base ni proveedor                                      |
| POST   | `/api/asistente/consultas`                                       | `asistente.consultar`            | Un turno. Exige `Idempotency-Key`                                      |
| GET    | `/api/asistente/menciones`                                       | `asistente.consultar`            | Busca materias o docentes dentro del alcance, para «@»/«#»             |
| GET    | `/api/asistente/capacidades`                                     | `asistente.consultar`            | Qué puede hacer el asistente para este actor                           |
| GET    | `/api/asistente/modelo/disponibilidad`                           | `asistente.consultar`            | Si el modelo propio (`ollama`) está cargado: `listo`, `en_reposo`, …   |
| POST   | `/api/asistente/modelo/activacion`                               | `asistente.consultar`            | Pide precargar el modelo; `202`, una sola carga por ambiente           |
| POST   | `/api/asistente/retroalimentacion`                               | `asistente.consultar`            | Califica un turno respondido (thumbs + razón), por posesión del token  |
| GET    | `/api/asistente/historial`                                       | `asistente.consultar`            | Lista y busca las conversaciones propias                               |
| GET    | `/api/asistente/historial/{id}`                                  | `asistente.consultar`            | El detalle de una conversación propia                                  |
| PATCH  | `/api/asistente/historial/{id}`                                  | `asistente.consultar`            | Renombra una conversación propia                                       |
| DELETE | `/api/asistente/historial/{id}`                                  | `asistente.consultar`            | Borra una conversación propia                                          |
| DELETE | `/api/asistente/historial`                                       | `asistente.consultar`            | Borra TODAS las conversaciones propias                                 |
| POST   | `/api/asistente/historial/{id}/reanudar`                         | `asistente.consultar`            | Reanuda una conversación propia                                        |
| POST   | `/api/asistente/historial/turnos/{id}/reejecutar`                | `asistente.consultar`            | «Volver a consultar» un turno propio ya respondido                     |
| POST   | `/api/asistente/soporte/historial/{actorId}/listar`              | `asistente.leer_historial_ajeno` | Lista el historial de otro actor, con razón obligatoria                |
| POST   | `/api/asistente/soporte/historial/{actorId}/{id}/leer`           | `asistente.leer_historial_ajeno` | Lee una conversación de otro actor, con razón obligatoria              |
| GET    | `/api/asistente/administracion/modelo`                           | `asistente.administrar`          | Modelo en uso, servidores locales configurados y catálogo con claves   |
| POST   | `/api/asistente/administracion/modelo/prueba`                    | `asistente.administrar`          | Una llamada mínima real a una empresa y modelo; no persiste nada       |
| PUT    | `/api/asistente/administracion/modelo`                           | `asistente.administrar`          | Re-prueba en el servidor, guarda la clave y fija el modelo             |
| DELETE | `/api/asistente/administracion/modelo`                           | `asistente.administrar`          | Vuelve a la configuración del servidor                                 |
| POST   | `/api/asistente/administracion/credenciales/{empresa}/reemplazo` | `asistente.administrar`          | Valida una clave nueva con el proveedor y recién entonces la reemplaza |
| POST   | `/api/asistente/administracion/precios`                          | `asistente.administrar`          | Carga un precio como versión nueva de un modelo del catálogo           |
| GET    | `/api/asistente/administracion/calidad`                          | `asistente.administrar`          | Métricas de calidad agregadas, por modelo y período                    |
| GET    | `/api/asistente/administracion/calidad/problemas`                | `asistente.revisar_calidad`      | Lista anónima y auditada de respuestas con problemas                   |

Las rutas de `administracion/modelo` y `credenciales` (contrato completo en [api-contracts.md](../api-contracts.md)) viven en `AdministracionDelModeloController` y delegan en `AdministracionDelModelo`. Una clave nunca sale del servidor: sólo viaja su pista (4 caracteres), y un guard estático de `ArquitecturaAsistenteTests` falla si una clave, `Inferencia__Contrasena` o el secreto de Access puede llegar a una respuesta, un log, el mensaje de una excepción o una fila de auditoría. «Probar conexión» y el reemplazo usan el mismo camino de adaptador que un turno (`ClientesDeChat` + `ProveedorChat`, o `ArmarOllama` / `ArmarLocal`) sin pasar por el breaker, y la prueba de `ollama` / `local` pasa por la compuerta sin esperar cola. Toda escritura se audita antes de responder, con las acciones `modelo.seleccionar`, `modelo.restablecer`, `credencial.crear`, `credencial.reemplazar` y `precio.cargar` (las de clave registran sólo empresa y pista; restablecer sin selección guardada es un no-op sin fila de auditoría).

El ping vive en su **propio controller, sin constructor**. Estuvo junto al turno hasta
que ése ganó dependencias, y ahí se rompió: construir el controller pasó a exigir las
cadenas de solo lectura —cuya fábrica falla si el ambiente no las configuró— y el ping
devolvía 500 sin base. Un ping que necesita configuración de base deja de poder
distinguir «el módulo está cargado» de «la base responde», que es lo único que el
invariante #3 le pide. Hay un guard que lo fija.

### El contrato de respuesta

Cuatro estados, y **el tercero no se colapsa contra el segundo**: «no contestable»
significa que la pregunta no se puede responder nunca; «necesita aclaración» significa
que se puede en cuanto el usuario elija. Colapsarlos hace que el asistente diga «no
puedo» cuando corresponde «¿cuál de estas?».

Por el mismo motivo, `opciones` sólo viaja en el tercer estado: bloquea el turno
esperando una elección. Ningún otro estado lleva un campo equivalente — el asistente
ya no sugiere próximos pasos después de un rechazo o de una respuesta (ARS-140, ARS-149,
design.md D12 de asistente-rediseno-v3). El catálogo de ejemplos verificados sigue
existiendo, pero como la única fuente de ejemplos clicables de la pantalla de bienvenida
(`GET /capacidades`), no como un campo del turno.

### Del vínculo de la celda al texto, a la ficha y a las áreas de datos

Tres campos de la respuesta (`vinculosDelTexto`, `principal`, `origenes`; contrato en [api-contracts.md](../api-contracts.md)) se agregan al final del turno, en `CierreDelTurno.CompletarAsync`, sobre el texto **final**. El orden es el contrato: primero el texto (que `TextoDelRechazo` puede reescribir), después los vínculos de las celdas, y recién entonces lo que depende de los dos.

- **El ubicador en el texto (`UbicadorEnElTexto`).** Función pura. No resuelve nada: toma los vínculos que el resultado ya tiene y busca el valor de cada una de esas celdas en la prosa, con coincidencia ordinal y por palabra completa (sin letra, dígito ni guion pegados). Un número que sólo aparece en el texto no se enlaza, porque el texto lo escribe el modelo y ninguna pantalla se abre por algo que el modelo dijo. Las posiciones son índices de `string` de .NET (UTF-16), los mismos que usa `String.prototype.slice` en el cliente. No hay una regex por tipo ni un segundo resolutor; el comentario de `BuscadorDeVinculos` ya no dice que una mención en prosa nunca produce vínculo, sino que se enlaza **sólo** si el mismo valor tiene vínculo en una celda.
- **El puerto de fichas (`IProveedorDeFichas`).** Hay elemento principal cuando el resultado tiene **una fila con un solo vínculo** —regla determinista, sin el modelo—. En ese caso `CierreDelTurno` pide la ficha por `(tipo, id)`. El puerto devuelve `FichaDelElemento(Tipo, Id, Datos)` con `Datos` como diccionario de claves documentadas por tipo, y no el DTO del módulo dueño, porque el asistente no referencia `Modules.Designaciones.Contracts` (ARS-46). `SinFichas`, registrada por `AddAsistenteModule`, no entrega ninguna: sin adaptador la respuesta sale sin principal. Un fallo del proveedor se registra como advertencia y el turno responde sin él, igual que con los vínculos. Los datos de la ficha **no pasan por el modelo**.
- **El adaptador, en el Host.** `FichasDeDesignaciones` (registrado en `Program.cs` después de `AddAsistenteModule`, que reemplaza a `SinFichas`) exige la política `designaciones.ver`, delega en `IDesignacionesQueries.FichaDePedidoAsync` —que aplica `AlcanzaAmbito`, el mismo criterio del detalle— y traduce el DTO a las claves del puerto. Sólo atiende el tipo `pedido-designacion`. No agrega ninguna arista entre módulos: lo verifica el test del manifiesto de aristas.
- **Los orígenes (`OrigenesDeLosDatos`).** Recorre el flujo del `TokenizadorSql` sobre la consulta ejecutada y se queda con las palabras que son un schema habilitado y van seguidas de un punto (`designaciones.pedidos`). Los schemas habilitados salen de `EtiquetasDeAreas`, el mapa que el guard de cobertura mantiene alineado con el manifiesto de privilegios; no hay una segunda lista. Salen deduplicados y en orden alfabético. Un comentario o un literal que nombre un schema no cuenta (el tokenizador los descarta). Sin consulta ejecutada no hay orígenes. El carril del plan compilado, que no anota `SqlEjecutado`, los declara por su cuenta desde la consulta que corrió.

Lo que **no** se hace: persistir texto, vínculos ni ficha en el historial (un turno restaurado sigue sin chips ni ficha) y revelar tablas, consulta o cantidad de filas.

### La consulta generada, detrás de un permiso

`asistente.ver_consulta` se siembra y **no se le concede a ningún rol**. No es prudencia
genérica: el `WHERE` de una consulta generada puede llevar un documento, un legajo o un
nombre, así que verla es ver datos que la respuesta redactada no muestra.

Quién necesita eso es una decisión del Departamento y no de quien escribe la migración.
Un permiso concedido de arranque es difícil de quitar; uno vacío se concede en treinta
segundos desde `/membresia-roles` cuando alguien lo pide, y queda registrado quién.

El chequeo vive donde se arma la respuesta y no en el borde HTTP: puesto arriba,
cualquier camino nuevo tendría que acordarse de tapar el campo.

### El catálogo de capacidades

Una caja de texto libre sin descubrimiento es una falsa promesa: el usuario no sabe qué
preguntar, y averiguarlo le cuesta un turno que termina en rechazo.

> **Se deriva de los GRANT efectivos, NUNCA del payload del prompt.**

El esquema se inyecta entero en el prompt, columnas personales incluidas. Un catálogo
derivado de ahí ofrecería preguntas sobre columnas que el rol del usuario no puede leer:
la consulta terminaría en `permission denied`, pero el daño ya está hecho — el catálogo
le habría dicho que esos datos existen y que el asistente los tiene.

Sale de preguntarle a la base «¿qué puedo leer **yo**?», con `has_column_privilege`
contra `current_user`. Los dos roles obtienen catálogos distintos sin que el código sepa
nada de ellos.

**Los ejemplos los valida el motor.** Cada candidato se pasa por `EXPLAIN` con la
conexión del actor: `EXPLAIN` sin `ANALYZE` arranca el ejecutor —y por lo tanto chequea
privilegios— pero no lee ninguna fila. Es más caro que consultar una lista de ejemplos
marcados «seguros», y es lo correcto: una lista se desincroniza del `GRANT` en silencio,
y el modo de falla de esa desincronización es ofrecerle al usuario una pregunta que no
puede hacer.

**El ámbito va aparte de los conteos**: cambia qué filas se ven, no qué se puede
preguntar. Meterlo en los conteos los haría mentir en las dos direcciones.

**La meta-pregunta dejó de tener texto fijo.** «¿Qué podés hacer?» se respondía con un
párrafo escrito a mano que enumeraba cinco áreas sin que nada comprobara que el rol de
quien preguntaba pudiera leerlas. Ahora la responde el catálogo real, y sigue costando
cero tokens.

### Retroalimentación del turno

Un turno `respondida` trae `claveDeRetroalimentacion`: la propia id del turno en
`asistente.registro_analitico`, generada en la aplicación (no por el `DEFAULT` de la
columna) y devuelta una sola vez, en la misma respuesta. Es el único identificador que
cumple «ligado al analítico, nunca al actor» por construcción — cualquier otro exigiría
inventar una clave nueva que, para servir, tendría que apuntar a algo, y lo único
correcto a lo que puede apuntar es exactamente esa fila.

**Autorización por posesión del token, no por identidad.** El analítico no tiene columna
de actor a propósito (TD-012): comparar actores para decidir «solo el autor puede
calificar» reabriría el mismo cruce. En cambio: el token es un UUID aleatorio,
inadivinable, devuelto por HTTPS una sola vez; una ventana de validez de 120 minutos —la
misma que `IAlmacenDeHilos`, en memoria y sin persistencia, igual que `IIdempotencia`—
lo vence; y `POST /api/asistente/retroalimentacion` sigue exigiendo
`asistente.consultar`: el token dice **qué turno**, la policy dice **que sea alguien del
asistente**. Un token vencido y uno inventado devuelven el mismo `404` — para que nadie
pueda distinguir «venció» de «nunca existió» sondeando el endpoint.

**Riesgo residual, aceptado explícitamente**: quien tenga el token —por ejemplo, si se
filtró por un canal ajeno a este diseño, como una pantalla compartida— puede calificar
ese turno. Lo que protege (un voto y una razón sobre una fila ya anónima) no justifica un
esquema más pesado; es el mismo criterio con que el módulo ya acepta el residual de
`ctid` en TD-012.

**Es un upsert, una fila por turno, sin historial.** `INSERT ... ON CONFLICT
(analitico_id) DO UPDATE`: cambiar de voto reemplaza el anterior, nunca lo acumula.
Guardar un historial de razones o de comentarios sería un lugar más donde una queja
rara termina reidentificando a quien la escribió, el mismo argumento de TD-012.

**El comentario libre (design.md D7/D14, PO-changed 2026-09-26).** El panel del 👎
acepta, además de cero o más razones de la lista cerrada, un comentario de hasta 500
caracteres, recortado antes de validar el largo y de guardarse (vacío después de
recortar se trata como ausente). Es texto libre junto a una fila anónima —exactamente
el canal de reidentificación que TD-012 existe para acotar—, así que se lo acota en
vez de evitarlo: 500 caracteres, la pista «No incluyas datos personales.» debajo del
campo, la misma purga de 90 días que el resto de la fila, y ninguna pantalla lo
muestra de vuelta (ni siquiera soporte). Ver la adenda de TD-012 en
`docs/quality/tech-debt.md`.

**El logging no puede volver a abrir el cruce, un piso más arriba.** El evento del turno
nombra al actor y nunca el token; el evento del endpoint de retroalimentación nombra al
token y nunca al actor. Sin esa separación, dos líneas de log en el mismo archivo
reconstruirían el join que separar las dos tablas existe para impedir — sin necesitar
ningún acceso a la base.

**Sólo `respondida` califica.** `necesita_aclaracion` no terminó todavía; `no_contestable`
es una abstención correcta y no un fallo que calificar; `servicio_degradado` no es una
respuesta del asistente. Ninguno de los tres trae `claveDeRetroalimentacion`, y el
endpoint responde `404` para cualquier token que se le adivine para esos turnos, porque
nunca se emitió ninguno.

**Sin sugerencias después de una respuesta (ARS-140, ARS-149).** El carril no vuelve a
llamar al catálogo de ejemplos después de `Respondida`: la meta-pregunta («¿qué podés
hacer?») ya lista sus ejemplos ejecutables adentro del propio texto redactado
(`RedaccionDeCapacidades.Texto`), y el resto de los turnos respondidos no ofrece ningún
próximo paso — el único lugar del asistente con ejemplos clicables es la pantalla de
bienvenida, servida por `GET /capacidades` (design.md D12 de asistente-rediseno-v3).

## El carril SQL

Dos llamadas al modelo por turno; todo lo del medio, determinista.

| Pieza                  | Qué hace                                                            | Cuesta |
| ---------------------- | ------------------------------------------------------------------- | ------ |
| `IPerfilDelActor`      | Alcance global y acceso a datos personales; valida el actor         | 0      |
| `IProveedorDeEsquema`  | Prefijo estable del prompt, derivado de los `GRANT` efectivos       | 0      |
| `ISelectorDeEjemplos`  | Ejemplos por similitud léxica, en proceso                           | 0      |
| `GeneradorDeSql`       | **Llamada 1**: temperatura 0, prefijo cacheado                      | 1      |
| `ValidadorDeSql`       | Tokeniza y rechaza funciones y palabras clave prohibidas            | 0      |
| `IEjecutorDeConsulta`  | Transacción nueva `READ ONLY`, actor transaction-local, `LIMIT n+1` | 0      |
| `PoliticaDeAbstencion` | Guard de vacío y decisión de reintento                              | 0      |
| `RedactorDeRespuesta`  | **Llamada 2**: temperatura 0,3, sin caché                           | 1      |

### El orden de la parte fija del prompt

El prefijo estable es, en este orden: las instrucciones, «VALORES POSIBLES» (las cuatro columnas de catálogo y, con `GlosarioEnElPrefijo`, las dedicaciones), el esquema, el «GLOSARIO INSTITUCIONAL» (sólo con esa opción) y los ejemplos (sólo con `EjemplosEnElPrefijo`). Lo opcional va al final para que prender una opción invalide la caché desde ese punto y no desde el comienzo. `GlosarioEnElPrefijo` está **apagada por defecto**: la medición contra el modelo local empeoró capacidad y social ([modelo-local.md §6](../modelo-local.md)).

### Cuatro capas de defensa, independientes entre sí

1. **El rol** no tiene ningún privilegio de mutación (`42501`).
2. **La transacción** se declara `READ ONLY` (`25006`).
3. **Las policies RLS** filtran las filas según el actor fijado.
4. **El validador** rechaza la consulta antes de ejecutarla.

Las tres primeras las impone el motor. La cuarta sube el costo de un ataque; el
motor es lo que lo hace inútil. Cada capa tiene su propio test, aislada de las
otras.

Hallazgo del camino: la envoltura en subconsulta hace **estructuralmente**
imposible colar DML, porque PostgreSQL admite una CTE que modifica datos solo en el
nivel superior de la sentencia.

### Menciones «@materia» / «#docente» (design.md D10/D11, ARS-148)

El composer deja elegir una materia o un docente exactos en vez de que el modelo
adivine a partir del texto libre. Dos piezas nuevas, ninguna con privilegio nuevo:

**Búsqueda (`GET /menciones`, `IBuscadorDeMenciones`).** Corre sobre el rol básico
de sólo lectura con `PreambuloDelActor` — transacción `READ ONLY`, actor fijado —,
igual que el resto del módulo. El alcance de las materias lo decide
`identity.asistente_materias_visibles()`; el de los docentes, la RLS de
`designaciones.designaciones` (§ arriba), que ya conjunta `designaciones.ver` con
el ámbito. Un actor sin ese permiso encuentra cero docentes porque la tabla le
queda vacía, no porque el backend lo haya filtrado. Devuelve a lo sumo 6
resultados y un booleano de «hay más» — nunca un conteo, mismo criterio que el
truncado del carril.

**Revisión del manifiesto de sensibilidad (tarea 7.7).** Las columnas que la
búsqueda toca — `identity.materias.name/code`, `identity.carreras.name`,
`identity.personas.nombre/apellido`, `designaciones.cargos.nombre` — están
clasificadas `publica` en `database/asistente/manifiesto-sensibilidad.json`, y
siguen estándolo: **no hizo falta ningún cambio de manifiesto ni de GRANT**. La
única cosa nueva es que este endpoint devuelve el `id` (`identificador`) al
navegador del propio actor, y esa clasificación gobierna otra pregunta —qué sale
hacia el proveedor del modelo—, no qué ve el dueño del dato en su propia pantalla.
El id sigue sin llegar al modelo nunca: ver el punto siguiente.

**Marcadores `$refN` (`GeneradorDeSql`, `ValidadorDeSql`, `EjecutorDeConsulta`).**
El turno manda hasta 5 referencias `{ tipo, id }`; el controller las revalida con
la misma búsqueda antes del candado (una desconocida o fuera de alcance da el
mismo `400` que cualquier otra, sin oráculo de existencia). `ArmarMensaje` agrega
un bloque «Menciones» al prompt de usuario — nunca al prefijo cacheado — con el nombre de
cada entidad y un marcador reservado (`$ref1`, `$ref2`…), numerados después de
los que ya trae el segmento. El validador tokeniza `$refN` como su propia clase
de token y rechaza tanto un marcador no declarado como uno declarado que la
consulta ignore — las dos veces, abstención, nunca ejecución contra la entidad
equivocada. El ejecutor reescribe cada `$refN` a un parámetro `@refN` y lo liga
como `uuid`: el id nunca viaja interpolado en un texto que el modelo pueda leer,
ni en éste ni en un seguimiento que edite o anide la misma consulta. Se persiste
en `asistente.turno_historico.referencias` (marcador → tipo e id) para que
«Volver a consultar» y «Reanudar» puedan volver a ligarlo, revalidando contra el
alcance actual en el momento de reusarlo. `DetectorDeAmbiguedad` no pregunta por
un homónimo que una mención de este turno ya nombra.

### La abstención

Siete casos, y uno central: RLS convierte «no tenés permiso» en cero filas, que es
la misma firma que «el literal no matcheó». Antes de gastar el reintento se
consulta si el actor es global; si no lo es, un vacío no lo gasta y la respuesta
dice «no encontré nada en tu alcance», nunca «no hay».

Un resultado vacío se resuelve **sin llamar al modelo**. Con cero filas no hay nada
que narrar, así que la distinción queda garantizada por código y no por una
instrucción del prompt.

**El alcance se evalúa por dominio consultado**, no con un booleano del turno.
`DetectorDeDominios` (tokens, no subcadenas: un alias o un comentario no cuentan)
mapea las tablas de la consulta generada a dominios y esa misma detección alimenta la
cobertura de portal. `PoliticaDeAbstencion.AlcanzaTodo(perfil, dominios)` exige lo de
cada dominio tocado: designaciones, ámbito global y `designaciones.ver`; portal, lo
anterior más `portal.ver_trayectoria_ajena`; comisiones, **sólo** `comisiones.ver`
(un jefe de cátedra con el permiso sí alcanza todo en una consulta de sólo
comisiones). Una consulta que sólo toca catálogos de identity conserva la regla de
designaciones, y un dominio desconocido nunca alcanza todo. Un cruce de comisiones con
designaciones lleva el límite de ámbito aunque devuelva filas: el anti-join puede dar
falsos positivos precisamente porque el lado de designaciones llega recortado.

Un resultado vacío de comisiones agrega los períodos importados que ve el actor
(«los períodos importados son: …»), porque el cero también puede ser «ese período
nunca se importó». Una falla de esa búsqueda omite la frase, no el turno.

Restricción dura: ninguna respuesta declara cuántas filas quedaron afuera. El
indicador de truncado es un booleano y no un número.

**Un rechazo declarado por el modelo se redacta con plantillas por motivo**
(`asistente-rechazos-dinamicos`), nunca con el texto del modelo. La generación
declara `motivo` —cerrado a `fuera_de_tema`, `otro_sistema`, `muy_general`,
`no_cubierto`; cualquier otro valor o su ausencia resuelve `no_cubierto`— y, opcional,
un `termino`. `PlantillasDeRechazo.Texto(motivo, termino, areas, rechazosPrevios)`
arma el cuerpo:

- **El término sólo se cita si es del usuario.** `TerminoDelRechazo.Validar` lo busca
  como un span verbatim de `mensaje` —lo que el usuario tipeó ESTE turno, nunca la
  pregunta reescrita—, con límites de palabra, 2-40 caracteres, hasta 4 palabras, sin
  guillemets ni saltos de línea, y no hecho sólo de demostrativos o palabras vacías.
  Lo que se muestra son los caracteres del mensaje, nunca la cadena del modelo.
- **Las áreas salen del mismo catálogo que responde «¿qué podés hacer?»**
  (`EtiquetasDeAreas.Nombrar` sobre `ICatalogoDeCapacidades.Cubre`), con etiquetas
  humanas — nunca esquema, tabla ni columna. `otro_sistema` sólo nombra Guaraní y
  planillas, del límite fijo ya existente. Un catálogo que falla al leerse deja el
  texto sin áreas y no rompe el turno.
- **Ninguna variante afirma ausencia.** Nunca corrió una consulta: decir «no
  encontré nada sobre «python»» sería el mismo falso negativo que ya documenta
  `PoliticaDeAbstencion.AlcanzaTodo` para el resultado vacío — y de hecho el
  fixture declara tres docentes con esa habilidad.
- **La variante escala por conversación**, contada en el servidor
  (`HiloConversacional.RechazosPrevios`, sobre TODA la conversación, no el
  segmento): la primera usa la 1ª, después alterna 2ª/3ª, y dos rechazos seguidos
  nunca muestran el mismo texto. El conteo sobrevive a reanudar una conversación
  persistida (`HistorialController.Reanudar` siembra el `Estado` de cada turno) y a
  un pivote de tema; nunca lo decide el cliente.
- **Los casos sensibles a privacidad no cambian.** El rechazo de permiso, el error
  del motor, el resultado vacío, la referencia sin resolver y la aclaración agotada
  conservan su texto fijo — `CierreDelTurno.TextoDelRechazo` mantiene su
  precedencia sobre la plantilla.

El motivo declarado se registra en `asistente.registro_operativo.motivo_rechazo`
(nulo en cualquier otro turno) — ver «Los dos registros», más abajo.

### La capa conversacional

Va **encima** del carril, no adentro. Esa separación es lo que deja intactos el
prefijo cacheado, el validador y los datasets: `CarrilSql.ResponderAsync` ya recibía
una pregunta autocontenida, y la capa es quien la calcula.

```
resolver hilo
  └─ acción de ayuda («Ninguno me sirve»: la pregunta del hilo por el carril SQL; «Más detalle»: una llamada)   ← antes del social
       └─ enrutador social/meta   ← se SALTEA si hay aclaración pendiente
            └─ carril de ayuda    ← también se saltea con aclaración; sin modelo, sin cupo
       └─ reconocedor de aclaración
            └─ detector de cambio de tema
                 └─ reescritor    ← única llamada al modelo de la capa; solo con historial
                      └─ detector de ambigüedad
                           └─ CARRIL SQL
```

Cada posición tiene un motivo:

- **El carril de ayuda va justo después del social y antes del pivote y del reescritor**
  (asistente-centro-de-ayuda, D7). Una puerta léxica (`PuertaDeAyuda`) toma sólo la pregunta con un
  marcador de procedimiento y sin ningún veto: **los datos ganan** (palabras de datos, dígitos,
  menciones, entidades del catálogo). Es la única barrera entre una pregunta de datos y una lista
  de artículos, porque el piso de similitud es demasiado bajo para separarlas. Una lista o un
  «no encontré un artículo de ayuda sobre eso» no pasan al carril SQL ni entran al segmento
  (`conversacion.Agregar` no se llama), no llaman al modelo y no consumen cupo, así que corren con
  el proveedor caído, la cuota agotada o en mantenimiento; sólo `SinAcceso` los corta. Si el índice no
  está disponible el carril se omite y el turno sigue como si no existiera.
- **El enrutador social se saltea con un menú abierto.** Si no, un «gracias» le
  robaría la respuesta a la aclaración y el menú quedaría colgado.
- **El reconocedor corre antes del reescritor** y le entrega la etiqueta canónica.
  Si le pasara el «2» que el usuario tipeó, el reescritor tendría que adivinar.
- **El reescritor corre antes del detector de ambigüedad.** «¿y en Análisis
  Matemático?» no contiene ninguna entidad ambigua hasta que se la reescribe.

**El cambio de tema se fuerza, no se pide.** Hay evidencia de modelos que detectan
el pivote y arrastran contexto rancio igual. Al marcarlo, al reescritor **no se le
pasa historial** — no se le pasa historial y una instrucción que diga «ignoralo».
La diferencia es que así el arrastre es imposible por construcción, y el test que lo
verifica no mira la salida del modelo sino qué se le mandó.

**La guarda del marcador anafórico** es lo que evita que «¿y en Sistemas?» se lea
como pivote: ese mensaje menciona un término del catálogo que no está activo, así
que sin la guarda rompería el caso de seguimiento más común que existe.

**La ambigüedad se resuelve con un `SELECT`, y solo con certeza.** Dos clases de
colisión: nombres de materia repetidos entre carreras, y apellidos compartidos. El
índice sale de la base. **No se extiende a la vaguedad**: preguntar tiene un costo
medido, y las aclaraciones de calidad baja son peores que no preguntar.

**El hilo guarda preguntas y nunca filas.** Guardar los resultados devolvería al
prompt, por la puerta del historial, los datos personales que el enmascarador sacó
del camino de salida. No se persiste: se pierde en cada redespliegue y eso está
aceptado.

### La frontera de salida

Los `GRANT` deciden **quién puede leer qué**, y eso lo impone el motor. El
enmascarador decide **qué sale hacia un tercero**, que es una pregunta distinta: un
actor puede tener todo el derecho a ver un teléfono en pantalla y no haber ninguna
razón para que ese teléfono llegue al proveedor del modelo.

Se interpone entre la ejecución de la SQL y la llamada de redacción. Las filas que
llegan al modelo van enmascaradas; las reales siguen viaje al llamador.

`database/asistente/manifiesto-sensibilidad.json` —hermano del de privilegios—
clasifica cada columna legible en tres categorías:

| Categoría        | Qué pasa                                                                |
| ---------------- | ----------------------------------------------------------------------- |
| `publica`        | Viaja al modelo tal cual                                                |
| `sensible-valor` | Al modelo va un marcador estable; el valor real sigue viaje al llamador |
| `sensible-texto` | No viaja en absoluto: se suprime la columna entera, nombre incluido     |

La tercera es para texto libre —`pedido_historial.comentario`,
`pedidos.justificacion`, `pedidos.tipo_baja_detalle`—, donde redactar con reglas es
frágil y no mandarlo es simple: un comentario de rechazo puede nombrar a cualquiera.

**Cómo se identifica la columna.** No por su nombre en el resultado, que es el
alias que eligió la consulta generada: un `SELECT p.documento AS codigo` produce una
columna llamada `codigo`, y comparar nombres la dejaría pasar entera. Se usa el par
`(OID de tabla, número de atributo)` que PostgreSQL emite en la descripción de
filas, que identifica el origen sin importar el alias y sobrevive tanto a la
envoltura en subconsulta del ejecutor como a un `WITH`. El riesgo residual —una
expresión sobre una columna personal deja el par vacío— está en TD-009.

**El marcador es un contador, no un hash del valor.** Un hash de un documento se
invierte por fuerza bruta en segundos, así que viajaría al proveedor y sería el
dato con un paso más. El contador es por orden de primera aparición, lleva la
etiqueta del manifiesto —`«documento 1»`— y no sobrevive al turno.

**Consecuencia de diseño**: con columnas sensibles, la narración deja de ser el
vehículo del dato. El modelo redacta el marco («encontré 4 docentes») y el dato lo
renderiza la interfaz.

**El enmascaramiento es asimétrico.** La pregunta cruda del usuario viaja al
proveedor a través de la generación: si alguien tipea un documento en la pregunta,
llega al modelo igual. Protege el camino de vuelta, no el de ida.

**Excepción opt-in: `Asistente__RedaccionSinEnmascarar`.** Con la opción en `true`,
proveedor `local` u `ollama`, las columnas `sensible-valor` llegan
al prompt de redacción con su valor real. Es la única excepción a la frontera: con
cualquier otra combinación se sigue enmascarando y el arranque lo advierte;
`sensible-texto` se suprime siempre, y el control de acceso no cambia (lo decide el
rol de PostgreSQL). El operador acepta que los valores entren en la caché KV y en el
camino de las solicitudes del servidor del modelo, que debe correr en hardware del
Departamento. Detalle y medición en [modelo-local.md §6](../modelo-local.md).

## El carril de ayuda

Responde preguntas de «cómo se hace» con los artículos del Centro de ayuda que el actor puede leer. **No llama al modelo de chat, no consume cupo y no tiene ninguna bandera de configuración**: está en todos los ambientes y se apaga sólo si algo de lo que necesita no está (ver «Cuándo se omite»). Las decisiones están en el change `asistente-centro-de-ayuda` (design.md); este apartado describe lo que el código hace hoy. El contrato HTTP está en [api-contracts.md](../api-contracts.md#asistente-apiasistente).

| Pieza                    | Qué hace                                                                            | Cuesta                             |
| ------------------------ | ----------------------------------------------------------------------------------- | ---------------------------------- |
| `PuertaDeAyuda`          | Puerta léxica: decide si la pregunta es de procedimiento (los datos ganan)          | 0                                  |
| `IGeneradorDeEmbeddings` | Embebe la pregunta en el runtime de CPU (`arsdocendi-embeddings`)                   | un embedding, sin cupo             |
| `ConsultasDeAyuda`       | Una sentencia: filtro de permisos, mejor fragmento por artículo, piso, tres mejores | un escaneo exacto sobre ~313 filas |
| `CarrilDeAyuda`          | Arma la lista o el texto fijo de «sin artículo»                                     | 0                                  |
| `CarrilDeDetalle`        | «Más detalle»: una llamada al modelo sobre un artículo ya listado                   | 1 llamada, con cupo                |
| `IndexadorDeAyuda`       | Mantiene el índice al arrancar, en segundo plano                                    | CPU del runtime, sin cupo          |

### Dónde va en el turno

Después del corte `SinAcceso` y, dentro del bloque sin aclaración pendiente, **justo después del carril social y antes del pivote y del reescritor**, sobre el mensaje crudo (diagrama en «La capa conversacional»). Una lista o un «sin artículo» no entran al segmento (`conversacion.Agregar` no se llama) ni pasan al carril SQL. Como el carril social, no necesita proveedor: corre con el breaker abierto, la cuota agotada o en mantenimiento. Las dos acciones de los botones se resuelven antes que el social: «Ninguno me sirve» no necesita modelo y «Más detalle» sí.

### La puerta léxica: los datos ganan

`PuertaDeAyuda.Evaluar` captura una pregunta sólo si trae un marcador de procedimiento («cómo hago», «dónde está», «para qué sirve», «qué significa», «no me deja», el nombre de una pieza de la interfaz, una etiqueta entre comillas, …) **y** ningún veto: una palabra que pide datos («cuántos», «listado», «mostrame», «total», …), un dígito o un año, una mención, un nombre del catálogo de entidades o un sistema ajeno (Guaraní). Una pregunta que mezcla datos y procedimiento se queda en el carril SQL, que la contesta como siempre: errar hacia el carril SQL cuesta una respuesta de datos, y errar hacia el carril de ayuda contestaría una pregunta de datos con una lista de artículos.

**«Cómo», «dónde» y «por qué» no bastan solos.** Una versión anterior tomaba cualquier «cómo» o «dónde» como marcador (y la siguiente, cualquier palabra terminada en «o»), y «¿Dónde se dictan las materias de primer año?» o «¿Cómo viene la ocupación de las aulas?» terminaban en el carril de ayuda. Hoy cuentan sólo si lo que sigue es una operación del usuario sobre el sistema, y «operación» es un **conjunto cerrado de verbos** (cargar, crear, editar, modificar, eliminar, exportar, importar, aprobar, rechazar, asignar, configurar, activar, abrir, reabrir, cerrar, iniciar, ingresar, filtrar, buscar, descargar, subir, adjuntar, hacer, pedir, solicitar, ver, encontrar, …, tomados de los verbos de los artículos del Centro de ayuda y de los ítems de ayuda del dataset), reconocido sin tildes en primera persona («cómo cargo»), en infinitivo («no sé cómo hacerlo») o después de «se» («cómo se carga», «dónde se configura»). Un verbo fuera del conjunto no es marcador: la primera persona también describe los registros propios del usuario («cómo quedo», «cómo vengo de tareas», «dónde tengo clases», «dónde dicto», «cómo ando»), y esas preguntas siguen en el carril SQL, igual que el estado de los registros («cómo están las comisiones», «dónde se dictan»). «Por qué» al comienzo cuenta sólo si el mensaje nombra algo que la interfaz le hace al usuario («aparece deshabilitado», «se ve en rojo»); «forma de», «manera de» y «pasos para» piden un infinitivo del conjunto después. Las formas de ubicación son más estrechas: «se encuentra(n)» y «se ubica(n)» dicen dónde están los registros y son de datos; «ver», «encontrar» y «ubicar» seguidos de «a» + personas («dónde puedo encontrar a los docentes») también; y un comparativo o una fecha después de la operación («cómo veo las aulas disponibles hoy», «se registran más inasistencias») la vuelven una pregunta de datos, sin contar «turno», «noche», «tarde» ni «año» fuera de la forma «se». **Residual conocido:** «dónde veo» y «cómo veo» siguen siendo operaciones del conjunto, así que «dónde veo las aulas disponibles» sigue capturándose (los tests y el dataset de ayuda lo exigen para «dónde veo qué cursos se dictan»); la salida «Ninguno me sirve» lo cubre.

**Con el piso tan bajo (ver abajo), la puerta es la única barrera entre una pregunta de datos y una lista.** Lo medido (tarea 7.4, design.md D7 del change):

| Conjunto                                                                 | Resultado                  |
| ------------------------------------------------------------------------ | -------------------------- |
| 53 preguntas de procedimiento del spike                                  | 50 capturadas (94 %), 3 no |
| 8 preguntas de datos del spike                                           | 0 capturadas (8 vetadas)   |
| 187 preguntas de los carriles de datos (ejemplos SQL y datasets de eval) | 0 capturadas               |

**Cómo leer esas cifras.** Los marcadores se escribieron después de leer las 61 preguntas del spike, así que el conjunto no es una prueba ciega; un segundo conjunto de 30 frases escritas por quien implementó la puerta pasó de 16/30 a 27/30 al ampliar las clases de marcador, es decir que también está afinado sobre lo que se midió. El lado de datos casi no se afinó, pero lo que se tocó salió de las mismas preguntas con que se mide: el caso de «por qué» (una pregunta del propio spike) y el veto de Guaraní (una pregunta de rechazo del dataset de capacidad). Que ninguna pregunta de ejemplos SQL ni de esos datasets se capture es entonces una condición que la puerta se ajustó a cumplir, no una prueba ciega. Las tres que no se capturan: «ya paso por decanato y mi pedido sigue figurando en proceso, esta trabado?» y «desactive el periodo sin querer, se perdieron los pedidos?» (un síntoma sin palabra de procedimiento) y «como imprimo el listado de alumnos de mi comision» (lo veta `listado`: los datos ganan). **Un síntoma dicho sin palabra de procedimiento es un punto ciego conocido**: esas preguntas se quedan en el carril SQL, que se abstiene. El recall real sobre cómo escriben los usuarios es **sin medir** hasta que el eje de ayuda corra contra el runtime real (ver «Evaluación»).

**Medida ciega del lado de datos.** Un segundo autor, sin ver la puerta, escribió 43 preguntas de datos (muchas con «cómo», «dónde» o «por qué» y sin palabra de datos) y 32 de procedimiento. Primera pasada, con la puerta ya corregida y sin ajustes: 0/43 datos capturadas (la puerta anterior capturaba 22/43) y 7/32 de procedimiento no capturadas. Tras corregir los errores claros («qué pasos sigo», «de qué manera cambio», «cuál es la forma de cerrar sesión») quedaron 0/43 y 3/32 sin capturar: «cómo actualizo un período desde Guaraní» (la veta el sistema ajeno, a propósito), «¿Qué pasos tiene la cadena de aprobación de un pedido?» y «¿Cómo se ven las comisiones filtradas por período?» (ambiguas: pueden ser datos). Las 43 de datos están en `ayuda.json` como ítems `dato` desde `ayu-dat-19`, marcadas como held-out en su nota; las de procedimiento no se agregaron porque no traen artículo esperado. Siguen siendo una muestra chica de un solo autor: el rendimiento real sobre cómo escriben los usuarios sigue sin medirse.

### Recuperación: sólo vectores, con permisos antes de ordenar

`ConsultasDeAyuda` corre **una** sentencia sobre la generación activa del índice, filtrando por modelo y dimensión:

1. El predicado de permisos va en el `WHERE`, **antes** de ordenar: un artículo oculto nunca compite por una posición. Aplica la misma regla de cualquiera-de que el Centro de ayuda a los permisos del módulo y a los del artículo (lista vacía = todos), con los códigos que devuelve `IConsultasIdentity.ObtenerCodigosDePermisosAsync`; nada de lo que manda el cliente interviene.
2. Mejor fragmento por artículo (`DISTINCT ON`), puntaje = similitud coseno.
3. Sólo los artículos con puntaje igual o mayor al **piso** de la calibración, los tres mejores, con un `statement_timeout` local a la transacción (2 s).

No hay búsqueda de texto completo ni fusión de rankings: con una fusión ingenua el spike arregló las etiquetas exactas pero redujo a la mitad las paráfrasis (hit@1 de 12/15 a 6/15). Referencia del spike (43 preguntas con artículo esperado, bge-m3, **muestra chica y escrita por el mismo agente que la midió**): el artículo correcto salió primero en 35/43 y entre los tres primeros en 42/43; paráfrasis 12/15 en el primer puesto; etiquetas exactas 6/10 en el primero y 9/10 entre los tres (el vector es el peor método para etiquetas, y por eso se lista de a tres).

Como el filtro precede al ranking, el resultado es función sólo de los artículos visibles. Si el mejor candidato está oculto lo reemplazan otros visibles (con el actor típico del spike, 17 ítems tenían oculto el artículo esperado y en 7 el sustituto superaba 0,531), y una pregunta cuyo único candidato está oculto toma el mismo camino de código que una fuera del corpus: la respuesta es idéntica campo por campo salvo los ids de hilo.

### El piso es bajo, y la consecuencia es honesta

El piso de `calibracion-ayuda.json` **no separa** lo respondible de lo que no está en el corpus: en el spike, las preguntas fuera del corpus puntuaron 0,473–0,583 de mejor artículo y las correctas 0,499–0,784, y ningún umbral dio cero errores sin descartar muchas respondibles (el óptimo respondió 3 de 10 fuera de corpus; el de cero errores se abstuvo en 11 de 43 respondibles). Por eso el piso sólo quita lo muy lejano: `piso = mínimo del mejor puntaje de los positivos cuyo artículo esperado entra entre los tres − 0,03`, calculado con `--calibrar-ayuda` sobre el subconjunto de calibración. Como ilustración, esa regla sobre el conjunto completo del spike daría cerca de 0,39; **el piso real todavía no existe** (ver «Cuándo se omite»).

Consecuencia: **una pregunta de procedimiento fuera del corpus normalmente recibe una lista, no «No encontré…»**. Lo que protege a quien pregunta cuando el primer candidato está mal son los otros dos candidatos, el texto literal del primero (se ve de un vistazo si sirve) y el botón «Ninguno me sirve», que además deja la señal para el panel de calidad.

### La respuesta

- **Lista** (1 a 3 artículos): `respondida`, cero llamadas, token de retroalimentación. El texto es un marco fijo más el texto **literal** del primer artículo según el tipo de su mejor fragmento (títulos de los pasos, un paso, una pregunta frecuente con su respuesta, o la sección «después»), con el enlace profundo a su ancla (`paso-N`, `preguntas-frecuentes`, ninguna para `articulo` y `despues`). Los otros candidatos viajan sólo en `ayuda.articulos` y el cliente los lista una vez, como enlaces: el texto no los repite. Nunca hay texto redactado por un modelo, puntajes, vectores, candidatos no listados ni códigos de permiso.
- **Sin artículo** (ninguno alcanza el piso): `no_contestable`, el texto fijo «No encontré un artículo de ayuda sobre eso», sin token, con un enlace a la portada del Centro de ayuda, y **sin caer al carril SQL**. Es el mismo texto siempre y no nombra áreas, términos ni permisos.
- **«Ninguno me sirve» / «Buscar en los datos»**: vuelve a contestar la pregunta original **del hilo** (nunca texto del cliente) por el carril SQL ordinario, sin la puerta de ayuda, con el cobro y los límites de cualquier pregunta de datos; tras un fallo `sin_articulo` el hilo también guarda la pregunta, y la respuesta de fallo sigue idéntica para un artículo oculto y uno inexistente. Sin pregunta en el hilo, sin cupo o con el breaker abierto, el carril SQL no corre y queda el texto fijo y el enlace, sin cobro; si corre, su resultado se devuelve tal cual (también una abstención o un rechazo) y se registra como un turno SQL común. Un turno que no es de ayuda borra la pregunta guardada; un detalle la conserva. El descarte deja su fila con la causa `ayuda_descartada` y la pregunta original; sin pregunta en el hilo no deja causa, para que la señal no se pueda falsificar.
- **Ofertas**: el cliente ofrece «Ninguno me sirve» y un «Más detalle» por artículo exactamente cuando `ayuda.resultado` es `articulos`; sin cupo restante se oculta «Más detalle». Un `sin_articulo` ofrece «Buscar en los datos» (la misma acción) si hay cupo. No hay campos booleanos de oferta. Un turno restaurado del historial no ofrece ninguna acción.

### «Más detalle»

Una llamada al modelo, sobre **un** artículo, con cupo como cualquier turno con modelo:

- Se sirve sólo para un artículo que **este hilo** listó (el hilo guarda la última lista servida), con los permisos releídos de identidad en ese momento. Un artículo nunca listado, un hilo vencido y una visibilidad perdida dan **la misma** respuesta, sin llamada: el texto fijo de «sin artículo» con el enlace al Centro y `resultado = detalle_no_disponible`. Ninguna redacción distinta le diría a quien pide que el artículo existe.
- La llamada usa la cadena de proveedor del turno (techo, breaker, compuerta, medidor), temperatura 0, sin razonamiento y salida acotada a `TopeDeTokensDelDetalle` (400). El prompt es `InstruccionesDelDetalle` (el texto de la corrida C del spike, byte a byte; un test fija su SHA-256) y el mensaje lleva la pregunta **original** de la lista y el artículo como texto plano determinista (`RenderizadorDeArticulo`). Sin modelo disponible el turno es `servicio_degradado` con cero llamadas y la lista anterior no se toca.
- La respuesta muestra el texto literal del mejor fragmento del artículo, después la prosa bajo el rótulo «Redactado por el modelo» y la ficha del artículo. Una salida que contiene la frase de abstención (detectada normalizada, sin depender de la cadena exacta) se reemplaza por la oración fija «Este artículo no responde esa pregunta.», **sin prosa**, cobrada, sin token. Una salida cortada en el tope o vacía termina igual, con las causas `generacion_cortada` o `respuesta_ininteligible`.
- **La fidelidad es una garantía medida, no absoluta.** El prompt le pide al modelo nombrar sólo controles, campos y pantallas que el artículo nombra; en el spike (corrida C, 26 casos que además sirvieron para escribir el prompt, un único juez LLM, Qwen3-8B en la 3070) con el artículo correcto 16 casos dieron 10 fieles, 5 fieles con omisiones, 1 con error y 0 abstenciones indebidas; con el artículo equivocado 8 casos dieron 6 abstenciones correctas, 1 fiel con omisiones y 1 que inventa. Varias respuestas correctas quedaron como una lista de títulos de pasos. La medición sobre preguntas nuevas, puntuada por una persona, es la hoja del eje de ayuda (**pendiente**).
- **La abstención por artículo equivocado no es determinista**: en el servidor local de desarrollo, con temperatura 0, el mismo caso de artículo equivocado se abstuvo en una corrida y no en dos corridas idénticas. No hay que leer «temperatura 0» como «misma salida».

### El índice

- **Fuente única.** `Recursos/centro-de-ayuda.json` es un snapshot **generado** desde los artículos TypeScript (`corpusDeAyuda.test.ts` con `ACTUALIZAR_AYUDA=1`); ninguna edición a mano vale. Un test de deriva falla nombrando cada artículo desactualizado, agregado o quitado, y el filtro de rutas del CI incluye el snapshot. Las imágenes no se exportan.
- **Fragmentos.** Regla v1: uno del artículo (resumen, introducción y títulos de los pasos), uno por paso, uno por pregunta frecuente y uno de «después». Se embebe `título\npalabras clave\ncuerpo`. Con el corpus actual son 313 fragmentos (32 / 171 / 78 / 32) de 57 a 298 tokens.
- **Tablas.** `asistente.ayuda_indice` (una fila: generación activa, modelo, revisión, dimensión, prefijo de pasaje, huella del corpus, regla) y `asistente.ayuda_fragmento` (columna `vector` sin dimensión fija: toda consulta filtra por modelo y dimensión y se une a la generación activa). Detalle en [data-model.md](../data-model.md).
- **Indexador.** `IndexadorDeAyuda` es un `BackgroundService` registrado siempre; el arranque del Host no lo espera. Si lo guardado coincide con lo esperado (modelo, revisión, dimensión, prefijo, huella del corpus, regla, cantidad de fragmentos) queda listo **sin una sola llamada de embeddings**; si no, toma un advisory lock, embebe el corpus por lotes y en una transacción inserta la generación nueva, repunta `ayuda_indice` y borra las demás. Una falla deja la generación anterior. Reintenta a los 10 s, 30 s, 60 s y después cada 5 min, sin fin. Cambiar el modelo, su revisión, el prefijo, el snapshot o la regla re-embebe **todo** el corpus. Construirlo llevó unos 100 s en la CPU del spike (i5-9400F); en los hosts reales, **sin medir**.
- **Estado.** `EstadoDelIndiceDeAyuda` (singleton, lo lee cada turno) informa si el carril está disponible y por qué no: `Iniciando`, `SinRuntime`, `RuntimeInalcanzable`, `ModeloDistinto`, `RevisionDistinta`, `DimensionDistinta`, `SinEsquema`, `Construyendo`, `Base`, `SinCalibracion` y `RecursoInvalido`.

### Cuándo se omite

«Omitida» significa que el turno sigue exactamente como si el carril no existiera (sin error visible, con una línea de log con el motivo, nunca con la pregunta). No hay bandera: lo único que lo apaga es una condición que falta.

| Condición                                                                                  | Efecto                                                                                                                                                                                                                                                                                                         |
| ------------------------------------------------------------------------------------------ | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **No hay una entrada en `calibracion-ayuda.json`** para el modelo, la dimensión y la regla | El carril está **inactivo en todos los ambientes**. El archivo se entrega como lista vacía hasta que se commitee la primera calibración (motivo `SinCalibracion`). El índice se construye igual                                                                                                                |
| Extensión `vector` sin instalar                                                            | La migración 013 no falla: omite las dos tablas, aplica igual el `CHECK` de causas y registra que quedó sin extensión. Motivo `SinEsquema`; los datos y el resto del asistente funcionan. Cuando un administrador instala la extensión, la siguiente corrida de migraciones crea las tablas sin pasos manuales |
| Runtime de embeddings ausente, caído o con timeout (1000 ms)                               | En el arranque, el Host levanta igual y el indexador reintenta. Por turno, un timeout o un error HTTP omite el carril, y tres fallos seguidos abren un breaker de 30 s                                                                                                                                         |
| Runtime con otro modelo, otra revisión o vectores de otra dimensión                        | Índice no disponible hasta que coincidan                                                                                                                                                                                                                                                                       |
| Índice parcial, en construcción o de otro modelo                                           | No disponible; nunca se calcula una similitud sobre un índice parcial                                                                                                                                                                                                                                          |
| Recurso embebido mal formado                                                               | `RecursoInvalido`; `--validar-recursos` lo detecta antes del deploy                                                                                                                                                                                                                                            |
| Falla de la consulta de recuperación                                                       | Omitida; con la visibilidad de «Más detalle» falla cerrado (no se sirve nada)                                                                                                                                                                                                                                  |

### Evaluación

El eje de ayuda (`--ayuda`, `--calibrar-ayuda`, `--detalle-ayuda`) está implementado y sus pruebas corren con un generador de embeddings falso; el eje, la calibración y la hoja de fidelidad contra el runtime real son a pedido y **todavía no se corrieron**, así que **no hay piso calibrado ni línea de base de ayuda**, y las metas numéricas son una decisión pendiente del dueño. Ver [backend/eval/README.md](../../../backend/eval/README.md#el-eje-de-ayuda-centro-de-ayuda) y [lineas-de-base](../../../backend/eval/lineas-de-base/README.md#la-línea-de-base-del-eje-de-ayuda).

Lo que sí protege hoy el código, con tests: que ninguna pregunta del catálogo de ejemplos SQL ni de los datasets de capacidad, robustez y diálogo sea capturada por la puerta; que un artículo oculto no se liste en ninguna posición y que la respuesta equivalga a la calculada borrando las filas ocultas; que la lista, el «sin artículo» y la salida no llamen al modelo ni cambien el consumo; y el contenido del prompt de «Más detalle» (su hash).

### Costo en el modelo local

Sólo «Más detalle» toca el modelo, y su costo se mide en [modelo-local.md §9](../modelo-local.md#9-el-índice-de-ayuda-y-más-detalle). Los embeddings **no se cargan nunca en el Ollama compartido**.

## El carril determinista: retirado

El enrutador de dominio en modo sombra, el catálogo de intenciones (`intenciones.json`) y la resolución de slots se **retiraron** (`asistente-retirar-enrutador-sombra`). Corrían en cada turno, anotaban qué intención habría capturado la pregunta y el turno seguía por el carril SQL: nunca cambiaron una respuesta, y la decisión no podía servir de reemplazo cuando el modelo falla. La columna `asistente.registro_operativo.intencion_sombra` queda en el schema sin escritor (la migración 002, publicada, la declara; ver [data-model.md](../data-model.md)).

Cada turno sigue por el carril SQL. Un carril sin modelo —un plan determinista— y los edges hacia los `Contracts` de otros módulos (épica E6, ARS-46) serían un change propio, no un rescate de este código; el historial vive en `openspec/changes/archive/`.

## Presupuesto y degradación

Seis cotas — cuatro persistentes, en Postgres, y dos de proceso — más un estado
propio para cuando alguna se agota (asistente-administracion-de-uso).

### La cuota por actor (persistente, TD-011 actualizado)

Se mide en **turnos por día calendario UTC**, no en llamadas al modelo ni en
una ventana deslizante — eso es lo que cambió: la versión anterior contaba
llamadas en memoria (`CuotaEnMemoria`, ya eliminada) sobre una ventana
deslizante, y se perdía en cada redespliegue. Turnos/día es lo que un admin
no técnico puede razonar y configurar sin conocer el fan-out del pipeline, y
un presupuesto persistido necesita un límite de período estable y auditable.

Con una sola clave de API por ambiente, el proveedor factura al ambiente entero y no
puede atribuir consumo a nadie. Si la cuota no vive en la aplicación, no vive en
ningún lado.

Se acota por **identidad autenticada** y nunca por dirección de origen: todo el
tráfico entra por un túnel, así que un departamento tras NAT compartiría cupo con
sus vecinos.

El cupo efectivo de un actor sale de `asistente.presupuesto_usuario` (un
override vigente, siempre gana, más chico o más grande que el default de su
rol) o, si no hay override, del **mínimo** entre los cupos de
`asistente.presupuesto_rol` de sus roles vigentes que estén **activados**
(mayor que cero) — un rol sin tope (cero) no arrastra a los demás a cero por
ser el número más chico. `0` desactiva el cupo, mismo convenio que el resto
del módulo; los siete roles se siembran en cero hasta que el Departamento
confirme los números reales.

El consumo se **deriva** contando, al vuelo, las filas de
`asistente.registro_operativo` del día con `llamadas_al_modelo > 0` — nunca
un contador propio, para no abrir una segunda fuente de verdad que pueda
desincronizarse del registro real. Un turno cuenta si y solo si invocó al
modelo al menos una vez: un saludo o un menú de aclaración resuelto sin
proveedor no gasta cupo.

El chequeo va **antes** del pipeline: superado el cupo no se emite ninguna llamada,
no una que falle. El cargo (la anotación del turno, que en la implementación
persistente es un no-op porque el consumo ya se derivó del registro) se hace
al terminar el turno, en el mismo `finally` que libera el candado del turno —
así un turno que se cae a la mitad paga igual lo que llegó a gastar.

### El tope organizacional

Un segundo límite, **de toda la organización**, en **USD estimados por mes**
y no en turnos: el cupo por actor responde "¿esta persona usa el asistente
con equidad respecto de sus pares?"; el tope organizacional responde
"¿estamos a punto de recibir una factura inesperada?" — y ahí el driver real
es tokens × precio, no cantidad de turnos, así que dos proveedores o dos
modelos a distinta verbosidad harían de "turnos" una mala proxy.

Se acumula **incrementalmente**, una vez por turno que invocó al modelo (mismo
guard que la cuota), con el precio vigente **en ese momento** —
`asistente.tabla_de_precios`, versionada por rango de vigencia—, contra
`asistente.consumo_organizacional_mensual` (una fila por año/mes; un mes sin
fila vale cero, así que el reset a fin de mes no necesita ninguna acción).
`0` en `asistente.tope_organizacional` desactiva el tope, mismo convenio.

Bloquea a **todos los actores por igual**, incluso a uno que todavía tiene su
propio cupo disponible — es el mismo choque de prioridad que el cupo, un
paso más adelante en `DisponibilidadDelModeloReal`. El texto al usuario
**nunca** menciona el costo ni el tope de la organización: esos números son
del panel de uso, gated por `asistente.administrar`.

Una fila sin ningún precio vigente para su proveedor/modelo **no acumula
nada** — nunca se costea en cero. Es una limitación conocida y no un bug: un
proveedor sin precio cargado no puede aportar al tope, y el panel de uso
sigue reportando esas filas como "sin precio", visibles.

### El turno exclusivo del actor

Un segundo turno del mismo actor mientras el primero está en curso se
rechaza — protege el límite de tasa compartido del proveedor (y, a futuro, el
modelo local de una sola GPU) de dos pestañas, dos dispositivos o un
reintento del cliente llegando a la vez. El guard del lado del cliente
(`useAsistente`, "un turno a la vez") es una cortesía, no un control: no
frena a dos pestañas.

Implementado con un **advisory lock de sesión de Postgres**
(`pg_try_advisory_lock`), no un candado en memoria: un candado de proceso
sólo protege una instancia del Host, y el Host puede correr más de una
(redespliegues rolling). Se toma en una conexión **dedicada, sin pool**
—liberar un candado de sesión exige que la MISMA conexión física llame
`pg_advisory_unlock`, y el pool podría reasignarla con el candado todavía
puesto— y es lo **primero** que se consulta en el turno, antes del cupo, del
tope y del mantenimiento: es el chequeo más barato y el más probable de
rechazar al instante. Se libera en el mismo `finally` que cobra la cuota, en
los cuatro casos (éxito, degradación, excepción, timeout del presupuesto del
turno) y también ante una cancelación del lado del cliente.

Un proceso que muere a mitad de turno libera el candado igual: Postgres lo
suelta en cuanto detecta el socket caído. Sólo un bug de código que se salte
el `finally` mientras el proceso sigue vivo podría dejarlo colgado — el mismo
modo de falla que cualquier otro `finally` olvidado.

### El modo mantenimiento (kill switch)

Un interruptor persistido y auditado (`asistente.modo_mantenimiento`, fila
única) que un admin prende o apaga con una razón — obligatoria para prender,
no para apagar. `GET /api/asistente/capacidades` lo reporta siempre, sin
caché de proceso: cada consulta relee la fila, para que dos instancias del
Host vean el mismo valor sin ningún mecanismo de invalidación.

Detrás de un puerto chico (`IDisponibilidadDelModulo`), a propósito: hoy lo
implementa Postgres, y nada de Azure se referencia en ningún lado —el puerto
existe para que un futuro backend en Azure App Configuration sea una clase
nueva y un cambio de composición, nunca un cambio en quien lo llama, mismo
patrón que el módulo ya usa para el proveedor del modelo.

Un admin con `asistente.administrar` puede seguir usando el asistente en
mantenimiento — para verificar la recuperación antes de reabrirlo a todos —,
pero el bypass es **sólo del motivo mantenimiento**: sigue sujeto a su propio
cupo, al tope organizacional y a la exclusión de turno concurrente. La
decisión de bypass la toma el LLAMADOR (`CapaConversacional`, que resuelve
los permisos del actor), nunca el puerto de almacenamiento del flag.

### Las dos cotas de tiempo

| Cota                                 | Dónde                                            |
| ------------------------------------ | ------------------------------------------------ |
| Timeout de una llamada al proveedor  | `ProveedorConBreaker`                            |
| Presupuesto total del turno (RNF-09) | `PresupuestoDelTurno`, en la capa conversacional |

**No son la misma cosa y la segunda no se deriva de la primera.** Cuatro llamadas de
diez segundos son cuarenta segundos de espera y cada una habría respetado su límite.
El presupuesto es un único `CancellationTokenSource` encadenado al token del
request, creado al entrar a la capa y propagado hacia abajo.

Las etapas conservan sus propios timeouts —el de sentencia libera el backend de la
base, cosa que cancelar un token no hace—, pero ninguno de ellos es la cota del
turno.

`PresupuestoDelTurno.Vencio` distingue «se acabó el tiempo» de «el usuario cerró la
pestaña». Sin esa distinción, cada abandono se registraría como una caída del
servicio.

### El circuit breaker

Tres estados —cerrado, abierto, en prueba—, con el estado en el proceso y no en el
request. Cuenta **fallos de transporte y de timeout**, nunca rechazos semánticos: un
modelo que devuelve una respuesta que el validador descarta está sano, y cortarle las
llamadas por eso apagaría el asistente cada vez que alguien pregunta algo difícil.

En prueba deja pasar **una sola** llamada, no una por turno: con varios turnos
concurrentes, «una por turno» sería una avalancha contra un proveedor que recién se
levanta.

El proveedor se envuelve de afuera hacia adentro, de más barato a más caro:

```
ProveedorConTechoDeLlamadas   ← techo del turno
  └─ ProveedorConCompuerta    ← sólo `ollama` y `local`, y sólo con MaximoDeLlamadasConcurrentes > 0
       └─ ProveedorConBreaker ← estado del proveedor (uno por `Nombre`) + timeout por llamada
            └─ proveedor real
```

### Selección del modelo en caliente (`asistente-modelo-en-caliente`)

El proveedor y el modelo ya no se eligen una sola vez por proceso. Un `ResolutorDelProveedor` **scoped** decide, **una vez por turno**, con qué adaptador corre ese turno:

- **Con selección guardada** (`asistente.modelo_vigente`, una fila, `id = 1`): arma el adaptador desde esa fila. Las cuatro empresas en la nube (`anthropic`, `openai`, `google`, `mistral`) corren en `ProveedorChat`, sobre `Microsoft.Extensions.AI` (`IChatClient`), con la clave de la empresa descifrada de `asistente.credencial_de_proveedor` (AES-GCM, clave maestra `Asistente__ClaveMaestra`). Los servidores locales siguen en sus adaptadores (`ollama` → `ProveedorOllama`, `local` → `ProveedorLocal`), armados por los mismos `ArmarOllama` / `ArmarLocal` de siempre: la pantalla sólo elige un identificador, nunca una URL ni una credencial.
- **Sin selección**: devuelve exactamente lo que el registro construye desde el ambiente (`Asistente__Proveedor`, `Asistente__Modelo`, `Asistente__ModeloDeRedaccion`). El arranque no lee la base y el ping responde con la configuración incompleta.

La selección **no se cachea en el proceso** —varias instancias del Host comparten la base y un cambio rige desde el turno siguiente en todas— y un turno **termina en el adaptador con el que empezó**: el resolutor lee la fila la primera vez que se le pregunta y no vuelve a leerla en ese scope. Pregunta primero **quién** es el adaptador (disponibilidad y enmascarado sólo necesitan eso) y arma la cadena recién en la primera llamada al modelo, así que un turno resuelto por el carril determinista no construye ningún adaptador. Una selección cuyo adaptador no se puede armar (clave ausente o ilegible, servidor local no configurado) no revienta el turno: se vuelve un adaptador que falla cada llamada como falla del proveedor, que el breaker cuenta y el carril degrada.

Qué cambia en la cadena con una selección:

| Pieza                  | Regla                                                                                                                                                                                                                                         |
| ---------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Nombre                 | Todo adaptador se llama `"{empresa}/{modelo}"` (`simulado` a secas), la forma que ya usan `registro_operativo.proveedor` y `tabla_de_precios`.                                                                                                |
| Breaker                | Uno por `Nombre` (`RegistroDeBreakers`). Cambiar de modelo no hereda un corte abierto, y volver a uno que sigue caído lo encuentra abierto. `DisponibilidadDelModeloReal` pregunta por el del adaptador que el turno resolvió.                |
| Compuerta              | Sólo `ollama` y `local`: modela una GPU, vengan de una selección o del ambiente (un ambiente `anthropic` o `simulado` ya no pasa por ella aunque `MaximoDeLlamadasConcurrentes > 0`). Una empresa en la nube tiene techo y breaker, nada más. |
| Saturación             | El 429/503 del servicio compartido sigue siendo `ProveedorSaturado`: el breaker no lo cuenta. El 429 de una empresa en la nube sí es una falla de transporte y se cuenta.                                                                     |
| Redacción              | Con selección, `ModeloDeRedaccion` del ambiente se ignora: el modelo elegido genera **y** redacta.                                                                                                                                            |
| Enmascarado            | `RedaccionSinEnmascarar` sólo rige si el adaptador **resuelto** corre en hardware propio (`ollama`, `local`). Cualquier empresa en la nube enmascara, diga lo que diga el ambiente.                                                           |
| `AnuncioDeLaRedaccion` | Sigue describiendo el estado del ambiente al arrancar; el estado efectivo de un turno lo decide el adaptador resuelto.                                                                                                                        |
| Caché de consultas     | `CacheDeConsultasGeneradas.Vaciar()` lo llama la escritura de la selección (slice 3), para que una consulta generada por el modelo anterior no se sirva después de cambiar.                                                                   |

`ProveedorChat` hace **un intento por llamada** —el único reintento es `ReintentoDeTransporte`, y los reintentos del SDK van en cero— y traduce las fallas de los dos SDK a `HttpRequestException` con el código HTTP preservado y **sin** mensaje del proveedor ni excepción interna: un 401 puede devolver parte de la clave y el carril loguea lo que atrapa. Anthropic arma su pedido con tipos crudos (`cache_control` sobre el prefijo, `output_config.effort`, nunca `ChatOptions.Reasoning`, que enciende el pensamiento extendido), y un test fija que el cuerpo sea idéntico al de `ProveedorAnthropic`. Los tipos de ambos SDK viven en `ProveedorAnthropic.cs` y `ClientesDeChat.cs`.

#### Precios versionados (`asistente-modelo-en-caliente`, D9)

El costo estimado sigue saliendo de `asistente.tabla_de_precios`, pero ahora la tabla tiene
escritor: `POST /api/asistente/administracion/precios` carga un precio por modelo del
catálogo (también para `ollama` y `local`, que quedan «sin precio» hasta que se cargue uno;
nunca cuestan cero). Cada escritura **cierra la versión abierta y abre otra** en una
transacción, nunca edita una fila: los lectores (`ConsultasDeUso`,
`PresupuestoOrganizacionalPersistente`, `CalculadoraDeCosto`) eligen la versión cuyo rango
`[vigente_desde, vigente_hasta)` contiene el instante del turno, así que el uso anterior al
cambio conserva el precio viejo y el uso de un modelo antes sin precio sigue «sin precio»
hasta la fecha de vigencia.

Decisiones: la fecha de vigencia es un día (UTC, como el resto del módulo) y no puede ser
anterior al inicio de la versión abierta (igual sí); sin precio de caché se usa el de
entrada; los montos admiten hasta seis decimales por millón y hasta US$ 10.000, para que la
conversión por token entre exacta en `numeric(18,12)`. La acción de auditoría es
`precio.cargar`. `GET /administracion/modelo` expone el precio vigente de cada modelo
(`precios`) para que la pestaña Modelo distinga «Sin precio cargado» de «Precio vigente
desde …».

### El modo degradado no se inventa: se expone

Cinco de los ocho pasos del pipeline no necesitan proveedor. La falta de modelo **no
corta el turno**: la capa conversacional resuelve el veredicto una vez, antes de
empezar, y lo consulta solo donde hace falta.

| Con el modelo caído, sin cupo, sin tope o en mantenimiento | Qué pasa                       |
| ---------------------------------------------------------- | ------------------------------ |
| Un saludo o un agradecimiento                              | Responde, cero llamadas        |
| Una pregunta con entidad ambigua                           | Devuelve su menú de aclaración |
| La respuesta a un menú abierto                             | Se reconoce y se cierra        |
| Una pregunta de seguimiento                                | Se responde sin reescribir     |
| Una pregunta que exige generar SQL                         | Servicio degradado             |

El texto distingue las causas. Con la cuota agotada el sistema **sabe** cuándo
vuelve el cupo y lo dice; con el proveedor caído no lo sabe nadie y no promete plazo;
con el tope organizacional agotado, nunca menciona costo ni tope; con el
mantenimiento activo, nombra la razón que el admin escribió al activarlo.

**`MotivoSinModelo` tiene hoy seis valores** (`Ninguno` no cuenta, es "se puede
llamar"): `CuotaAgotada`, `ProveedorCaido`, y los tres que suma
asistente-administracion-de-uso — `TopeOrganizacionalAgotado`,
`TurnoConcurrente`, `Mantenimiento`. **Los seis siguen resolviendo como el
mismo `EstadoDelTurno.ServicioDegradado`** del contrato HTTP: el "carril es un
servicio... antes de tener los cuatro estados" es un invariante deliberado
(ver "Decisiones registradas" más abajo), y cada motivo nuevo es,
semánticamente, "no se puede conseguir una respuesta del modelo ahora" —
exactamente lo que ese estado ya significa para el cliente. `TurnoConcurrente`
es la única excepción de ORIGEN: no pasa por `DisponibilidadDelModelo` — el
candado del turno se consulta antes de siquiera resolver el hilo, así que un
segundo turno concurrente nunca llega a correr ninguno de los ocho pasos del
pipeline, ni los que no necesitan proveedor.

## Los dos registros

Dos tablas en el schema `asistente` que **no se cruzan**, con retención de 90 días y
purga automática.

| Registro             | Guarda                                                                                                         | No guarda                                |
| -------------------- | -------------------------------------------------------------------------------------------------------------- | ---------------------------------------- |
| `registro_operativo` | actor, momento, carril, estado, llamadas, tokens, latencia, reintento, truncado, proveedor, motivo del rechazo | El texto de la pregunta, y la credencial |
| `registro_analitico` | pregunta, categoría, estado, **fecha redondeada al día**                                                       | El actor, la hora exacta                 |

La columna `proveedor` guarda la identidad que expone el puerto —`anthropic/claude-sonnet-5`—, nunca la clave. Es lo que permite separar el costo de antes y el de después de un cambio de modelo, que sin ella quedarían mezclados en la misma serie. Va solo al registro operativo: en el analítico sería una dimensión más por la cual agrupar preguntas, y a esta escala cada dimensión achica el conjunto en el que un usuario se esconde.

**`motivo_rechazo` (`asistente-rechazos-dinamicos`) va por el mismo motivo.** Guarda
el motivo declarado por la generación —`fuera_de_tema`, `otro_sistema`,
`muy_general`, `no_cubierto`— sólo cuando el turno terminó en un rechazo declarado
por el modelo; nulo (sin default) en cualquier otro turno, incluidos el rechazo del
validador, el error del motor, el resultado vacío y una generación cortada por el
techo de tokens. **Sólo va al operativo, nunca al analítico**: quien tiene acceso al
operativo ya lee el texto de la pregunta ahí mismo, así que el motivo no le agrega
ninguna información — sumarlo al analítico sería, en cambio, una dimensión más por
la cual agrupar una pregunta anónima con otras del mismo día, exactamente el riesgo
que TD-012 ya documenta. El término del rechazo nunca se
persiste en ninguno de los dos registros. Habilita `SELECT motivo_rechazo,
count(*) FROM asistente.registro_operativo WHERE estado = 'no_contestable' GROUP BY
1` para la tasa de rechazo por motivo, sin cambio de esquema si algún día se quisiera
mostrar en el panel de administración.

**Ninguno guarda las filas devueltas ni la consulta generada.** Ni por defecto ni
detrás de un flag: son exactamente los datos que el enmascaramiento acaba de sacar
del camino de salida, y un `WHERE` puede llevar un documento. No están en el tipo
que recibe el escritor, así que no se pueden persistir por accidente.

**Por qué la fecha va redondeada**: con alrededor de treinta usuarios, un timestamp
preciso en las dos tablas permitiría reidentificar al autor de cada pregunta con un
join por tiempo. Desvincular sin quitar la hora no desvincula nada.

**Por qué el analítico no tiene clave secuencial**: una identidad autoincremental
sería, ella misma, la clave del join —la fila _n_ de una y la fila _n_ de la otra
serían el mismo turno—. Usa un UUID aleatorio. Queda un residual: el orden físico de
las filas todavía correlaciona. Está declarado, y es TD-012.

**Sin `audit.attach`, y declarado explícito en la migración.** Todas las tablas del
repositorio lo llaman al final de su archivo; acá no, porque `audit.change_log`
guarda la fila entera en JSON y no tiene política de retención: el texto de cada
pregunta sobreviviría a la purga en otro lado. La ausencia es una decisión, y hay un
test que falla si a alguna de las dos tablas le aparece el disparador.

**Los escribe la conexión dueña.** Los dos roles de solo lectura tienen el schema
`asistente` revocado entero: un asistente que pudiera consultar el registro analítico
respondería «qué le preguntó fulano al asistente» a cualquiera con el permiso de
consulta.

**El registro nunca hace fallar un turno.** Un registro que rompe el turno que estaba
registrando convierte la observabilidad en una fuente de indisponibilidad. Es la
decisión inversa a la del enmascarador, y a propósito: ahí un fallo silencioso filtra
datos, acá un fallo ruidoso niega un servicio que funciona.

## El modelo en reposo (`asistente-modelo-en-reposo`)

Con el proveedor `ollama`, la GPU compartida descarga el modelo tras `OLLAMA_KEEP_ALIVE` de ocio, al recrear Ollama o cuando otro inquilino carga uno distinto; el primer turno paga la carga sin explicación. `CargaDelModelo` (singleton, `Infrastructure/`) lo detecta con `GET /api/ps` —comparando el modelo y, si Ollama lo informa, el contexto con el que está cargado— y lo precarga con `POST /api/generate`. Reglas:

- El estado sale de la identidad que resolvería el turno (`ResolutorDelProveedor`), no de la configuración: una selección en caliente sobre `ollama` cuenta. Otros proveedores: `no_aplica`.
- Lectura cacheada 30 s con un solo pedido en vuelo; un turno exitoso la marca `listo` sin gastar `/api/ps`. Sin la ruta en Traefik, `desconocido` y el chat no muestra nada.
- Cualquier actor con `asistente.consultar` puede activar; una carga por ambiente, enfriamiento de 30 s, fuera de la cadena del turno (sin cupo, techo, breaker ni compuerta). Se activa sólo el modelo de generación: `ModeloDeRedaccion` no se usa en ningún ambiente.
- El log de cada carga lleva modelo y desenlace, nunca actor, URL ni cuerpo; no es un evento de auditoría porque no cambia datos.

El aviso en el chat (`AvisoDeModeloEnReposo`) y su sondeo están en el [design spec](../../product/designs/asistente-conversacional-design-spec.md).

## La superficie de usuario

`frontend/src/features/asistente/`, con **un solo montaje**: un lanzador en la
barra superior que abre la conversación en un **modal centrado** —`PanelAsistente`—.
Hasta `asistente-rediseno-v3` (ARS-140/ARS-151, tasks.md §10) había una segunda
implementación, una ruta `/asistente` a página completa; se borró porque dos
implementaciones se desincronizan, y porque una ruta a la que hay que navegar no
resuelve el descubrimiento: si el usuario tiene que acordarse de que el asistente
existe y buscar dónde está, no lo usa. Es un modal y no un cajón lateral porque la
conversación es la tarea mientras dura: un cajón compite por el ancho con una
pantalla que quedó atrás y a la que nadie está mirando.

`/asistente` sigue existiendo, pero sólo como redirect: lleva a la home (`/portal`)
con la marca `?asistente=abrir` en la URL, que el lanzador consume —con el permiso
abre el modal y borra la marca; sin él sólo la borra— (design.md D8 de
asistente-rediseno-v3). Un vínculo viejo nunca queda en una pantalla muerta.

**El lanzador elimina un fake UI.** En la barra superior había un botón «Ayuda»
`disabled` con `title="Próximamente"`, que es exactamente lo que el invariante #7
prohíbe. Activarlo con el asistente quita superficie falsa en lugar de agregar
superficie nueva.

### El acceso se pregunta, no se deduce del rol

El frontend consulta `GET /api/asistente/capacidades`: si responde, hay acceso; si
responde `403`, no.

Lo tentador sería una lista de roles —«todos menos Docente»— y es el mismo antipatrón
que el backend rechazó al sembrar el permiso: `identity.roles` **no es un catálogo
cerrado**, Secretaría puede crear roles desde la aplicación, y una lista embebida
falla **abierta** con cualquiera que no conozca. El fallo no daría error: le mostraría
el asistente a alguien que no debería verlo.

El catálogo que trae de vuelta es el mismo que la vista necesita para su pantalla
inicial, así que la consulta no es un costo extra. Y sin acceso no hay formulario:
sin el permiso, el lanzador no pinta nada —ni el botón, ni una pantalla muerta—,
así que no hay ningún campo con botón que rechace al enviar.

### La conversación vive en el dueño del montaje

El estado de la conversación —turnos, hilo, turno en vuelo— lo crea `useAsistente`
en quien monta la vista: el lanzador de la barra. `PanelAsistente` lo recibe por
prop y no tiene conversación propia.

No es una prolijidad: el panel se monta al abrir el modal y se desmonta al cerrarlo,
y Esc o un clic afuera —también sin querer— cierran. Con el hilo en el panel, un
clic fuera tiraba la conversación entera y el turno en vuelo con ella. El lanzador
vive con la barra, así que al reabrir la conversación sigue donde estaba, y un turno
que estaba en vuelo al cerrar llega igual y espera.

Nada se guarda en el navegador: las filas traen datos personales, y persistirlas en
`localStorage` sin política de retención contradice lo que el enmascarador acaba de
proteger. La conversación muere al recargar, como decidió el backend al no
persistir el hilo.

### Un turno a la vez, y el cliente nunca queda colgado

Mientras hay un turno en vuelo no se envía otro —ni por Enter, ni por el botón, ni
por un chip—, aunque se puede seguir escribiendo. Dos pedidos concurrentes son dos
claves de idempotencia, es decir dos cobros, y el segundo sale con el hilo viejo o
nulo y abre una conversación que nadie pidió. El guard vive en el hook, no sólo en
la vista, para que ningún montaje futuro lo pierda.

Cada turno viaja con un `AbortSignal` y un timeout **por request** de 160 s, apenas
sobre el presupuesto de 150 s del turno en el backend: el que corta tiene que ser el
servidor, con su mensaje de degradado, y el cliente es sólo la red de seguridad. El
timeout no va en el cliente HTTP compartido porque el resto de la aplicación no
tiene turnos de 150 s.

Un `404` de hilo perdido —el backend los expira por inactividad— descarta el
identificador del lado del cliente: la siguiente pregunta abre una conversación
nueva en lugar de repetir el mismo error.

### Reintentar reusa la clave, y sólo sobre un turno que terminó en error

Un turno que falló ofrece «Reintentar», que reenvía el mismo texto con la misma
`Idempotency-Key`: es el uso documentado de la clave, y si el backend ya había
terminado cuando se cortó la conexión, devuelve lo que guardó sin volver a llamar al
modelo.

**El límite sale de leer el backend.** `IdempotenciaEnMemoria` consulta la caché
**antes** de ejecutar el turno y guarda **después**, sin registrar el turno en
curso: un segundo pedido con la misma clave mientras el original sigue corriendo
ejecuta el turno entero otra vez, y el último `Guardar` pisa al primero. Por eso el
botón existe únicamente en turnos con error —red, 5xx, 404, timeout del cliente—,
que llegan cuando el request ya terminó, y **nunca** en vuelo ni sobre un turno
que el usuario dejó de esperar.

### «Dejar de esperar» dice exactamente lo que hace

Mientras hay un turno en vuelo aparece «Dejar de esperar», con el mismo umbral que
el indicador. Aborta el request del cliente y libera el campo, y eso es todo lo que
hace: el backend no se entera, sigue el turno hasta el final y cobra la cuota. El
turno queda con «Dejaste de esperar la respuesta. La consulta ya salió y cuenta para
tu cupo.», como nota y no como error —lo pidió el usuario—, y sin «Reintentar», por
el límite de arriba.

No se llama «Detener» ni «Cancelar» porque ninguno de los dos es cierto, y ni el
nombre ni ningún tooltip insinúan que se ahorró la llamada al modelo.

### Conversación nueva

«Nueva conversación» vacía el hilo y descarta el identificador; el backend acepta
un hilo nulo como conversación nueva, así que es real. Sin confirmación, porque no
hay nada persistido que perder. Deshabilitado sin turnos y en vuelo.

### El rail de conversaciones (`asistente-rediseno-v3`, ARS-142)

`RailDeConversaciones` reemplaza al cajón `ListaDeConversaciones`/`AbrirHistorial`
previo: vive **siempre montado** a la izquierda del modal (268 px expandido, 60 px
colapsado, con la misma transición de grilla del modal) en vez de abrirse a pedido,
porque el historial persistido (`GET /historial`) es información permanente, no un
estado transitorio de la conversación en vuelo. La preferencia de
expandido/colapsado se guarda en `localStorage` **por usuario**
(`asistente.rail.<userId>`, con `try/catch`: un storage que tira sigue permitiendo
alternar, sólo no recuerda la próxima vez) — nunca los turnos, por el mismo motivo
que el resto del feature no persiste nada en el navegador.

Cada turno respondido invalida `["asistente","historial"]` y usa
`RespuestaDelAsistente.Conversacion` (D13) para resaltar la fila activa y titular
el encabezado: el rail nunca adivina cuál conversación está viva, se lo dice la
propia respuesta del turno. La búsqueda del rail (`GET /historial?q=`) se mantiene
aunque el mock de referencia no la dibuje, porque las archivadas tienen que seguir
siendo encontrables por texto.

### Archivar y borrado diferido, desde el rail (ARS-143/ARS-144)

El «⋮» de cada fila abre `Archivar`/`Desarchivar` (activas) o `Desarchivar` (ninguna
fila archivada ofrece «Archivar» dos veces) y `Eliminar`, con el mismo criterio de
404-idéntico del backend para una fila ajena o inexistente. Archivar o eliminar la
conversación **activa** vacía el hilo a la pantalla de bienvenida — no queda un
panel mostrando una conversación que el rail ya no lista —, y «Deshacer» la
reanuda (`POST .../reanudar`) en vez de sólo destacarla de nuevo.

**Eliminar nunca es un `DELETE` inmediato del lado del cliente tampoco.** Un
`DELETE` (uno o «Borrar todas») devuelve `{ loteDeBorrado }`, la fila desaparece
del rail al instante (el backend ya la excluye de `GET /historial`), y
`AvisoDeDeshacer` — al pie del rail, visible incluso colapsado, superpuesto al
hilo — ofrece «Deshacer» durante los 10 s que la interfaz cuenta (el servidor da 15:
10 de aviso más 5 de margen de red, `Asistente__VentanaDeDeshacerSegundos`). Un solo
aviso a la vez: una acción nueva reemplaza al anterior en el mismo componente en vez
de apilarlos. Pasados esos 10 s sin deshacer, el borrado es lógicamente definitivo
del lado del cliente (ya lo era del lado del backend desde el `DELETE`); dentro del
minuto siguiente (`Asistente__PeriodoDeBarridoDeBorradosSegundos`) el
`BackgroundService` del servidor lo hace físico —ver «Historial de conversaciones»
más abajo—, sin que el cliente tenga que seguir abierto ni pedir nada más. «Borrar
todas» conserva su confirmación inline (única acción del historial que la pide,
porque afecta todo de una vez) y su copy ahora nombra las archivadas y el margen de
10 s; «Eliminar» de una sola fila no pide confirmación, porque tiene deshacer.

El anuncio de cada acción (archivar, eliminar, deshacer, vencimiento) sale por la
región viva **existente** del hilo (`Conversacion`'s `anuncio`, un `<li>` oculto
visualmente con la clase `adoc-sr` dentro del `role="log"` de siempre) y no por el
propio `AvisoDeDeshacer`, que es `role="presentation"`: el recuadro visible y el
anuncio a lectores de pantalla son dos superficies separadas a propósito, para que
el mismo texto no se anuncie dos veces por dos regiones vivas —un test cuenta
`aria-live` en la página y falla si aparece una segunda—. El foco va a «Deshacer»
al aparecer el aviso, a la fila restaurada al deshacer, y a la lista si el aviso
vence (o se resuelve) con el foco todavía en el botón.

### Editar y reenviar la última pregunta (ARS-147, design.md D9)

Sólo la última pregunta de la conversación —vigente o restaurada por «Reanudar»—
ofrece «Editar y reenviar»: un textarea inline reemplaza la pregunta, la respuesta
queda al 40 % de opacidad mientras se edita, y Escape cancela devolviendo el foco al
botón. Reenviar manda un `POST /consultas` normal con `reemplaza` (la
`Idempotency-Key` del turno en vivo que se reemplaza, o el `id` de
`turno_historico` de uno restaurado) y **no** con un endpoint propio: cupo,
candado e idempotencia tratan el reemplazo como un turno cualquiera, cobrado una
sola vez.

El backend resuelve la nueva pregunta contra la **misma foto de contexto** que
tenía la reemplazada —segmento vigente y aclaración pendiente snapshoteados antes
de ese turno, guardados en el propio `TurnoDelHilo`— y sólo pisa el turno viejo
(hilo en memoria y fila de `turno_historico`, en una sola transacción) si la
respuesta nueva llega a un resultado registrable; un `Reemplaza` que no nombra el
último turno vigente del hilo, o un hilo vencido, da `409` sin tocar nada. El
`claveDeRetroalimentacion` viejo se revoca (rechaza como un token desconocido en
adelante) y el título de la conversación **no cambia** — el historial conserva
sólo la versión final, sin contador de versiones ni rastro de la pregunta
reemplazada. La interfaz no dibuja «N / M»: la navegación de versiones del mock de
referencia se descartó por decisión de producto (design.md, «Decisiones… pendientes
de confirmación del PO»).

### Barra de acciones y motivos del 👎 (ARS-146)

`BarraDeAcciones` reemplaza a los botones de texto de `AccionesDelMensaje`/
`VotoDeRetroalimentacion` por íconos con nombre accesible y tooltip: «Copiar
respuesta», y con tabla «Ampliar tabla»/«Exportar a CSV», más 👍/👎 con
`aria-pressed`. Visible siempre en el último turno y en cualquiera ya votado;
en los demás aparece por hover o **foco dentro del turno** (nunca sólo hover, para
que el teclado la alcance), y siempre en el orden de tabulación aunque no se vea.
El panel del 👎 («¿Qué falló? Opcional») es de elección **múltiple** —«Datos
incorrectos», «No entendió la pregunta», «Faltan datos», «Otro», pastillas
independientes con `aria-pressed`, más un comentario libre acotado a 500
caracteres con contador y la pista «No incluyas datos personales.»—, igual que el
mock de referencia (PO-changed 2026-09-26; ver design.md D7/D14 y la
adenda de TD-012 en `docs/quality/tech-debt.md`). El motivo retirado `lento` no
aparece más en la interfaz ni en la API —se retiró del todo, no quedó como legado,
porque nada shippeó a producción con esa razón (ver «Retroalimentación del
turno»)—.

### Orden de la tabla y vista ampliada (ARS-145)

El orden de columnas es estado puramente del cliente (`ordenarFilas`, `numérico` /
`fecha ISO` / colación española, vacíos siempre al final, `stable sort` sobre el
índice original) y vive en el turno, no en `TablaDeResultado`: reabrir un turno
viejo no hereda el orden de otro. Los vínculos de celda (`Vinculos[]`) siguen la
fila **por su índice original**, no por su posición visual, así que ordenar nunca
rompe a qué trámite abre un clic. «Tabla ampliada» superpone el resultado sobre todo
el modal con «Copiar tabla»/«Exportar a CSV» en el **orden mostrado** —nunca el
orden en que la respuesta llegó—; Escape la contrae sin cerrar el modal encima, y
el foco vuelve a «Ampliar tabla».

### Menciones «@materia» / «#docente», del lado del cliente (ARS-148)

`PopoverDeMenciones` es un combobox ARIA (`aria-activedescendant`) que sólo busca a
partir de 2 letras (antes, un aviso fijo, cero pedidos al backend); cada resultado
elegido queda como chip en el composer y viaja en `referencias` mientras su texto
siga en la pregunta —borrar el `@materia`/`#docente` del texto quita también la
referencia, para que nunca se manden ids que ya no corresponden a nada visible—.
Escape cierra el popover, nunca el modal (mismo orden de escapes que el menú «⋮» y
la tabla ampliada).

**Un turno reanudado o leído del historial muestra sus menciones como chip, igual
que uno en vivo** (decisión 15 del PO, 2026-09-26; ya no es la limitación
conocida que este párrafo describía antes). `TurnoDeHistorialDto` (`GET
/historial/{id}`, «Reanudar») expone `menciones: [{ tipo, id, etiqueta }]` por cada
referencia guardada en `turno_historico.referencias`, re-resuelta con
`IBuscadorDeMenciones.ResolverAsync` contra el alcance **actual** de quien lee —
nunca el que tenía el actor que hizo la pregunta originalmente. Una referencia que
ese alcance ya no llega a ver se omite de la lista, nunca se filtra; la pregunta
queda con el texto tal como se escribió («@Análisis Matemático») y, sin su chip,
se ve como texto plano. `etiqueta` es el texto exacto que insertó el composer al
elegirla, así que el cliente reusa `ubicarMenciones` —la misma función que ya
ubica un chip en vivo— para pintarlo, sin que el backend calcule posiciones.
Editar y reenviar una pregunta reanudada conserva la referencia mientras el texto
de su mención siga presente en lo editado, con la misma regla que un envío
cualquiera. `SoporteHistorialController` **no** gana este campo: quien lee ahí
nunca es el actor cuyo alcance decide la visibilidad de una mención ajena, y ese
endpoint ya se limita a texto y momentos, sin ninguna interacción.

**La persistencia de `referencias` es independiente del carril SQL** (gap
encontrado antes de commitear, corregido el mismo día). `turno_historico.referencias`
salía únicamente de `ResultadoDelTurno.ReferenciasEjecutadas`, y sólo el camino de
`CarrilSql` que termina bindeando marcadores lo llena — un turno que se abstuvo, pidió
aclaración, se degradó o fue una respuesta social/meta nunca entra a ese camino, así
que quedaba sin `referencias` igual que sin `sql_resuelto`, y un turno así reanudado
mostraba la mención como texto plano; «Editar y reenviar» sobre él —el caso más común,
la gente edita después de un rechazo— perdía la referencia. `CapaConversacional.RegistrarAsync`
ahora numera las menciones que el pedido declaró —ya revalidadas por el controller—
con `MarcadoresDeReferencias.Asignar` cuando `ReferenciasEjecutadas` viene nulo o vacío,
y persiste eso en su lugar; `sql_resuelto` sigue nulo en esos casos, sólo `referencias`
gana el respaldo. El hilo en memoria (`TurnoDelHilo`/`HiloConversacional.ReferenciasVigentes`)
queda intacto: sólo el carril SQL agrega un `TurnoDelHilo`, así que este respaldo nunca
toca la herencia entre turnos de un mismo segmento. «Volver a consultar» no se ve
afectado: ya exige `SqlResuelto` no nulo antes de mirar `Referencias`.

**Revalidación de menciones heredadas.** Cada mención que un turno reutiliza
—«Volver a consultar» sobre un turno propio, o el primer turno de una conversación
recién reanudada— se revalida contra el alcance **actual** del actor con la misma
búsqueda que `GET /menciones`, nunca contra el alcance que tenía cuando se hizo la
pregunta originalmente: un permiso o un ámbito que se achicó desde entonces hace
que la re-ejecución se abstenga con el mismo texto amigable que cualquier SQL que
ya no corre, nunca un error crudo ni una ejecución contra la entidad equivocada.

### La accesibilidad, que es donde estaba el defecto conocido

| Regla                                                          | Por qué                                                                                                                                                                                                                                                            |
| -------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `role="log"` + `aria-live` **solo sobre la lista de mensajes** | En el prototipo previo la región envolvía el contenedor entero, así que cada re-render hacía que el lector leyera todo de nuevo                                                                                                                                    |
| La línea de métricas, **fuera**, y sólo en modo debug          | Cambia en cada turno: adentro es lo que más ruido genera; desde la decisión 14 del PO (2026-09-26) tampoco se monta fuera del modo debug (`VITE_ASISTENTE_DEBUG`), el mismo switch de «Cómo lo interpreté»                                                         |
| El indicador, en su propio `role="status"` y fuera del log     | Es un estado, no un mensaje de la conversación                                                                                                                                                                                                                     |
| Umbral de aparición del indicador                              | Los tres carriles se diferencian en un orden de magnitud; un indicador que parpadea es peor que ninguno                                                                                                                                                            |
| Foco al campo de entrada al responder                          | Quien usa teclado o lector no tiene que volver a buscarlo                                                                                                                                                                                                          |
| Foco de vuelta al lanzador al cerrar el modal                  | Sin eso el foco se perdía en `body`, y quien navega por teclado tenía que volver a encontrar la barra                                                                                                                                                              |
| `inert` sobre `#root` mientras el modal está abierto           | El `Modal` de la librería no contiene el foco: Tab se escapaba hacia la página de atrás. Se portalea a `body`, hermano de `#root`, así que hacer inerte la raíz contiene el foco sin un trap a mano. Es un workaround (TD-014) hasta que el `Modal` traiga el suyo |
| El razonamiento, como `<details>` cerrado dentro del mensaje   | Es parte de la respuesta y va en la región viva; el contenido de una disclosure cerrada no se anuncia hasta abrirla, así que no le agrega ruido al lector                                                                                                          |
| La columna sensible, anunciada                                 | Un candado sólo visual no le dice nada a quien no lo ve: el candado va `aria-hidden` y la cabecera lleva «(dato personal)» sólo para lectores                                                                                                                      |

**No se inventan etapas.** «Interpretando… consultando… redactando…» exigiría streaming
del servidor, que cambia el contrato; un progreso simulado por temporizador sería el
mismo fake UI que este cambio vino a eliminar.

### Lo que se muestra, y lo que no

Los cuatro estados se renderizan distinguibles, y el **degradado va como aviso, no como
error**: un banner rojo le diría al usuario que hizo algo mal, y su pregunta no tiene
nada de malo.

`opciones` sólo se presenta en la aclaración: continúa el turno esperando una elección.
Ningún otro estado ofrece preguntas nuevas para probar — desde ARS-149 el único lugar
con ejemplos clicables es la pantalla de bienvenida.

**El razonamiento se lee a pedido, y sólo en modo debug.** El backend lo redacta
para el usuario final y lo sigue mandando en toda respuesta —queda visible en
devtools/network, es una decisión aceptada—, pero el cliente sólo lo RENDERIZA como
disclosure cerrada, «Cómo lo interpreté», al lado de «Ver la consulta», cuando la
variable de build `VITE_ASISTENTE_DEBUG` vale `"true"` (asistente-razonamiento-solo-en-debug).
Apagado por defecto, y sin fallback a `import.meta.env.DEV`: a diferencia de
`VITE_DEVELOPMENT_AUTH_ENABLED`, correr `vite dev` no lo prende solo. El resolver
puro vive en `frontend/src/features/asistente/utils/modoDebug.ts`. La pregunta
interpretada queda **visible** como «Entendí: …», fuera de la disclosure y sin
depender del modo debug: es el aviso de que la pregunta se reinterpretó, y
esconderlo derrotaría su razón de ser.

**Ninguna etiqueta interna llega a la pantalla.** `metricas.categoria` —el carril
que resolvió el turno— salió del tipo del cliente: el backend la sigue mandando y lo
que no está en el tipo no se puede pintar por descuido. `cubre[].nombre` es
`schema.tabla` y tampoco se muestra, ni `cubre[].descripcion`: es el comentario de
la tabla en PostgreSQL, el mismo texto que va al modelo en el prefijo del prompt,
con nombres de tablas y advertencias para el modelo. De las áreas del catálogo
sólo se dice cuántas hay, en la línea del alcance.

Las columnas sensibles se renderizan como tabla con los **valores reales** —nunca
viajaron al modelo— y **se marcan**: candado en la cabecera y una leyenda bajo la
tabla, «Las columnas con candado contienen datos personales.». Se dice qué es
personal, no por dónde viajó ni cómo se enmascaró: eso es mecánica interna. El
truncado se avisa **sin números**: «ves 3 de 124» es un canal de inferencia sobre
datos que el usuario no puede ver.

**Sólo acciones reales por mensaje.** «Copiar respuesta» y, con tabla, «Copiar
tabla»/«Exportar a CSV», únicamente cuando el portapapeles del navegador existe;
👍/👎 (calificar) y, en la última pregunta, «Editar y reenviar», los dos con
backend propio — ver «Barra de acciones y motivos del 👎» y «Editar y reenviar la
última pregunta» más arriba. **Regenerar y adjuntar siguen sin backend** y por
eso siguen sin botón: uno que no hiciera nada sería el fake UI que el invariante
#7 prohíbe.

## Historial de conversaciones y acceso de soporte

**El hilo en memoria (`HiloConversacional`) siempre fue "guarda preguntas y nunca
filas" — este feature persiste exactamente eso, sin ampliar el invariante.**
Cada turno de cada conversación se escribe a `asistente.hilo_historico`/
`asistente.turno_historico`: la pregunta interpretada, la SQL que respondió
(cuando hubo una), el estado del turno y los dos momentos. Nunca las filas
que devolvió una consulta, nunca el texto redactado de la respuesta.

**No hay opt-out por conversación, y es una decisión de producto, no un
descuido.** El sistema tiene que poder responder "el usuario X preguntó Y" —
a través del historial propio del usuario, y a través del acceso de soporte
auditado — y un modo que se pudiera saltear contradiría eso directamente. La
única exclusión es `Fallo`: un turno que revienta con una excepción no
prevista nunca produjo un cuerpo HTTP (el mapeo del contrato revienta si se
le pide un nombre público para ese estado), así que no hay nada coherente
que mostrar en una conversación retomada para él.

**El punto de escritura es el mismo que ya escribía los dos registros
anónimos**: `CapaConversacional.RegistrarAsync`, el único lugar que ve las
tres salidas del turno (éxito, timeout, excepción) con el actor, el mensaje y
un reloj ya en la mano. `IRegistroDeHistorial` nunca hace fallar el turno —
mismo criterio que `IRegistroDelTurno` — porque el turno ya se resolvió y el
usuario ya tiene su respuesta.

**`hilo_historico.id` es independiente del id efímero del hilo en memoria.**
El hilo en memoria vive 120 minutos y se pierde en cada redespliegue por
diseño; la conversación persistida tiene que sobrevivir 180 días. El puente
entre los dos es `HiloConversacional.HiloHistorico` (`Guid?`, nulo hasta el
primer turno que se persiste), fijado por el escritor y leído por
`Reanudar`.

### Auto-título, búsqueda, archivar y las operaciones propias

El título de una conversación se deriva de su primera pregunta la primera
vez que se persiste (truncado a 80 caracteres en un límite de palabra, con
elipsis) y nunca se vuelve a tocar solo — renombrarla es explícito y
permanente, y un reemplazo (D9) tampoco lo cambia. La búsqueda usa
`to_tsvector('spanish', pregunta)` con un índice GIN, no un `ILIKE`: con
acentuación y flexión española, `ILIKE` ni usa índice ni entiende que
"designación" y "designaciones" son la misma raíz.

**Archivar** (`hilo_historico.archivada_en`, asistente-rediseno-v3, design.md
D3) es un timestamp nulable que no toca `ultima_actividad` — la retención de
180 días de abajo sigue contando igual — y que `RegistroDeHistorial` limpia
solo al escribir un turno nuevo: una conversación archivada retomada se
desarchiva sola. `GET /historial` sigue listándola, marcada
(`archivada: true`), en vez de escondiéndola en un endpoint aparte.

**Borrar ya no es un `DELETE` inmediato (asistente-rediseno-v3, design.md
D4).** `DELETE /historial/{id}` (una) y `DELETE /historial` (todas, archivadas
incluidas) marcan `borrado_pendiente_desde`/`lote_de_borrado` y devuelven el
lote — la fila sigue existiendo. Toda consulta propia (`IConsultasDeHistorial`)
filtra `borrado_pendiente_desde IS NULL`, así que la conversación desaparece de
inmediato de las cuatro operaciones propias (ver, renombrar, reanudar, y de la
propia lista) para su dueño, sin que el `DELETE` físico haya ocurrido todavía.
`POST /historial/borrados/{lote}/deshacer` limpia esas dos columnas si el lote
es propio y sigue dentro de `Asistente__VentanaDeDeshacerSegundos` (default 15
s); un lote ajeno, desconocido o vencido da el mismo `404` — tres casos
indistinguibles a propósito, mismo criterio que un id que no existe o es de
otro actor en las demás operaciones. Pasada la ventana el borrado es
**lógicamente** definitivo (nadie que lo consulte por los canales propios lo
va a volver a ver) y se vuelve **físicamente** definitivo — sin papelera, sin
recuperación, con cascada sobre sus turnos — dentro del minuto siguiente,
cuando `BarridoDePendientes.BarrerAsync` corre (ver «Retención y purga» más
abajo): la finalidad no depende de que el cliente siga abierto.

### Reanudar: siembra, no revive

`POST /historial/{id}/reanudar` no intenta reactivar el viejo id efímero —en
general no se puede, porque puede llevar meses vencido. En cambio,
`IAlmacenDeHilos.Sembrar(actor, hiloHistorico, turnos)` crea un hilo en
memoria **nuevo**, con la vigencia normal de 120 minutos, ya cargado con los
turnos persistidos vía el mismo `Agregar` que usa cualquier turno en vivo, y
con `HiloHistorico` ya fijado en la conversación persistida. Los turnos
siguientes en ese hilo nuevo extienden la misma conversación en lugar de
abrir una. El seguimiento con anáfora ("¿y el de Pérez?") funciona contra el
contexto reanudado exactamente igual que si la conversación nunca se hubiera
cortado — es la misma mecánica de `HistorialVigente` de siempre.

### «Volver a consultar»: tabla, nunca un segundo redactado

Un turno propio `respondida` ofrece re-ejecutar su SQL guardada, bajo el
alcance **actual** del actor — no el que tenía cuando preguntó. Es
deliberadamente tabla-solamente y no un segundo llamado al modelo: la SQL es
el artefacto durable (es lo único que este feature persiste de la
"respuesta"), el texto redactado no lo es. Reusa `IEjecutorDeConsulta` tal
cual —mismas tres capas de RLS, mismo tope de filas, mismo timeout de
sentencia— así que no hay una segunda ruta de enmascarado que mantener
sincronizada con la primera. Un rechazo del motor (privilegio que se achicó,
esquema que cambió) resuelve como una respuesta amigable y no técnica, nunca
un error crudo — el mismo criterio que ya usa el carril en vivo para
`ConsultaSinPrivilegio`/`ConsultaRechazadaPorElMotor`.

No escribe una fila nueva de `turno_historico` (no es una pregunta nueva) ni
de `registro_operativo`/`registro_analitico` (no hubo modelo): contarla ahí
inflaría las métricas de uso con una acción que no las gastó.

### Acceso de soporte: permiso propio, razón obligatoria, auditoría que no se puede apagar

`asistente.leer_historial_ajeno` sigue el mismo patrón que
`asistente.ver_consulta` — sembrado, y a **ningún** rol, ni siquiera
`sys_admin` — pero resuelve una pregunta distinta: no "¿puedo ver la SQL de
MI pregunta?" sino "¿puedo leer las conversaciones de OTRA persona?". Tener
`asistente.consultar` no alcanza; los dos permisos se comprueban por
separado y ninguno implica al otro.

Los dos endpoints de soporte son `POST`, nunca `GET`, para que la razón
obligatoria viaje en el cuerpo y jamás en una URL —donde terminaría en un
log de acceso, un proxy, o el historial del navegador—. Cada llamada escribe
una fila en `asistente.auditoria_acceso_historial` **antes** de devolver
cualquier dato; si esa escritura falla, no sale ningún dato — al revés de la
disciplina de `IRegistroDelTurno`/`IRegistroDeHistorial`, y a propósito: acá
la garantía es "se audita antes de leer", y tragarse el fallo de esa
escritura la convertiría en "se audita salvo que falle", que es justo el
acceso sin auditar que este capability existe para impedir.

`auditoria_acceso_historial.hilo_historico_id` **no lleva clave foránea**: la
fila tiene que sobrevivir a que el propio dueño borre esa conversación (que
puede, en cualquier momento, con las cuatro operaciones propias de arriba).
Sin FK, esa fila sigue siendo perfectamente legible después del borrado —
quién leyó, a quién, cuándo, por qué — que es exactamente lo que un rastro de
auditoría tiene que garantizar.

La lectura de soporte muestra la SQL **siempre**, sin exigir además
`asistente.ver_consulta`: es un solo gate deliberado, porque quien ya está
confiado con leer el historial entero de otra persona no gana nada de
protección real por un segundo permiso sobre la SQL sola — sólo friction
para el camino de soporte legítimo. Nunca ofrece filas de resultado ni una
acción de re-ejecución: es texto y momentos, nada más, y ningún endpoint del
módulo — ni el propio, ni el de soporte — expone al sujeto si, cuándo o
quién leyó su historial. Es la decisión final del cliente (no una pendiente):
el mismo trade-off que ChatGPT Enterprise Compliance API, Claude Enterprise
audit logs y Microsoft Purview eDiscovery ya asumen — el log de acceso queda
del lado de quien administra, nunca visible para el sujeto.

### Retención y purga

180 días para el historial propio (`Asistente__RetencionDeHistorialDias`),
contados desde `ultima_actividad` de la conversación y no desde su creación
— más largo que los 90 días de los registros anónimos, porque retomar una
conversación de hace meses tiene que seguir funcionando. 365 días para la
auditoría de soporte (`Asistente__RetencionDeAuditoriaDeSoporteDias`), en
una ventana **independiente** de la del historial que describe —
justamente porque tiene que sobrevivirlo. `PurgaDeRegistros` suma estos dos
barridos a los dos que ya tenía; mismo mecanismo, mismo `TimeProvider`, mismo
criterio de loguear y seguir si una vuelta falla. **Las conversaciones
archivadas siguen la misma retención de 180 días** que las demás: archivar no
mueve `ultima_actividad`, así que archivar una conversación no la protege de
la purga ni la expone antes que a cualquier otra.

**El barrido de un minuto, aparte de la purga diaria (asistente-rediseno-v3,
design.md D4).** La finalidad lógica de un borrado ya la da el filtro de
lectura de arriba en cuanto vence `Asistente__VentanaDeDeshacerSegundos`; la
física la da `BarridoDePendientes.BarrerAsync`, corrida por el
`BackgroundService` `BarridoDeBorradosPendientes` cada
`Asistente__PeriodoDeBarridoDeBorradosSegundos` (default 60 s) — scoped, mismo
patrón que `PurgaDeRegistros`, con su propio `TimeProvider` inyectable para
test. `PurgaDeRegistros` corre la misma sentencia como red diaria, para el
despliegue donde el barrido corto no llegó a levantar. Un tick que falla se
loguea y no frena al siguiente — mismo criterio que el resto de la purga.

### TD-012, con una dependencia nueva y documentada

Nada de este feature toca el mecanismo de desvinculación de
`registro_analitico`: sigue sin actor, sin timestamp preciso, sin FK hacia el
operativo, y el historial nunca lo referencia. Lo que cambia es que ahora
existe, en el mismo schema, una tabla que responde a propósito la pregunta
que el analítico se niega a responder — pero atribuida a su dueño, y a un
lector de soporte permisionado y auditado. La garantía de anonimidad de
TD-012 sigue valiendo frente al asistente mismo (que no puede leer ninguna
de las dos tablas) y frente a cualquiera sin acceso al historial; deja de
valer, por diseño, frente a quien tiene el historial — el dueño, o soporte
con permiso, razón y auditoría.

### Quality metrics (`asistente-metricas-de-calidad`)

How users rate answers and where the assistant visibly fails, per model and over time, without ever tying a rating to a person.

- **Where the numbers come from.** Two readers, `ConsultasDeCalidad` (aggregates) and `ConsultasDeProblemasDeCalidad` (the list), read `registro_analitico` joined by id with `retroalimentacion_turno` and nothing else. `ArquitecturaAsistenteTests` allows only those two files (plus the feedback writer) to name the vote table, and fails if either names the operational record, an actor or reader column, the comment column or the vote timestamp (TD-012). The day of a vote is the day of its turn.
- **What the analytic record gained.** `causa` (closed vocabulary of 22 codes, one per failure path), `modelo` (the adapter's `empresa/modelo`, also on turns that never called a model) and `reemplazado` (set when an answered turn is replaced by edit and resend). A model's own declination is not a cause.
- **Policy denials are not the model's fault.** Quota, organization cap, maintenance, revoked access and a concurrent turn are excluded from every rate and returned as a separate count by cause. `resultado_vacio` is a signal, not a failure.
- **Two permissions.** `asistente.administrar` opens the aggregates. `asistente.revisar_calidad`, seeded to no role, opens the anonymous problem list (question text, reason or cause, type, model, day, state), and every successful read of it is audited into `asistente.auditoria_revision_de_calidad` before the response, with its own retention (`RetencionDeAuditoriaDeCalidadDias`, 365).
- **A trend only when it means something.** The trend against the previous period of equal length is omitted when either period has fewer than 20 votes or the previous period falls outside retention.
- **The screen.** Sistema › Calidad (after Modelo, gated by `asistente.administrar`): KPIs with "Respuestas negativas" first, a chart per day (per week for 90) in which days without votes are gaps ("sin valoraciones", never 0%) and the average line counts only days with votes, breakdowns by reason and cause, a per-model table and the problem table (an information notice without `asistente.revisar_calidad`). The tab status dot turns to warning when the 30-day negative rate rises against the previous 30 days, whatever period is selected in the tab. A reason's share is shown as a dash when there are no negative votes.
- **Unclassified failures.** A failing turn (`ServicioDegradado` or `Fallo`) with no recorded cause is shown under `sin_clasificar`, so a path that forgot to record one is visible. `modelosDisponibles` ignores the model filter so the select stays whole.
- **Retention.** `PurgaDeRegistros` also purges `auditoria_revision_de_calidad` (`RetencionDeAuditoriaDeCalidadDias`, 365) and counts it in its log line.
- **Known limitation.** The voting token lives in memory and expires, so coverage is shown next to the negative rate (design D7). Tracked as TD-031 in `docs/quality/tech-debt.md`.

Contract: [api-contracts.md](../api-contracts.md#quality-metrics-asistente-metricas-de-calidad).

## Reglas de negocio (BR-\*)

Ninguna propia. El asistente no decide nada del dominio: expone lo que otros
módulos ya decidieron. Las reglas que lo acotan son de seguridad, no de negocio, y
viven en el manifiesto de privilegios y en las policies RLS.

## Dependencias

- **Hacia adentro**: solo `ArsDocendi.Shared` (cadenas tipadas, permisos, migración
  de módulo). Ningún edge hacia otro módulo: el carril determinista de API, que sí
  agrega edges hacia `Modules.<X>.Contracts`, es de la épica E6.
- **Hacia afuera**: nadie lo consume.
- **Externas**: un proveedor de modelo de lenguaje, detrás de `IProveedorDeModelo`.
  `ProveedorSimulado` (default de todos los ambientes), `ProveedorAnthropic`
  (`Asistente__Proveedor=anthropic`, exige clave), los dos servidores locales
  (`ProveedorOllama`, `ProveedorLocal`) y `ProveedorChat`, que sirve a las cuatro
  empresas en la nube desde la selección guardada (ver «Selección del modelo en
  caliente»). Los SDK (`Anthropic`, `Microsoft.Extensions.AI.OpenAI`) se nombran en
  dos archivos, fijados por un test de arquitectura, así que sumar una empresa es una
  entrada del catálogo y, si no habla OpenAI, un constructor de pedido en
  `ClientesDeChat.cs`.
- **Runtime de embeddings**: un contenedor de CPU por host, `arsdocendi-embeddings`
  (Text Embeddings Inference con `BAAI/bge-m3`), en la red interna y sin puerto
  publicado, detrás de `IGeneradorDeEmbeddings`. Es de lo único que depende el carril
  de ayuda fuera de la base y, si falta, el carril se omite (ver «El carril de ayuda»).
  Nunca corre en el Ollama compartido.
- **Fuentes de datos**: **el asistente no accede a ninguna otra fuente externa**: opera
  sobre la base del propio sistema. El contenido del Centro de ayuda no se lee en
  tiempo de ejecución desde ningún lado: viaja como un snapshot embebido en el
  ensamblado.

## Specs activas

- `openspec/changes/asistente-fundaciones/` — roles, manifiesto, permiso, funciones
  del actor, RLS, cadenas tipadas y módulo base
- `openspec/changes/archive/2026-10-26-asistente-carril-sql/` — este carril
- `openspec/changes/archive/2026-10-26-asistente-evaluacion/` — el eje de capacidad y la exclusión del CI
- `openspec/changes/archive/2026-10-26-asistente-enmascaramiento/` — el manifiesto de sensibilidad y la frontera de salida
- `openspec/changes/archive/2026-10-26-asistente-capa-conversacional/` — el hilo, lo social, la aclaración y el seguimiento
- `openspec/changes/archive/2026-10-26-asistente-presupuesto-degradacion/` — cuota, topes, breaker y los dos registros
- `openspec/changes/archive/2026-10-26-asistente-superficie-api/` — el contrato de respuesta, los endpoints y el catálogo de capacidades
- `openspec/changes/archive/2026-10-26-asistente-frontend/` — la feature, sus dos montajes y la accesibilidad
- `openspec/changes/archive/2026-10-26-asistente-proveedor-anthropic/` — el primer adaptador real del puerto
- `openspec/changes/archive/2026-10-26-asistente-rediseno-conversacion/` — la conversación: reintento con la misma clave, «Dejar de esperar», conversación nueva y que sobrevive al cierre del modal, foco, columnas sensibles marcadas y el aspecto con tokens del tema
- `openspec/changes/archive/2026-10-26-asistente-catalogo-de-intenciones/` — el catálogo cerrado y el vocabulario del trámite (retirado por `asistente-retirar-enrutador-sombra`)
- `openspec/changes/archive/2026-10-26-asistente-enrutador-de-dominio/` — la decisión de carril en modo sombra (retirado)
- `openspec/changes/archive/2026-10-26-asistente-registro-de-la-decision-sombra/` — la decisión al registro operativo y la tabla dorada del corpus (retirado)
- `openspec/changes/archive/2026-10-26-asistente-feedback-export-seguimiento/` — el token de retroalimentación, la exportación CSV y las sugerencias de seguimiento
- `openspec/changes/archive/2026-10-26-asistente-historial-conversaciones/` — el historial propio, reanudar, «volver a consultar» y el acceso de soporte auditado
- `openspec/changes/asistente-centro-de-ayuda/` — el carril de ayuda: puerta léxica, índice vectorial de los artículos del Centro de ayuda, lista de hasta tres, «Ninguno me sirve» y «Más detalle»
- `openspec/changes/archive/2026-10-26-asistente-rediseno-v3/` — un solo montaje, el rail, archivar, borrado diferido con deshacer, editar y reenviar la última pregunta, menciones «@materia»/«#docente» y el fin de las sugerencias fuera de la bienvenida

## Evaluación

La métrica primaria del proyecto es **corrección con abstención**, y se mide con el
evaluador de [`backend/eval/`](../../../backend/eval/README.md).

Está partido en dos por **qué cuesta dinero**, no por qué es «de evaluación»:
`ArsDocendi.Evaluacion.Nucleo` —generador del fixture, dataset, puntuación,
preflight, reporte— está en la solución y tiene tests en el CI;
`ArsDocendi.Evaluacion` —el ejecutable, lo único que instancia un proveedor real—
está **fuera**, con un guard adentro que falla si vuelve a entrar. El CI corre los
tests de la solución sin filtro, y el síntoma de olvidarlo sería una factura, no un
test rojo.

El carril de ayuda tiene su propio eje (`--ayuda`, `--calibrar-ayuda`,
`--detalle-ayuda`), con dataset, sello y línea de base propios; no toca los sellos de los
ejes del carril SQL. Todavía no tiene calibración ni línea de base (ver «El carril de
ayuda» y [`backend/eval/README.md`](../../../backend/eval/README.md#el-eje-de-ayuda-centro-de-ayuda)).

Hoy no se puede correr, pero por la otra mitad: el adaptador real existe
(`ProveedorAnthropic`, `Asistente__Proveedor=anthropic`) y lo que falta es una clave
y presupuesto aprobado. Sigue registrado como TD-008, y la corrida en sí la bloquea
**ARS-67**.

## Decisiones registradas

- **El esquema del prompt se deriva de los privilegios efectivos** — una lista
  embebida en código se desincroniza en silencio y falla en las dos direcciones:
  describe columnas revocadas y omite columnas nuevas.
- **Los `COMMENT ON` viven en el DDL de cada módulo dueño** — mismo criterio con
  que las policies RLS viven en el de `designaciones`.
- **Similitud léxica y no embeddings** — con decenas de ejemplos, un vector store
  es un servicio, un modelo y una llamada de red más por turno para elegir entre
  pocas opciones. Vale para el selector de ejemplos del carril SQL; el carril de
  ayuda, con 32 artículos que sí se buscan por significado, usa embeddings
  (ver «El carril de ayuda»).
- **La fecha de referencia es un parámetro del turno** — hace el eval determinista
  y permite prohibir el reloj entero en el validador sin romper ningún caso.
- **El límite pide una fila de más** — sin la fila sonda, «devolvió N» y «se
  recortó» son indistinguibles y la redacción afirma totales falsos.
- **El actor va transaction-local** — uno de sesión sobreviviría al pool y un turno
  heredaría el actor del anterior, respondiendo con el alcance equivocado sin
  tirar error.
- **El carril es un servicio y no un endpoint** — construir el contrato antes de
  tener los cuatro estados y el hilo conversacional obligaría a inventarlo dos
  veces.
- **Las menciones se buscan con el rol básico, nunca con la conexión dueña** —
  el mismo motivo que el resto del módulo: si el filtro de alcance viviera en
  C#, alguien podría olvidarlo sin que nada avise (design.md D10 de
  asistente-rediseno-v3).
- **El id de una mención viaja al navegador pero nunca al modelo** — un
  identificador estable y pseudónimo de una persona es exactamente el canal que
  TD-022 y la clasificación `identificador` quieren cerrado; el marcador `$refN`
  es la frontera (design.md D11).
- **Los datos ganan en la puerta de ayuda** — con un piso que no separa lo
  respondible de lo ajeno al corpus, la puerta léxica es la única barrera entre una
  pregunta de datos y una lista de artículos; ante la duda gana el carril SQL, que se
  abstiene si hace falta (asistente-centro-de-ayuda, D7).
- **Piso bajo y lista de tres, no un umbral que separa** — el spike no encontró ningún
  corte coseno que separe respondibles de fuera de corpus con bge-m3; la lista, el
  texto literal y «Ninguno me sirve» cargan con esa incertidumbre (D7).
- **Los embeddings no se cargan en el Ollama compartido** — un modelo más en un
  servicio de un solo slot descargaría el de chat; corren en CPU en su propio
  contenedor (D2).
- **Sin bandera para el carril de ayuda ni para «Más detalle»** — la disponibilidad
  sale de lo que hay (runtime, índice, calibración), no de una opción de despliegue.
- **Manifiesto de sensibilidad sin cambios** — la búsqueda de menciones sólo lee
  columnas ya `publica`; devolver el `id` al dueño de la sesión es una pregunta
  distinta de la que ese manifiesto gobierna (design.md D10, tarea 7.7).
