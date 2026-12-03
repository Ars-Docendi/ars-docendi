# Modules.Asistente

Módulo del **asistente conversacional**: responde preguntas en lenguaje natural
sobre datos que ya viven en la base del sistema, en modo solo lectura.

Definición funcional y arquitectura objetivo en
[docs/product/designs/asistente-conversacional-definicion.md](../../../docs/product/designs/asistente-conversacional-definicion.md).
Change de planning: `openspec/changes/asistente-fundaciones/`.

## Estado

**El asistente responde de punta a punta.** Una pregunta en español entra por
`POST /api/asistente/consultas`, se reescribe contra el hilo, se traduce a una
consulta, se valida, se ejecuta acotada al actor, se enmascara y se redacta. Hay
superficie de usuario en `frontend/src/features/asistente/`.

De las cinco épicas que esta tabla listaba como pendientes, cuatro están
construidas y una sigue abierta de verdad:

| Qué                                                          | Épica | Estado        |
| ------------------------------------------------------------ | ----- | ------------- |
| Enmascaramiento de columnas sensibles                        | E4    | Construida    |
| Hilo conversacional, reescritor y detector de ambigüedad     | E5    | Construida    |
| Carril determinista de API vía `Modules.<X>.Contracts`       | E6    | **Pendiente** |
| `POST /api/asistente/consultas` y contrato de cuatro estados | E7    | Construida    |
| Cuota por actor, circuit breaker y registros                 | E8    | Construida    |

**E6 es la que falta, y no es un detalle de redacción.** `Modules.Asistente.Contracts`
sólo publica lo que el Host lee del módulo (`IConsultasDeAuditoriaDeAdministracion` e
`IConsultaDeMantenimiento`), nada del carril determinista: el enrutador de dominio que
corría en modo sombra se retiró (`asistente-retirar-enrutador-sombra`) porque nunca
cambió una respuesta, y cada turno sigue por el carril SQL.

No hay carpeta `Domain/`, a diferencia de los otros módulos: el asistente no
tiene entidades propias — lee las de otros schemas y orquesta. Si algún día
aparece un agregado que le pertenezca, se crea entonces.

## La capa conversacional

Va encima del carril, no adentro. `CarrilSql.ResponderAsync` ya recibía una pregunta
autocontenida; la capa es quien la calcula.

```
CapaConversacional.ResponderAsync(actor, hilo, mensaje)
  │
  ├─ IAlmacenDeHilos        ──► hilo en memoria, TTL 2 h, atado al actor
  │                             guarda PREGUNTAS y la CONSULTA que respondió,
  │                             nunca filas
  │
  ├─ EnrutadorSocial        ──► CARRIL SIN DATOS · 0 tokens
  │                             se SALTEA si hay aclaración pendiente
  │
  ├─ ReconocedorDeAclaracion──► etiqueta → token distintivo → ordinal · 0 tokens
  │
  ├─ DetectorDeCambioDeTema ──► al marcarlo, SUELTA el segmento
  │                             (el reescritor queda sin historial que arrastrar)
  │
  ├─ ReescritorDePreguntas  ──► única llamada al modelo de la capa; solo con historial
  │
  ├─ DetectorDeAmbiguedad   ──► necesita_aclaracion · 0 tokens · un SELECT, no el modelo
  │
  └─ CARRIL SQL (abajo)
```

**El pivote se fuerza.** Al detectar cambio de tema no se le pide al modelo que
ignore el historial: se suelta el segmento y el reescritor no recibe ninguno. Por
eso el test del pivote no mira la salida del modelo, mira qué se le mandó.

**«¿y en Sistemas?» no es un pivote**, aunque nombre una entidad que no está activa.
Lo salva la guarda del marcador anafórico, que va antes que la de entidad.

**El detector de ambigüedad no se extiende a la vaguedad.** Dispara solo ante una
colisión verificada por consulta. Preguntar tiene un costo medido: las aclaraciones
de calidad baja son peores que no preguntar.

## El carril SQL

Dos llamadas al modelo por turno y ocho piezas deterministas alrededor. La
asimetría es deliberada: cada pieza determinista que se agrega al medio es una
pieza que no puede alucinar.

```
CarrilSql.ResponderAsync(actor, mensaje, preguntaInterpretada)
  │
  ├─ IPerfilDelActor        ──► alcance global · acceso a datos personales
  │                             (valida el actor: un oid de Azure falla acá)
  │
  ├─ GeneradorDeSql         ──► LLAMADA 1 · temperatura 0 · prefijo cacheado
  │    ├─ IProveedorDeEsquema  prefijo estable, derivado de los GRANT efectivos
  │    ├─ ISelectorDeEjemplos  ejemplos por similitud léxica, en el prompt de usuario
  │    └─ IFechaDeReferencia   «hoy» como parámetro, nunca now()
  │
  ├─ ValidadorDeSql         ──► rechazo → no contestable, SIN reintento ciego
  │
  ├─ IEjecutorDeConsulta    ──► transacción nueva READ ONLY, actor transaction-local,
  │                             LIMIT tope+1, fila sonda descartada
  │                             clasifica cada columna por (OID, attnum) del motor
  │                             42501 del motor → abstención, nunca error crudo
  │
  ├─ PoliticaDeAbstencion   ──► vacío + actor global → un reintento de generación
  │                             vacío + actor acotado → respuesta SIN segunda llamada
  │
  ├─ Enmascarador           ──► FRONTERA DE SALIDA · lo que va al modelo va tapado,
  │                             lo real sigue viaje al llamador
  │
  └─ RedactorDeRespuesta    ──► LLAMADA 2 · temperatura 0,3 · sin caché
```

### Las menciones «@materia» / «#docente» (design.md D10/D11 de asistente-rediseno-v3)

`IBuscadorDeMenciones` (`Infrastructure/BuscadorDeMenciones.cs`) corre con la
misma `AperturaDeLectura`/`PreambuloDelActor` que todo lo demás — rol básico,
transacción `READ ONLY`, actor fijado — y nunca con la conexión dueña ni con un
filtro de C# como única guardia: el alcance de materias lo decide
`identity.asistente_materias_visibles()`, el de docentes la RLS de
`designaciones.designaciones`. `GET /menciones` lo expone; `POST /consultas`
revalida cada referencia del pedido con el mismo puerto **antes del candado**.

El id de la entidad **nunca llega al modelo**. `MarcadoresDeReferencias.Asignar`
numera un `$refN` por mención, continuando donde quedó el segmento;
`GeneradorDeSql.ArmarMensaje` describe la entidad por nombre en un bloque
«Menciones» que va DESPUÉS del prefijo cacheado (no lo toca); `ValidadorDeSql`
tokeniza `$refN` como su propia clase y rechaza un marcador no declarado o uno
declarado y sin usar; `ReescritorDeMarcadores`/`EjecutorDeConsulta` reescriben
cada `$refN` a `@refN` y lo ligan como parámetro `uuid`. Los bindings se
persisten en `asistente.turno_historico.referencias` para que «Volver a
consultar» y «Reanudar» los vuelvan a ligar, revalidados contra el alcance
actual. Ninguna columna que la búsqueda toca está clasificada `sensible-*` en
el manifiesto (siguen abajo) — no hizo falta tocarlo. Detalle completo, con la
revisión del manifiesto, en `docs/architecture/domains/asistente.md`.

### Las plantillas de rechazo (`asistente-rechazos-dinamicos`)

En la rama `!generacion.EsContestable || generacion.Sql is null` de
`CarrilSql.ResolverAsync`, el texto ya no es un único genérico: se renderiza con
`Application/Abstencion/PlantillasDeRechazo.cs`, una plantilla por motivo con
escalación por conversación.

```
generacion.Motivo ?? NoCubierto      ← MotivosDeRechazo.Interpretar (conjunto cerrado de 4)
  │
  ├─ TerminoDelRechazo.Validar(generacion.TerminoCandidato, mensaje)
  │     span verbatim de `mensaje` (nunca la pregunta reescrita), límite de
  │     palabra, 2-40 caracteres, ≤ 4 palabras, sin guillemets/saltos de línea,
  │     no sólo demostrativos/palabras vacías → término o null
  │
  ├─ EtiquetasDeAreas.Nombrar(capacidades.Cubre)
  │     MISMO catálogo que responde «¿qué podés hacer?»; catch → sin áreas,
  │     LogWarning, el turno no se rompe
  │
  └─ PlantillasDeRechazo.Texto(motivo, termino, areas, rechazosPrevios)
        variante = rechazosPrevios == 0 ? 1 : 2 + (rechazosPrevios - 1) % 2
```

`MotivoDeRechazo` es `internal enum { FueraDeTema, OtroSistema, MuyGeneral,
NoCubierto }`; un valor fuera del conjunto, ausente, o una generación
ininteligible/cortada por el techo de tokens resuelven `NoCubierto`. La primera
variante de `no_cubierto` sin término es, byte a byte,
`PoliticaDeAbstencion.TextoNoContestable`: una respuesta sin `motivo` o una
generación cortada resuelven exactamente el texto de siempre.

`HiloConversacional.RechazosPrevios()` cuenta turnos `NoContestable` de **toda**
la conversación, no del segmento vigente; `CapaConversacional` lo pasa a
`CarrilSql.ResponderAsync` y anota `resultado.Estado` en cada turno agregado.
`HistorialController.Reanudar` siembra el `Estado` de cada fila persistida, así
que el conteo sobrevive a reanudar. `CierreDelTurno.TextoDelRechazo` mantiene su
precedencia: una referencia sin resolver sigue pisando la plantilla.

El motivo declarado viaja a `asistente.registro_operativo.motivo_rechazo`
(nulo en cualquier otro turno); el término nunca se registra ni se persiste.

### La frontera de salida

Los `GRANT` deciden quién puede **leer** qué. El enmascarador decide qué **sale
hacia un tercero**, que es otra pregunta: un actor puede tener todo el derecho a
ver un teléfono en pantalla y no haber ninguna razón para que llegue al proveedor.

`database/asistente/manifiesto-sensibilidad.json` clasifica cada columna legible en
`publica`, `sensible-valor` (al modelo va `«documento 1»`, el valor real va al
llamador) o `sensible-texto` (se suprime la columna entera, nombre incluido).

La columna se identifica por el par `(OID de tabla, número de atributo)` que emite
el motor, **no por su nombre en el resultado**: ese nombre es el alias que eligió la
consulta generada, y un `SELECT p.documento AS codigo` lo dejaría pasar entero.

El marcador es un contador por orden de aparición, no un hash del valor: un hash de
un documento se invierte por fuerza bruta en segundos.

**Excepción, opt-in: `Asistente__RedaccionSinEnmascarar`.** Con la opción en `true`,
y proveedor en hardware propio (`local`, o `ollama`: la GPU del Departamento), el
prompt de redacción lleva el valor real de las columnas `sensible-valor` en vez del
marcador. Si falta cualquiera de las dos condiciones se sigue enmascarando, el proceso arranca igual y
el arranque registra una advertencia; el arranque también registra una línea que
dice cuál de los dos modos corre. Las columnas `sensible-texto` se suprimen siempre,
y quién puede leer datos personales no cambia: lo decide el rol de PostgreSQL.

**La exposición que el operador acepta al prenderla**: los valores entran en la
caché KV y en el camino de las solicitudes del servidor del modelo. Por eso el
servidor tiene que correr en hardware del Departamento y, con llama-server, con
`--cache-ram 0` (llama.cpp#27148). El código no puede comprobar que
`UrlDelProveedorLocal` apunte a una máquina propia: es una precondición del
operador. No es una mejora de rendimiento (ver
[modelo-local.md §6](../../../docs/architecture/modelo-local.md)).

**Es asimétrico**: la pregunta cruda del usuario viaja al proveedor a través de la
generación. Protege el camino de vuelta, no el de ida.

El caso que el par no cubre —una expresión sobre una columna personal— está en
TD-009.

### Cómo se agrega un ejemplo al catálogo

`Recursos/ejemplos-sql.json`, embebido como recurso del assembly. Cada entrada
lleva `pregunta`, `sql` y `categoria`.

Tres cosas se verifican solas al agregarlo:

- la consulta **ejecuta** contra el esquema vigente (`CarrilSqlTests`);
- la consulta **pasa el validador** (`SelectorDeEjemplosTests`) — un ejemplo que el
  propio validador rechazaría le estaría enseñando al modelo a escribir consultas
  que después se van a rechazar;
- la huella del catálogo cambia, y con ella el sellado de los reportes de
  evaluación.

Y dos que «ejecuta» no ve (`EjemplosEjecutablesTests`), porque un ejemplo puede
correr sin error y enseñar algo equivocado:

- no lee el texto histórico `dedicacion` / `dedicacion_solicitada`: la forma vigente
  es `dedicacion_id` contra `designaciones.dedicaciones`;
- el literal con que filtra un catálogo cerrado **existe** en ese catálogo — un
  `count(*)` sobre un valor inexistente devuelve cero y parece un dato.

**Los ejemplos de materias comparan el nombre con `=`, y es a propósito**, aunque la
regla 8 del prompt pida `public.unaccent(col) ILIKE public.unaccent('%…%')`. Se
probó pasarlos a esa forma y, contra Qwen3-8B, «docentes de Bases de Datos» dejó de
resolverse por la materia y pasó a buscar la habilidad: el modelo copia la forma
del ejemplo más simple que nombra esas palabras. Antes de cambiarlos, medirlo con
el evaluador.

**Agregar ejemplos tampoco es gratis.** El selector elige por parecido de palabras,
así que un ejemplo nuevo cambia lo que reciben muchas otras preguntas: con ocho
ejemplos más cambió la selección de 22 de los 34 ítems de capacidad y se perdieron
tres aciertos. Con `EjemplosEnElPrefijo` —todos van siempre— los mismos ocho
sumaron dos aciertos en capacidad y costaron uno en diálogo. Todo ejemplo nuevo se
mide antes de quedar; los números están en
[modelo-local.md §8](../../../docs/architecture/modelo-local.md).

**Invariante que hay que sostener a mano**: el catálogo y el dataset de capacidad
son disjuntos. Si se solapan, la métrica mide cuán bien el sistema reproduce
ejemplos que ya vio — y como el catálogo de capacidades deriva sus sugerencias de
acá, el asistente estaría proponiendo las preguntas con las que se lo evalúa.

### Cómo se agrega un término al glosario

`Recursos/glosario.json`, embebido como recurso del assembly. Cada término lleva
`termino`, `sinonimos`, `explicacion` y al menos una `referencias`: una columna
`schema.tabla.columna` con los valores que le corresponden.

Se verifican solas (`CatalogoDeGlosarioTests`, `GlosarioInstitucionalTests` y
`RenderizadoDelGlosarioTests`):

- el archivo es válido: campos obligatorios, términos únicos sin contar mayúsculas ni
  acentos, y un mensaje que nombra el término cuando algo falla;
- cada columna **existe** en la base migrada, es legible con el rol básico y no es
  `sensible-texto`;
- cada valor **existe** donde se lo declara: en el `CHECK` de la columna o, si no hay
  `CHECK`, en el catálogo contra el que dice verificarse;
- toda columna con nombre propio que cite la explicación existe;
- el bloque se renderiza byte a byte igual entre llamadas y entre los dos roles, en el
  orden del archivo.

**Un valor que no se puede verificar no puede estar en el archivo.** Si una migración
mueve un estado fuera de su `CHECK`, el test falla nombrando el término: ese fallo es
el punto.

**Un sinónimo necesita fuente**: la interfaz, una PR o un comentario de columna. Un
sinónimo supuesto es una apuesta sobre cómo habla el Departamento, y puede llevar al
modelo hacia la columna equivocada.

**Todo término nuevo se mide antes de quedar.** El glosario entero, con 24 términos
revisados, empeoró dos ejes; un término más cambia lo que reciben muchas preguntas.

**Invariante que hay que sostener a mano**: el glosario y los datasets de evaluación
son disjuntos. Un término no se agrega en respuesta a un ítem que falla: la métrica
pasaría a medir cuánto del dataset se copió.

**De dónde salió el vocabulario.** Se armó del repositorio, de las PRs #27, #32 y #38
y de la rama `feature/reserva-aulas`. **No se validó con el Departamento** (ARS-65 sigue
abierta) y no se derivó de los datasets de evaluación.

### Cuándo se recalcula el prefijo

**Al reiniciar el proceso, y solo entonces.** El prefijo se construye la primera
vez que alguien lo pide, se cachea por rol y no se invalida por su cuenta.

Es deliberado. Un prefijo que se invalidara solo podría cambiar entre dos turnos
consecutivos —lo que RNF-14 prohíbe— y cada invalidación pagaría escritura de
caché a 1,25× en vez de lectura a 0,1× sobre el bloque más grande del prompt.

Consecuencia operativa: **una migración que cambie el esquema exige reiniciar**.
El despliegue ya lo hace. Y el hash del prefijo va sellado en cada reporte de
evaluación, así que una corrida contra un esquema viejo queda registrada como tal.

Los dos roles tienen prefijos distintos, con huellas distintas: el prefijo se
deriva de los privilegios **efectivos** de cada conexión, no de una lista en el
código.

### Los valores de los catálogos cerrados

El prefijo lleva, además del esquema, **los valores que existen** para un puñado
de columnas de catálogo (`LectorDeValoresDeCatalogo`). No es cosmética: sin eso,
un literal que el modelo arma con las palabras del usuario es una adivinanza.

El caso que lo motivó: alguien preguntó por «ingeniería informática», el modelo
copió esas palabras al `WHERE`, y la carrera se llama «Ingeniería **en**
Informática». Cero filas con SQL válido — indistinguible de un dato que no
existe, y ni el motor ni el validador pueden notarlo.

Tres decisiones que conviene no deshacer sin leer:

- **La lista de columnas se declara, no se detecta.** «Enumerar las tablas
  chicas» funciona hoy y es una fuga mañana: el vocabulario viaja entero al
  proveedor del modelo, y la tabla de ocho filas puede tener apellidos el mes que
  viene. Hay un test que falla si alguien agrega una tabla fuera de las
  admitidas.
- **Una columna que pasa el tope se omite entera, no se recorta.** El prompt
  afirma que los valores listados son _todos_; con una lista recortada esa
  afirmación es falsa, y un valor que quedó afuera pasa a no existir para el
  modelo — que se abstendría con total convicción.
- **`identity.materias` queda afuera**, aunque sea lo que más se nombra en las
  preguntas. No es un catálogo cerrado. Para ésas está la regla 8 del prompt:
  comparar con `ILIKE` sobre la palabra distintiva en vez de con `=`.

## Endpoints (superficie HTTP)

- `GET /api/asistente/ping` — smoke test, `[AllowAnonymous]`. No toca la base ni
  ningún servicio externo: tiene que poder distinguir «el módulo está cargado» de
  «la base responde».
- `POST /api/asistente/consultas` — un turno. Ver «El contrato de respuesta».
- `GET /api/asistente/menciones` — busca materias o docentes dentro del alcance
  del actor, para el popover «@materia»/«#docente». Ver «Las menciones» abajo.
- `GET /api/asistente/capacidades` — ver «El catálogo de capacidades».
- `POST /api/asistente/retroalimentacion` — califica un turno `respondida` (thumbs
  - cero o más razones de un set cerrado de cuatro + un comentario libre acotado).
    Ver «La retroalimentación».
- `GET /api/asistente/historial` — lista (y busca en) las conversaciones propias
  que no están pendientes de borrado, archivadas incluidas y marcadas.
- `GET /api/asistente/historial/{id}` — el detalle de una conversación propia.
- `PATCH /api/asistente/historial/{id}` — la renombra.
- `POST /api/asistente/historial/{id}/archivar` — la archiva. `204`, `404` para ajena/inexistente.
- `POST /api/asistente/historial/{id}/desarchivar` — la desarchiva. Mismo contrato.
- `DELETE /api/asistente/historial/{id}` — la marca pendiente de borrado y devuelve
  `200 { "loteDeBorrado": "<uuid>" }`. Ver «El historial: borrado diferido» más abajo.
- `DELETE /api/asistente/historial` — marca TODAS las conversaciones propias
  (archivadas incluidas) pendientes de borrado, con un lote nuevo; mismo `200`.
- `POST /api/asistente/historial/borrados/{lote}/deshacer` — deshace un lote propio
  dentro de su ventana. `204`, `404` si no existe, no es propio o venció.
- `POST /api/asistente/historial/{id}/reanudar` — siembra un hilo efímero nuevo con
  los turnos persistidos.
- `POST /api/asistente/historial/turnos/{id}/reejecutar` — «volver a consultar»
  un turno propio ya respondido, sin llamar al modelo.
- `POST /api/asistente/soporte/historial/{actorId}/listar` — `asistente.leer_historial_ajeno`,
  razón obligatoria en el cuerpo, audita antes de listar el historial de otro actor.
- `POST /api/asistente/soporte/historial/{actorId}/{id}/leer` — idem, para una
  conversación puntual.
- `PATCH /api/asistente/administracion/mantenimiento` — prende/apaga el kill switch.
  Razón obligatoria para prenderlo. Audita antes de responder.
- `GET /api/asistente/administracion/modelo` — modelo en uso, origen (servidor o pantalla),
  servidores locales configurados (identificadores, nunca URL) y catálogo por empresa con el
  estado de la clave (pista o faltante). Nunca la clave.
- `POST /api/asistente/administracion/modelo/prueba` — una llamada mínima real a una empresa y
  modelo (con una clave nueva opcional); devuelve la latencia o uno de `clave-invalida`,
  `inalcanzable`, `sin-credito`, `modelo-inexistente`, `saturado`. No persiste nada y no pasa por
  el breaker del modelo. Una prueba fallida es `200` con `{ exito: false, codigo }`.
- `PUT /api/asistente/administracion/modelo` — re-prueba en el servidor, guarda la clave si
  viene, fija la selección y vacía la caché de consultas generadas. Audita antes de responder.
- `DELETE /api/asistente/administracion/modelo` — vuelve a la configuración del servidor
  (`204`; sin selección guardada no hace nada y no audita).
- `POST /api/asistente/administracion/credenciales/{empresa}/reemplazo` — valida la clave nueva
  con el proveedor y sólo entonces reemplaza la guardada. Sin `Asistente__ClaveMaestra`, guardar
  una clave responde `503` `clave-maestra-no-disponible`; los servidores locales siguen
  seleccionables. Si la prueba del servidor falla, `PUT` y reemplazo responden `422` con el
  `codigo` y no cambian nada; un pedido inválido es `400` con `codigo`.
- `POST /api/asistente/administracion/precios` — carga un precio (US$ por millón de tokens) como
  versión nueva de un modelo del catálogo. `GET .../modelo` trae el precio vigente de cada
  modelo en `precios`. Las cinco acciones de auditoría de esta superficie son
  `modelo.seleccionar`, `modelo.restablecer`, `credencial.crear`, `credencial.reemplazar` y
  `precio.cargar` (las de clave registran sólo empresa y pista).
- `GET /api/asistente/administracion/uso` — panel de uso por usuario, por rol y
  organizacional. Ver «Administración de uso» más abajo.
- `GET /api/asistente/administracion/calidad?periodo=7|30|90&modelo=` — métricas de calidad
  agregadas (`asistente-metricas-de-calidad`), exige `asistente.administrar`. Tasa negativa,
  motivos, fallos por causa, cobertura de voto, tabla por modelo, serie por día (por semana a
  90 días) que cubre todo el período, con los días sin votos como huecos (tasa `null`, nunca 0)
  y tendencia contra el período anterior, omitida con menos de 20 votos en cualquiera
  de los dos. Los turnos denegados por política quedan fuera de toda tasa y se devuelven
  aparte. El día de un voto es el de su turno.
- `GET /api/asistente/administracion/calidad/problemas?periodo=&modelo=&tipo=&pagina=` — la
  lista anónima de respuestas con problemas (pregunta, motivo o causa, tipo, modelo, día,
  estado), exige `asistente.revisar_calidad` (sembrado a ningún rol; tener sólo
  `asistente.administrar` da `403`). Cada lectura exitosa escribe una fila en
  `asistente.auditoria_revision_de_calidad` antes de responder; una rechazada no escribe nada.
  Ni ésta ni la anterior devuelven el comentario ni la hora de un voto, ni a ningún actor.
- `PUT /api/asistente/administracion/presupuestos/roles/{rol}` — edita el cupo diario
  default de un rol.
- `PUT /api/asistente/administracion/presupuestos/usuarios/{actorId}` — edita el
  override de cupo diario de un actor puntual.
- `PUT /api/asistente/administracion/tope-organizacional` — edita el tope de gasto
  mensual de la organización.

Los siete primeros nuevos exigen `asistente.consultar`, igual que el turno; los dos de
soporte exigen `asistente.leer_historial_ajeno` — un permiso propio, sembrado a ningún
rol, que NO se deriva de tener admisión al asistente. Los cinco de administración
exigen `asistente.administrar` — sembrado directamente a `sys_admin`, distinto de
los dos anteriores. Ver «El historial de conversaciones y el acceso de soporte» y
«Administración de uso» más abajo.

### El contrato de respuesta

`opciones` bloquea el turno esperando una elección, y sólo existe cuando `estado =
necesita_aclaracion`. No hay un campo equivalente para después de una respuesta o un
rechazo: el asistente ya no sugiere próximos pasos fuera de la bienvenida (ARS-149,
design.md D12 de asistente-rediseno-v3) — el catálogo de `/capacidades` sigue siendo
la única fuente de ejemplos clicables, y vive ahí, no en el turno.

`estado` viaja con etiquetas propias del contrato (`respondida`, `no_contestable`,
`necesita_aclaracion`, `servicio_degradado`) y no con el nombre del enum: renombrarlo
adentro no puede romper a los clientes en silencio.

`metricas.categoria` es más fina que `estado`. Una generación cortada por el techo de
tokens llega como `no_contestable` con el mismo texto que una abstención, pero con
`categoria = truncado_en_generacion`: el registro operativo guarda el estado y ve una
abstención más; el analítico guarda la categoría y las distingue. Es lo que le permite
al evaluador no acreditar como abstención correcta un turno en que el modelo no
decidió nada.

`sql` solo viaja con `asistente.ver_consulta`, y el chequeo está donde se arma la
respuesta —no en el controller—, para que cualquier camino nuevo lo herede.

`claveDeRetroalimentacion` viaja solo cuando `estado = respondida`: es la propia id
del turno en `registro_analitico`, generada por la aplicación y no por el `DEFAULT`
de la columna, para que sea el mismo valor que el escritor del registro usa después.
Ver «La retroalimentación».

`conversacion` es `hilo_historico.id` en el que este turno quedó registrado (design.md
D13 de asistente-rediseno-v3), nulo si la escritura del historial falló o el turno
terminó en `Fallo`. El rail lo usa para resaltar la fila activa y titular el
encabezado; nunca viaja junto a `claveDeRetroalimentacion` ni al registro analítico.

### Editar y reenviar la última pregunta (design.md D9 de asistente-rediseno-v3)

`ConsultaDelAsistente.Reemplaza` manda el identificador del turno que este turno
reemplaza: la propia `Idempotency-Key` de un turno vivo, o el `turno_historico.id` de
uno restaurado por «Reanudar». Ausente en un turno nuevo cualquiera. Se honra **solo**
si nombra el último turno vigente del hilo del actor — si no, `409 Conflict` y **nada
cambia**: ni el hilo, ni el historial, ni el cupo, así que un reintento con un
objetivo válido es seguro. Sobre éxito, la nueva pregunta se resuelve contra la misma
foto de contexto que tenía la reemplazada (segmento y aclaración pendiente
snapshoteados antes de ese turno), pisa el turno viejo en el hilo efímero, revoca su
`claveDeRetroalimentacion` (que pasa a rechazarse como un token desconocido) y
reemplaza su fila de `turno_historico` en una sola transacción — el historial conserva
sólo la versión final, sin contador de versiones. El título de la conversación
**no cambia** por un reemplazo. Para el cupo, la idempotencia y la exclusión de turno
concurrente, un reemplazo es un turno como cualquier otro: se cobra una sola vez.

### La retroalimentación

Thumbs + cero o más razones (de cuatro: datos incorrectos, no entendió la pregunta,
faltan datos, otro, sin repetidas) + un comentario libre opcional (hasta 500
caracteres, recortado, vacío después de recortar se guarda como ausente), ligado
solo a `claveDeRetroalimentacion` — nunca al actor. El motivo retirado `lento`
(asistente-rediseno-v3, design.md D7, PO-changed 2026-09-26) se removió del todo:
nada shippeó a producción con esa razón, así que no hay ninguna fila que preservar;
se rechaza con `400` igual que cualquier otro valor desconocido. El comentario nunca
se loguea, nunca viaja al proveedor del modelo y no tiene superficie de lectura en
ninguna pantalla — ver la adenda de TD-012 en `docs/quality/tech-debt.md`.

**Autorización por posesión del token, no por identidad.** El analítico no tiene
columna de actor a propósito (TD-012), así que «solo el autor califica» no se puede
verificar comparando actores. El token es un UUID aleatorio devuelto una sola vez;
una vigencia de 120 minutos en memoria —`Asistente__VigenciaDeRetroalimentacionMinutos`,
mismo criterio que `IIdempotencia`— lo vence; y el endpoint sigue exigiendo
`asistente.consultar`. Un token vencido y uno inventado responden el mismo `404`.

Es un upsert: `INSERT ... ON CONFLICT (analitico_id) DO UPDATE`, una fila por turno,
sin historial de votos previos.

**El logging no reabre el cruce un piso más arriba.** El evento del turno nombra al
actor y nunca el token de retroalimentación; el evento de este endpoint nombra el
token y nunca al actor.

### La idempotencia

En memoria, acotada por **(actor, clave)** y con expiración corta. La clave sola
alcanzaría para el doble clic y sería un canal de fuga: dos usuarios que manden la misma
—cosa que pasa, los clientes generan claves y nada garantiza que no colisionen—
compartirían respuesta, y el segundo recibiría datos calculados con el alcance del
primero.

No se reusa ni se copia `designaciones.idempotencia_comandos`: guarda el `response_body`
completo, que es exactamente lo que este módulo decidió no persistir.

### El historial: archivar y borrado diferido

(asistente-rediseno-v3, design.md D3/D4 de asistente-historial-conversaciones).

**Archivar** es un timestamp nulable (`hilo_historico.archivada_en`) que no toca
`ultima_actividad`: la retención de 180 días sigue contando igual. `RegistroDeHistorial`
lo limpia solo al escribir un turno nuevo — una conversación archivada retomada se
desarchiva sola.

**Borrar es diferido.** `DELETE` marca `borrado_pendiente_desde`/`lote_de_borrado` y
devuelve el lote; no ejecuta ningún `DELETE` de SQL. Toda consulta propia
(`IConsultasDeHistorial`) filtra `borrado_pendiente_desde IS NULL`, así que una
conversación pendiente desaparece de inmediato para su dueño, aunque siga existiendo en
la fila. `POST .../borrados/{lote}/deshacer` limpia esas dos columnas si el lote es
propio y `borrado_pendiente_desde` es más reciente que
`Asistente__VentanaDeDeshacerSegundos` (default 15 = los 10 s que la interfaz muestra
«Deshacer» + 5 s de margen de red); vencida, ajena o desconocida responden el mismo
`404`.

**La finalidad física, no depende del cliente.** `BarridoDeBorradosPendientes`
(`BackgroundService`, mismo patrón que `ServicioDePurga`) corre cada
`Asistente__PeriodoDeBarridoDeBorradosSegundos` (default 60) y ejecuta el `DELETE` real
de lo que superó la ventana — la cascada se lleva los turnos. `PurgaDeRegistros` corre
la misma sentencia como red diaria, para el despliegue donde ese servicio no llegó a
correr.

**Soporte ve un poco más que el dueño.** `IConsultasDeAuditoriaDeSoporte` no filtra
`borrado_pendiente_desde IS NULL` sino `IS NULL OR > ahora - la misma ventana`: una
conversación pendiente sigue visible, marcada, hasta que la ventana cierra — después,
invisible ahí también.

### El catálogo de capacidades

Scoped, con la caché singleton al lado. Los alcances no son intercambiables: el catálogo
depende de `IPerfilDelActor`, que resuelve al actor del turno, y un catálogo singleton
capturaría el perfil del primer actor que consultara. El contenedor rechaza esa
registración al arrancar, y hace bien.

Lo que sí sobrevive al request es el resultado de leer el catálogo de PostgreSQL, y eso
vive en `CacheDeCapacidades`, indexado por **rol**: hay exactamente dos variantes y los
`GRANT` no cambian en runtime.

`Presentacion` queda **fuera** de esa caché, como el alcance: es del actor y no del rol de
lectura, así que cachearla le devolvería a todos la del primero.

Las áreas, los ejemplos y la presentación de **comisiones** tampoco se cachean por rol:
los dos roles de lectura tienen el `GRANT`, pero el catálogo solo las ofrece a quien tiene
`comisiones.ver` vivo (`PerfilDelActor.VeComisiones`). Los ejemplos de comisiones
(los que `DetectorDeDominios` ubica en ese dominio) se eligen aparte y se suman al final
de la lista, sin pasar del máximo.

Las áreas, los ejemplos y la presentación de **aulas** siguen el mismo criterio con los
permisos vivos `aulas.aprobar` (`VeSolicitudesDeAula`: todas las solicitudes) y
`aulas.solicitar` (`VeSolicitudesPropias`: «tus solicitudes»); nadie más las ve anunciadas.

### Portal para el jefe de cátedra

Desde 2026-11-07 el rol `jefe_catedra` tiene `portal.ver_trayectoria_ajena` y `portal.proyectos`
(sin `descripcion`) es legible. El alcance no cambió: el perfil propio y el de los docentes con
designación vigente en sus materias. El asistente encuentra a quien escribió «Cálculo»; **no sabe
qué requisitos tiene una materia**, y la cobertura (`CoberturaDelPortal`, que ahora declara también
`proyectos`) dice cuántos cargaron el dato. El denominador de esa frase es el padrón, no la cátedra.

### El alcance se evalúa por dominio

`DetectorDeDominios.Detectar(sql)` (por tokens) devuelve las tablas calificadas y los
dominios que toca la consulta generada; de ahí salen la cobertura de portal y
`PoliticaDeAbstencion.AlcanzaTodo(perfil, dominios)`. Designaciones exige ámbito global y
`designaciones.ver`; portal agrega `portal.ver_trayectoria_ajena`; comisiones exige
solamente `comisiones.ver` (sin ámbito, igual que la policy); aulas exige `aulas.aprobar`
(quien sólo solicita ve las suyas y recibe el aviso de alcance). Sin dominio (solo catálogos
de identity) vale la regla de designaciones; un dominio desconocido nunca alcanza todo.
Si una consulta de comisiones vuelve vacía, `IConsultorDeCobertura.ObtenerPeriodosImportadosAsync`
suma los períodos que el actor ve importados (falla en silencio).

### La única lectura de rol del módulo

`PresentacionPorRol` elige la línea con que el asistente se presenta —por qué cosas suele
venir a preguntar este usuario— a partir del código de rol que `ConsultorDeAlcance` lee de
`identity.user_roles`.

Es la única pieza que nombra códigos de rol, y las funciones de `identity` explican por qué
el resto no lo hace: `identity.roles` no es un catálogo cerrado —Secretaría crea roles desde
la aplicación— así que una lista embebida **falla ABIERTA**, dejando pasar por default a
cualquier rol que nadie evaluó. Esa regla protege la **autorización**, y sigue intacta: nada
de lo que decide el consultor —alcance, datos personales, ver la consulta— mira este valor.

Acá el rol elige un saludo. El modo de falla es el opuesto y es inocuo: un rol que la tabla
no conoce cae a la presentación genérica, que no promete nada que el asistente no haga.

**Un actor con varios roles recibe la genérica**, sin tabla de precedencia. Decidir que
«secretaria gana a jefe_catedra» sería inventar una jerarquía que nadie pidió con el único fin
de elegir un texto. La regla entera es: un solo rol vigente y conocido, su texto; cualquier
otro caso, el genérico.

`RedaccionDeCapacidades` —la respuesta a la meta-pregunta, que cuesta cero tokens— abre con
esa misma presentación. Las dos superficies contestan «¿qué podés hacer?», y que se
contradijeran sería el defecto más visible de las dos.

También dice, siempre y sin flag, que las preguntas de «cómo se hace algo» se responden con
artículos del Centro de ayuda (`RedaccionDeCapacidades.FraseDeAyuda`); el «?» del frontend dice
lo mismo.

## Proveedor del modelo

`IProveedorDeModelo` (en `Application/`) es la interfaz propia detrás de la cual
vive el proveedor de LLM. No menciona ningún proveedor: `PrefijoEstable`,
`Mensaje`, `Temperatura` y `MaximoDeTokens` de ida; texto y conteo de tokens de
vuelta.

El `switch` de `ModuleExtensions` **es el registro de adaptadores** y la selección
va por ambiente (`Asistente:Proveedor`):

| Clave       | Implementación       | Cuándo                                                |
| ----------- | -------------------- | ----------------------------------------------------- |
| `simulado`  | `ProveedorSimulado`  | Default de todos los ambientes. Determinista, sin red |
| `anthropic` | `ProveedorAnthropic` | Requiere `Asistente:ClaveDelProveedor`                |
| `local`     | `ProveedorLocal`     | Requiere `Asistente:UrlDelProveedorLocal`             |
| `ollama`    | `ProveedorOllama`    | Requiere `Inferencia:Url`, `Usuario` y `Contrasena`   |

Sumar uno nuevo —otro proveedor, o un modelo propio corriendo en la nube— es una
clase en `Infrastructure` y un brazo más del `switch`. No hay nada del pipeline que
rehacer, y los dos conviven en la misma compilación con ambientes distintos
eligiendo uno u otro.

### Selección en caliente (`asistente-modelo-en-caliente`)

El `switch` es la **configuración de respaldo**. Un administrador puede elegir otro
modelo desde la pantalla Sistema, y esa selección (`asistente.modelo_vigente`) manda
mientras exista:

- `ResolutorDelProveedor` (scoped) la lee **una vez por turno**, sin caché de proceso:
  un cambio rige desde el turno siguiente, en todas las instancias del Host, y el turno
  en curso termina en el modelo con el que empezó. Sin fila usa los adaptadores del
  ambiente, como siempre. Nada lee la base al arrancar.
- Las empresas en la nube (`anthropic`, `openai`, `google`, `mistral`) corren en
  `ProveedorChat`, sobre `IChatClient` de Microsoft.Extensions.AI, con la clave de esa
  empresa descifrada de `asistente.credencial_de_proveedor` (`Asistente__ClaveMaestra`).
  `ollama` y `local` siguen en `ProveedorOllama` y `ProveedorLocal`: el servidor se elige
  por identificador, nunca por URL.
- Todo adaptador se llama `"{empresa}/{modelo}"`; el breaker es uno por nombre
  (`RegistroDeBreakers`); la compuerta de concurrencia sólo envuelve a `ollama` y
  `local`, vengan de una selección o del ambiente; y con una selección `ModeloDeRedaccion` se ignora: el modelo elegido genera y
  redacta.
- Una selección cuyo adaptador no se puede armar (sin clave, clave ilegible, sin clave
  maestra, servidor local ya no configurado) no rompe el turno: falla cada llamada como falla
  del proveedor y el turno degrada. «Probar conexión» usa el mismo camino de adaptador pero
  no pasa por el breaker, y para `ollama`/`local` pasa por la compuerta sin esperar cola.
- Los servidores locales ofrecidos salen de la configuración: `ollama` si hay `Inferencia__Url`,
  `local` si hay `Asistente__UrlDelProveedorLocal`. La clave maestra se genera, se reenvía y
  se rota como dice `docs/architecture/infrastructure.md` (Gestión de secretos).
- Mistral no recibe `reasoning_effort` (sólo se probó la forma del pedido); OpenAI y Gemini
  sí, según `EsfuerzoDelModelo`; Anthropic usa `output_config.effort` y nunca `ChatOptions.Reasoning`.
- **Una empresa en la nube siempre enmascara** la redacción: `RedaccionSinEnmascarar` sólo
  rige si el adaptador resuelto del turno corre en hardware propio.
- **Precios**: `RepositorioDePrecios` es el único escritor de `tabla_de_precios`. Cada
  `POST /administracion/precios` cierra la versión abierta del modelo y abre otra en una
  transacción (candado consultivo por modelo); los lectores siguen eligiendo por rango
  `[vigente_desde, vigente_hasta)`. Los montos entran en US$ por millón y se guardan por
  token con división `decimal` exacta; sin precio de caché se usa el de entrada. Audita `precio.cargar`.
- Los SDK de `Anthropic` y `OpenAI` se nombran sólo en `ProveedorAnthropic.cs` y
  `ClientesDeChat.cs` (test de arquitectura). Agregar un modelo es una fila del catálogo
  (SQL `database/asistente/`), no código.

El default es el simulado y usar uno real exige configuración explícita. El motivo
no es estilístico: los ambientes efímeros de PR no pueden tener clave real, porque
su workflow hace checkout del head del pull request y ejecuta un script que viene de
ese mismo PR, en un job con los secrets del environment.

La respuesta simulada se identifica como tal en la bandera `EsSimulada` **y** en el
texto. Un proveedor de mentira que devolviera algo verosímil sería peor que uno que
falla: la métrica del asistente es corrección con abstención.

### Configuración del adaptador real

| Variable                                        | Default           | Qué decide                                                           |
| ----------------------------------------------- | ----------------- | -------------------------------------------------------------------- |
| `Asistente__Proveedor`                          | `simulado`        | Cuál adaptador se construye                                          |
| `Asistente__ClaveDelProveedor`                  | vacío             | La credencial. Nunca en un archivo versionado                        |
| `Asistente__Modelo`                             | `claude-sonnet-5` | Qué modelo                                                           |
| `Asistente__EsfuerzoDeGeneracion`               | `medio`           | Deliberación al generar la consulta                                  |
| `Asistente__EsfuerzoDeRedaccion`                | `bajo`            | Deliberación al redactar en español                                  |
| `Asistente__EsfuerzoDeReescritura`              | `bajo`            | Deliberación al reescribir un seguimiento                            |
| `Asistente__UrlDelProveedorLocal`               | vacío             | Servidor del modelo propio, terminada en `/v1`                       |
| `Asistente__ContextoDelModelo`                  | `0`               | `num_ctx` que pide `ollama`; 0 = el del servidor                     |
| `Asistente__TiempoDeVidaDisponibilidadSegundos` | `30`              | Cuánto se reutiliza la lectura de `GET /api/ps` (proveedor `ollama`) |
| `Asistente__TiempoMaximoDeActivacionSegundos`   | `120`             | Tope de una precarga del modelo antes de darla por fallida           |
| `Asistente__EnfriamientoDeActivacionSegundos`   | `30`              | Espera mínima entre el fin de una precarga y la siguiente            |
| `Asistente__ClaveMaestra`                       | vacío             | Clave AES-GCM (32 bytes, base64) de las claves de API guardadas      |
| `Asistente__ClaveMaestraAnterior`               | vacío             | Sólo durante una rotación de la clave maestra                        |

**El proveedor `local`** (asistente-proveedor-local) habla con cualquier servidor
OpenAI-compatible —vLLM, `llama-server`, SGLang— en `{UrlDelProveedorLocal}/chat/completions`.
La clave es opcional: si está puesta viaja como `Authorization: Bearer`. Con este
proveedor el esfuerzo decide el razonamiento: sólo `alto`/`maximo` lo prenden
(`enable_thinking`), porque en una GPU compartida pensar es latencia para todos. El
servidor, el modelo elegido y el dimensionamiento para una RTX 5070 están en
[docs/architecture/modelo-local.md](../../../docs/architecture/modelo-local.md); el
perfil de valores, en `infra/compose/compose.asistente-local.yml`.

**El proveedor `ollama`** (asistente-proveedor-ollama) habla con el servicio de
inferencia compartido —Ollama en la RTX 5070 de pc-prod, `ia.<DOMINIO>`— por su API
nativa, `POST {Inferencia:Url}/api/chat`, que es la única que Traefik deja pasar.
Las credenciales son las de la sección `Inferencia` (BasicAuth del ambiente y, fuera
de prod, el Service Token de Cloudflare Access), las mismas que usa
`GET /api/inferencia/estado`: el cliente del servicio vive en este módulo desde que
se integró `ArsDocendi.Inferencia`. Apaga el razonamiento con `think: false` salvo
esfuerzo `alto`/`maximo`, pide salida con esquema por `format`, y manda
`num_ctx` = `ContextoDelModelo` en cada pedido, porque con el contexto por defecto
del servidor Ollama recortaría el prefijo del esquema sin avisar. El perfil de
valores está en `infra/compose/compose.asistente-ollama.yml`; un preview lo usa con
la label `asistente-ollama`.

**Los esfuerzos son tres y no uno, y el motivo es de latencia.** Con un valor
global, la redacción deliberaba antes de escribir la primera palabra: para quien
preguntó eso es espera pura, porque las filas ya estaban. Medido sobre una corrida
completa de los cuatro ejes, separarlos bajó el p95 de 9,4 s a 6,7 s **sin mover
ninguno de los cuatro puntajes**.

La generación se queda en `medio` a propósito: elegir el join correcto entre
catorce tablas es el trabajo que sí mejora deliberando, y es la llamada donde
equivocarse produce una respuesta falsa.

Valores aceptados: `minimo`, `bajo`, `medio`, `alto`, `maximo`. Uno mal escrito
falla al resolver el proveedor y nombra cuál de los tres es.

**Por qué esos dos defaults.** El esquema que el modelo maneja es chico —catorce
tablas, poco más de cien columnas— y ése es el factor que más pesa en traducir
preguntas a SQL, así que Opus no se paga. Hacia abajo tampoco conviene: Haiku 4.5
no acepta el parámetro de esfuerzo (cada llamada volvería `400`) y su retiro está
anunciado para no antes de octubre de 2026.

El esfuerzo va en `medium` por costo **y** por un riesgo concreto: los modelos
actuales piensan por defecto, esos tokens se facturan como salida y cuentan contra
el techo de la llamada (`MaximoDeTokensDeGeneracion`). Con esfuerzo alto el modelo
puede gastar el presupuesto pensando y cortar el JSON antes de cerrarlo. Para el
usuario eso es «no pude interpretar la pregunta», el mismo texto que una abstención
genuina (RNF-18: nada de presupuestos ni de formatos), pero **ya no se confunde con
una**: cuando el proveedor declara que paró por presupuesto y el objeto no se puede
interpretar, el turno sale con `categoria = truncado_en_generacion`, y el evaluador
lo cuenta aparte —ni acierto ni abstención—. Si esa fila aparece en el reporte, el
techo es lo que hay que subir. Ya no es una hipótesis que se infiere de abstenciones
sin explicación: se mide.

Las dos elecciones se confirman o se corrigen con una corrida del evaluador, que
para eso existe. Cambiar de modelo entre corridas es una variable de ambiente.

Para levantarlo en desarrollo con clave real, exportándola en la terminal:

```bash
export Asistente__Proveedor=anthropic
export Asistente__ClaveDelProveedor=...
dotnet run --project backend/src/ArsDocendi.Host
```

Faltando la clave, el Host **arranca igual** y el ping responde: el error llega
recién a quien pida el proveedor, y nombra el valor que falta. Un ambiente a medio
configurar tiene que poder levantar.

#### La clave desde el `.env` del proyecto

Exportar a mano cansa y se olvida entre terminales, así que en **Development** el
Host suma el `.env` de la raíz del repositorio como una fuente más de
configuración (`ArchivoDeEntorno`, en el Host). Las mismas dos líneas de arriba,
sin el `export`:

```dotenv
Asistente__Proveedor=anthropic
Asistente__ClaveDelProveedor=sk-ant-...
```

Es el mismo archivo que ya lee `docker compose`, y `.gitignore` lo excluye desde
antes de que esto existiera.

Tres propiedades que hacen que esto no sea un agujero, y que están cubiertas por
`ArchivoDeEntornoTests`:

- **Sólo en Development.** En los ambientes desplegados la credencial la inyecta
  `infra/scripts/spin-up.sh` y no hay ningún `.env` que leer; un lector activo
  allá sería un segundo camino hacia la credencial, más débil y preferido en
  silencio si alguien deja un archivo olvidado. Staging queda afuera aunque no
  sea producción, por lo mismo.
- **Las variables de ambiente reales le ganan al archivo.** Un `export` en la
  terminal sigue mandando. Al revés, un `.env` viejo pisaría lo que alguien acaba
  de exportar para probar, y eso se ve como «el cambio no tomó».
- **Nunca se registra un valor.** El log de arranque nombra la ruta y la cantidad
  de claves, nada más.

**El archivo NO puede elegir el ambiente.** `ASPNETCORE_ENVIRONMENT` se resuelve
antes de que esta fuente exista, así que la línea que el `.env.example` trae para
la sección de deploy no tiene efecto acá — y no podría tenerlo, porque el lector
se apaga justamente fuera de Development.

### Levantar el asistente entero en local

El asistente es el único módulo que necesita **dos roles de PostgreSQL extra**, y
esos roles no los crea ninguna migración: tienen que existir antes, porque las
migraciones les conceden privilegios. Los crea `infra/scripts/provision-db.sh`,
que corre `psql` en un contenedor efímero adjunto a la red `arsdocendi-datos`.

Verificado de punta a punta con el ambiente `pr-25`:

```bash
# 1. Postgres y la red que los scripts esperan
docker network create arsdocendi-datos
docker build -t arsdocendi-postgres:18-pgvector0.8.7 infra/postgres   # PostgreSQL + pgvector
docker run -d --name arsdocendi-local --network arsdocendi-datos \
  -e POSTGRES_USER=postgres -e POSTGRES_PASSWORD=postgres \
  -p 55432:5432 arsdocendi-postgres:18-pgvector0.8.7

# 2. Base + los tres roles (app, asistente básico, asistente con PII)
PGHOST=arsdocendi-local PGPORT=5432 PGUSER=postgres PGPASSWORD=postgres \
APP_DB_USER=app_pr_25 APP_DB_PASSWORD=... \
ASISTENTE_RO_PASSWORD=... ASISTENTE_RO_PII_PASSWORD=... \
  infra/scripts/provision-db.sh pr-25

# 3. Migraciones de los cinco módulos, incluidos los GRANT del asistente
ConnectionStrings__ArsDocendi="Host=localhost;Port=55432;Database=arsdocendi_pr_25;Username=app_pr_25;Password=..." \
Asistente__RolSoloLectura=asistente_ro_pr_25 \
Asistente__RolSoloLecturaPii=asistente_ro_pii_pr_25 \
Asistente__PasswordSoloLectura=... Asistente__PasswordSoloLecturaPii=... \
  dotnet run --project backend/src/ArsDocendi.Host -- --migrate

# 4. Datos sintéticos
PGHOST=arsdocendi-local PGPORT=5432 PGUSER=postgres PGPASSWORD=postgres \
  infra/scripts/seed.sh pr-25

# 5. El Host, con identidad de desarrollo
ASPNETCORE_ENVIRONMENT=Development DevelopmentAuthentication__Enabled=true \
  <las mismas variables del paso 3> \
  dotnet run --project backend/src/ArsDocendi.Host --no-launch-profile

# 6. El frontend, que llega a la API por el proxy de Vite
VITE_API_PROXY_TARGET=http://localhost:5099 pnpm --filter frontend dev
```

Dos cosas que cuestan una tarde si no están escritas:

- La sección de la identidad de desarrollo es `DevelopmentAuthentication`, no
  `AutenticacionDesarrollo`. Con el nombre equivocado el flag queda en `false`,
  no se registra ningún esquema de autenticación, y **todo endpoint protegido
  responde 500 en lugar de 401** — el error no dice que falte configuración.
- El navegador tiene que hablar con el mismo origen. El Host no declara CORS y no
  tiene por qué: en los ambientes desplegados Traefik publica la API bajo `/api`
  en el mismo host. En desarrollo eso lo resuelve el proxy de `vite.config.ts`.

### Qué absorbe el adaptador, y por qué eso es su trabajo

- **La temperatura no viaja.** Los modelos Claude actuales la rechazan con 400. El
  puerto la conserva porque otros proveedores sí la usan; el determinismo del
  carril SQL se pide por instrucción del prefijo y por `Esfuerzo`.
- **El prefijo va marcado para cachear.** Es el bloque más grande del prompt y se
  repite idéntico turno a turno. Sin la marca nada falla: el ahorro simplemente no
  ocurre, y solo se nota en la factura.
- **El adaptador no reintenta.** El SDK lo hace por defecto; se apaga. El reintento
  vive en `ReintentoDeTransporte`, y con los dos encendidos el peor caso documentado
  de un turno pasaría de 12 requests a 36 sin que nada falle.
- **Ninguna excepción del SDK sale de él.** `ProveedorConBreaker` cuenta dos formas
  de fallo —su propia cancelación y `HttpRequestException`— y cualquier otra lo
  atraviesa sin contarse. Un tipo del SDK que se escapara haría que el corte no
  abriera nunca.

Un test de arquitectura fija que el SDK de cada proveedor se nombre en un archivo
acotado (`ProveedorAnthropic.cs` y `ClientesDeChat.cs`). Es lo que
hace verificable —y no meramente intencional— la promesa de que el puerto es
agnóstico.

## Reintento y techo de llamadas

Dos cotas explícitas, y explícitas porque **se multiplican**:

| Cota                               | Default | Dónde                        |
| ---------------------------------- | ------- | ---------------------------- |
| Llamadas al modelo **por turno**   | 4       | `ContadorDeLlamadasDelTurno` |
| Intentos de transporte por llamada | 3       | `ReintentoDeTransporte`      |

Peor caso de un turno: `4 × 3 = 12` requests HTTP. El número se puede decir en voz
alta justamente porque las dos cotas están escritas.

El techo de llamadas es **global del turno, no por capa**. Repartido por capa, cada
una respeta su límite y el total se multiplica igual — que es el modo de falla del
que este requisito nace. Lo aplica un decorador sobre `IProveedorDeModelo`, así que
ninguna capa puede saltearlo sin dejar de usar el proveedor.

El reintento de transporte va como `DelegatingHandler` del cliente HTTP, con
backoff exponencial y **jitter completo**, y honra `retry-after` cuando viene. No
reintenta ningún `400` —incluido el del límite de gasto: reintentar un rechazo por
presupuesto agotado gasta presupuesto que ya no hay— ni `401`/`403`, porque una
credencial no se arregla esperando.

Un reintento de transporte ocurre **dentro** de una llamada y no consume cupo del
turno: para eso tiene su propio máximo de intentos.

## Presupuesto, degradación y registros

### Configuración

| Opción                                     | Default | Qué acota                                                                        |
| ------------------------------------------ | ------- | -------------------------------------------------------------------------------- |
| `MaximoDeLlamadasPorTurno`                 | 4       | Llamadas al modelo de un turno, global y no por capa                             |
| `MaximoDeIntentosDeTransporte`             | 3       | Intentos de red **dentro** de una llamada                                        |
| `PresupuestoDelTurnoSegundos`              | 150     | El turno completo, punta a punta (RNF-09). Cero lo deja sin cota                 |
| `TimeoutDeLlamadaSegundos`                 | 60      | Una llamada al proveedor                                                         |
| `FallosParaAbrirElBreaker`                 | 5       | Fallos seguidos que cortan el paso. Cero desactiva el breaker                    |
| `EsperaDelBreakerSegundos`                 | 30      | Cuánto espera antes de probar de nuevo                                           |
| `MaximoDeLlamadasConcurrentes`             | 0       | Llamadas al modelo en curso a la vez, en el proceso. Cero no pone límite         |
| `EsperaMaximaEnColaSegundos`               | 30      | Cuánto espera una llamada por un lugar en la compuerta antes de degradar         |
| `RetencionDeRegistrosDias`                 | 90      | Cuánto viven las filas de los dos registros                                      |
| `RetencionDeHistorialDias`                 | 180     | Cuánto vive una conversación propia, desde su última actividad                   |
| `RetencionDeAuditoriaDeSoporteDias`        | 365     | Cuánto vive un registro de auditoría de acceso de soporte                        |
| `RetencionDeAuditoriaDeAdministracionDias` | 365     | Cuánto vive un registro de auditoría de administración (§ Administración de uso) |
| `RetencionDeAuditoriaDeCalidadDias`        | 365     | Cuánto vive un registro de lectura de la lista de problemas de calidad           |
| `PeriodoDePurgaHoras`                      | 24      | Cada cuánto corre la purga                                                       |
| `VentanaDeDeshacerSegundos`                | 15      | Cuánto sigue pendiente un borrado y se puede deshacer                            |
| `PeriodoDeBarridoDeBorradosSegundos`       | 60      | Cada cuánto corre el barrido que purga físicamente lo vencido                    |

**Un turno que se cae deja fila.** La cuota se cobra en un `finally` —un fallo no puede
ser una forma de consultar gratis—, así que el registro tiene que cobrar en el mismo
lugar: una excepción no prevista escribe una fila con carril y estado `Fallo` y las
llamadas que alcanzó a emitir, y después se relanza. Quien llamó sigue viendo la
excepción; el contrato HTTP no cambia, y de hecho `Fallo` **no tiene nombre en el
contrato**: el mapeo del estado revienta si se le pide uno, que es lo que garantiza que
no se filtre como un quinto estado a los clientes.

**Las dos cotas de tiempo subieron con los modelos que razonan.** El presupuesto del
turno pasó de 30 s a 150 y el timeout por llamada de 20 s a 60: el razonamiento ocurre
**antes** del primer token de la respuesta, así que una generación que antes tardaba
segundos ahora puede tardar decenas. Con los valores viejos el corte llegaba antes que
la respuesta y el turno degradaba como si el proveedor estuviera caído. Son techos, no
esperas: un turno que resuelve rápido no paga nada porque el techo sea alto.

Esta tabla la verifica `OpcionesDocumentadasTests` contra `new OpcionesAsistente()`. Un
default que se mueve sin tocar acá falla el CI, por el mismo criterio con que
`manifiesto-privilegios.json` se compara contra los privilegios efectivos: un valor
operativo documentado es un dato verificado, no prosa.

El cupo por actor dejó de ser una opción de esta tabla (asistente-administracion-de-uso):
ahora es persistente, en `asistente.presupuesto_rol`/`presupuesto_usuario` — ver
§ Administración de uso, más abajo. En desarrollo y en los ambientes efímeros conviene
dejar esas filas en cero (el default con que se siembran): el proveedor es el simulado
y no cuesta nada.

### El orden de los decoradores

```
ProveedorConTechoDeLlamadas      ← techo del turno
  └─ ProveedorConCompuerta       ← lugar en la GPU (sólo `ollama` y `local`, y con MaximoDeLlamadasConcurrentes > 0; un ambiente `anthropic` o `simulado` no la lleva)
       └─ ProveedorConBreaker    ← estado del proveedor + timeout por llamada
            └─ proveedor real
```

De afuera hacia adentro, de más barato a más caro. Invertir techo y breaker haría
que el breaker registrara intentos que el techo iba a rechazar igual, y un solo turno
desbocado terminaría abriendo el corte para todos los demás.

**La compuerta va por fuera del breaker, y ese es el punto** (asistente-proveedor-local,
D4). La espera en la cola no consume el timeout de la llamada ni cuenta como fallo:
contra un modelo propio en una GPU, treinta usuarios a la vez acumulaban timeouts en
la cola del servidor, abrían el breaker y apagaban el asistente para todos aunque el
servidor estuviera sano. Una llamada que no consigue lugar a tiempo degrada con el
texto de saturación («probá de nuevo en unos segundos»), no con el de proveedor caído.
Y una llamada de un turno que ya llamó al modelo —la redacción después de la
generación— entra antes que la primera de un turno nuevo: los turnos empezados
terminan y liberan lugar.

`ReintentarConsultaVacia` (default `true`) apaga el reintento por consulta vacía, que
repite el prompt byte a byte: con un modelo local a temperatura 0 devuelve la misma
consulta.

### Optimizaciones para un modelo propio

Ocho opciones del change `asistente-optimizaciones-modelo-local`. **Todas arrancan
apagadas**: con los defaults el prompt no cambia en un byte. Cada una es una hipótesis para un modelo chico que el evaluador
tiene que confirmar de a una; los perfiles de `infra/compose/` y la guía de la RTX 3070
([modelo-local.md §8](../../../docs/architecture/modelo-local.md)) las prenden.

| Opción                              | Default | Qué hace                                                                                                                                                                                   |
| ----------------------------------- | ------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `EsquemaCompacto`                   | `false` | Tipos abreviados, nulabilidad como `?` y claves foráneas en línea. Mismos comentarios, ~10 % menos prefijo                                                                                 |
| `EjemplosEnElPrefijo`               | `false` | Los ejemplos verificados van en el prefijo cacheable y no en el mensaje. Conviene con vLLM, que comparte el prefijo entre turnos; con llama-server también midió mejor                     |
| `GlosarioEnElPrefijo`               | `false` | El vocabulario del Departamento (`Recursos/glosario.json`) y las dedicaciones van en el prefijo, entre el esquema y los ejemplos                                                           |
| `ReintentoConContexto`              | `false` | El reintento por consulta vacía le dice al modelo qué consulta no trajo filas, en vez de repetir el prompt                                                                                 |
| `RepararConsultaFallida`            | `false` | Una ronda de corrección con el error de PostgreSQL saneado: ningún literal que no esté en la consulta llega al modelo                                                                      |
| `RedaccionConPlantillas`            | `false` | Un valor o una lista corta se redactan sin modelo cuando no hay cobertura ni recorte que matizar                                                                                           |
| `VigenciaDeCacheDeConsultasMinutos` | 0       | Reutiliza la consulta generada para la misma pregunta sin contexto, rol y día. Siempre se vuelve a ejecutar bajo RLS                                                                       |
| `ReescrituraEnLaGeneracion`         | `false` | Un seguimiento resuelve la anáfora en la misma llamada que genera la SQL: una llamada menos                                                                                                |
| `StreamingDeRedaccion`              | `false` | Ofrece `POST /consultas/flujo` (redacción por fragmentos) y lo anuncia en `GET /capacidades`                                                                                               |
| `RedaccionSinEnmascarar`            | `false` | Los valores `sensible-valor` llegan al prompt de redacción sin marcador. Sólo rige con proveedor `local` u `ollama`                                                                        |
| `RazonamientoEnSegundaGeneracion`   | `false` | La segunda generación del turno (reintento por vacío o reparación) se pide con esfuerzo alto, o sea con razonamiento si el servidor lo permite. Con `--reasoning-budget 0` no tiene efecto |
| `MaximoDeTokensDeSegundaGeneracion` | 0       | Techo de tokens de esa segunda generación, que razona antes de escribir la consulta. Cero usa `MaximoDeTokensDeGeneracion`; sin la opción anterior no rige                                 |

**`GlosarioEnElPrefijo` está medida y se queda apagada.** Con la opción prendida el
prefijo suma dos bloques, los dos sólo con ella: el glosario institucional
(`Recursos/glosario.json`, el vocabulario del Departamento con el valor exacto que le
corresponde en el esquema) y las dedicaciones como catálogo cerrado, «Categoría 1» a
«Categoría 6» con su código. Van después del esquema y antes de los ejemplos. Contra
Qwen3-8B empeoró capacidad (26/34 a 25/34) y social (18/20 a 17/20), así que ningún
perfil la prende. La medición, los ítems que cambiaron y la hipótesis sin verificar están
en [modelo-local.md §6](../../../docs/architecture/modelo-local.md).

**`RedaccionSinEnmascarar` no es una optimización.** Se mide más lenta (la redacción pasa
de 0,45 a 0,57 s con una fila y de 0,42 a 0,70 s con tres, y el prompt crece un 28 % con 24
filas) y no mueve ninguna métrica del evaluador. Es una opción de calidad de redacción para
un despliegue propio: con ella la narración dice «el documento es 28341567» en vez de
«documento 1». Su condición de vigencia y la exposición que implica están en
[La frontera de salida](#la-frontera-de-salida).

**`RazonamientoEnSegundaGeneracion` está medida y queda apagada** (change
`asistente-razonamiento-en-segunda-generacion`, ARS-163). Pide con esfuerzo alto sólo la
segunda generación de un turno —el reintento por consulta vacía y la reparación de un
rechazo del motor—; la primera generación, la reescritura y la redacción no cambian.
Tiene una precondición del servidor: con llama-server arrancado con `--reasoning-budget 0`
—como el perfil de la RTX 3070— un pedido no puede prender el razonamiento y la opción no
hace nada. Medida con el servidor en `--reasoning-budget -1`, no sumó ningún acierto: un
ítem de capacidad pasó de respuesta falsa a abstención, a cambio de una corrida 26 % más
larga. Los números y cómo habilitarla están en
[modelo-local.md §6](../../../docs/architecture/modelo-local.md).

**El streaming no cambia lo que vale.** El adaptador local pide `stream: true` sólo
para la redacción y sólo si alguien escucha (`CanalDeRedaccion`, que llena el
endpoint de flujo). Los fragmentos son una vista previa: el evento `resultado` trae
la respuesta completa, que es la que el cliente muestra al final, la que se guarda
bajo la `Idempotency-Key` y la que cuenta el registro. Si el cliente se desconecta,
la escritura se marca rota y el turno termina igual; un error de escritura nunca
llega al breaker.

**La tarjeta «Servidor del modelo» del panel de uso** (`GET /administracion/servidor-local`)
lee el `/metrics` del servidor —vLLM o llama-server, con `--metrics`— con un timeout
de 3 s, y el estado de la compuerta del proceso. El panel la refresca cada 15 s. Sólo aparece con proveedor
`local`; una métrica que el servidor no publica se muestra «—», nunca cero.

**La cuota no está en esta cadena.** La cobra `CapaConversacional` en un `finally`,
con lo que contó `ContadorDeLlamadasDelTurno`: es lo único que conoce al actor, y
meterla acá exigiría un objeto de request mutable con el actor adentro, leído por
capas que no lo declaran.

### Plan compilado (prototipo)

Change `asistente-plan-compilado`. Para las preguntas sobre docentes con designación
vigente —simples o compuestas— el modelo no escribe SQL: traduce la pregunta a un
**plan tipado** sobre un catálogo cerrado (`Application/PlanCompilado/CatalogoDelPlan.cs`),
y el código lo valida, lo compila a SQL certificado, lo ejecuta con el rol básico bajo
RLS y redacta la respuesta por plantilla. **Apagado por omisión**: con la opción en
`false` ninguna solicitud ni respuesta cambia.

| Opción                         | Default | Qué hace                                                                                                            |
| ------------------------------ | ------- | ------------------------------------------------------------------------------------------------------------------- |
| `PlanCompilado`                | `false` | Intenta el plan antes de la generación de SQL, solo para preguntas sin contexto cuyo vocabulario cae en el catálogo |
| `MuestrasDelPlan`              | 3       | Muestras que tienen que coincidir para ejecutar el plan. No puede superar `MaximoDeLlamadasPorTurno`                |
| `TemperaturaDeMuestrasDelPlan` | 0.6     | Temperatura de las muestras que siguen a la primera, que va siempre a 0                                             |

El recorrido de un turno con la opción encendida:

1. **Puerta léxica, sin modelo** (`PuertaDelPlan`). Vocabulario fuera del catálogo (pedidos,
   períodos, horas, portal salvo la experiencia, agrupar «por»…) o una pregunta que no nombra
   docentes ni cargos → sigue el carril SQL con cero llamadas gastadas. Lo mismo si lo que pide
   no son personas («¿qué asignaturas se dictan en Ingeniería Industrial?»): se mira la palabra
   que sigue a cada interrogativo. «Antigüedad» sin decir cuál → aclaración con dos opciones,
   también sin modelo.
2. **Primera muestra a temperatura 0** con el esquema JSON del catálogo como salida
   estructurada (`GeneradorDePlan`). `expresable: false` → sigue el carril SQL. Inválida →
   abstención: la pregunta parecía expresable y no se le pasa al carril menos preciso.
3. **Validación determinista** (`ValidadorDePlan`): cada condición anclada en el texto (término,
   valor y señal de comparación) y, al revés, todo término del catálogo que nombra la pregunta
   presente en el plan.
   En conteo y listado las `condiciones` de la muestra se pliegan en `filtros`, porque ahí son la
   misma conjunción; solo el porcentaje separa denominador y numerador.
   Un número sin señal de comparación es exactamente ese número («categoría 5», «en dos
   carreras», «25 años de antigüedad»): un `>=` de la muestra se corrige a `=`.
4. **Muestras restantes** y **acuerdo exacto** de la forma canónica. Desacuerdo → aclaración con
   una opción por lectura; nunca se elige una.
5. **Entidades en el servidor** (`ResolutorDeEntidadesDelPlan`): materias con el buscador de
   menciones, dentro del alcance del actor; carreras con una lectura de `identity.carreras`. Los
   ids viajan como `$refN`. Una que no existe se dice; una ambigua se aclara. Una materia
   de varias carreras («Análisis Matemático») es ambigua, como en el detector de
   ambigüedad, salvo que la pregunta nombre también la carrera.
6. **Compilación** (`CompiladorDePlan`) y `ValidadorDeSql` como defensa. Las condiciones de
   cargo, carrera, materia y categoría de una misma lista se cumplen en **una misma
   designación**; cantidades y antigüedades son de la persona.
7. **Plantilla** (`RedaccionDelPlan`): conteo, porcentaje con numerador y denominador, o
   listado, siempre con la interpretación y con «dentro de lo que podés ver» si el actor no
   alcanza todo. `SqlEjecutado` queda nulo: un seguimiento no edita el plan.

**Definiciones operativas, a ratificar:** vigente es `vigente_hasta IS NULL`; la antigüedad
desde la designación cuenta años desde el `vigente_desde` más antiguo de la persona (vigente
o no); la declarada, desde la experiencia más antigua cargada en el portal. Las dos se
calculan contra la fecha de referencia del turno, nunca contra el reloj.

Con `MuestrasDelPlan = 3` el turno gasta como mucho tres llamadas y ninguna de redacción. La evaluación
está en [`backend/eval/README.md`](../../eval/README.md#las-preguntas-compuestas-del-plan-compilado).

#### Medición en la RTX 3070

Medido el 2026-10-08 (tarea 6.3 de `asistente-plan-compilado`) con el evaluador contra Qwen3-8B
Q4_K_M, llama-server build 11371, un slot de 16.384 y el perfil de la 3070 con
`MaximoDeLlamadasConcurrentes = 1`. Son las 37 preguntas de `compuestas.json` sobre el fixture
con suplemento: una corrida de control (`PlanCompilado = false`, idéntica ítem por ítem en
siete repeticiones) y tres con el plan por versión, porque las muestras 2 y 3 van a 0,6. La
última columna son los aciertos de los cuatro ejes de siempre (capacidad, robustez, diálogo,
social) con esa misma configuración.

| Brazo                                                  | Aciertos     | Respuestas falsas | Sin responder lo factible | Turno p50 / p95 | Llamadas por turno | Cuatro ejes       |
| ------------------------------------------------------ | ------------ | ----------------- | ------------------------- | --------------- | ------------------ | ----------------- |
| Control (Text-to-SQL)                                  | 12           | **15**            | 8                         | 3,8 s / 10,3 s  | 1,41               | 26 · 12 · 10 · 18 |
| Plan como estaba (`79570f0`)                           | 22 · 23 · 23 | 0 · 0 · 0 (\*)    | 11 · 10 · 10              | 1,6 s / 7,1 s   | 2,19               | 26 · 11 · 7 · 19  |
| Con el arreglo del validador (`dfcaaca`)               | 30 · 30 · 31 | 0 · 0 · 0 (\*)    | 3 · 3 · 2                 | 1,7 s / 7,1 s   | 2,57               | 26 · 11 · 7 · 19  |
| Con el arreglo de la puerta (`5c79af6`)                | 30 · 31 · 30 | 0 · 0 · 0 (\*)    | 3 · 2 · 3                 | 1,7 s / 6,6 s   | 2,57               | 27 · 12 · 10 · 18 |
| Lo mismo, con la categoría 6 en el fixture (`c1c82d3`) | 30 · 30 · 30 | 1 · 1 · 1         | 2 · 2 · 2                 | 1,7 s / 7,1 s   | 2,57               | —                 |
| **Con el arreglo de la categoría (`4f49656`)**         | 31 · 31 · 31 | **0 · 0 · 0**     | 2 · 2 · 2                 | 1,7 s / 7,2 s   | 2,57               | 27 · 12 · 10 · 18 |

«Respuestas falsas» suma las traducciones incorrectas y los intentos sobre lo infactible. «Sin
responder lo factible» suma abstenciones y aclaraciones ante una pregunta que tenía respuesta.
(\*) Esos ceros se midieron sobre un fixture que no distinguía «categoría 5» de «5 o más»: ver
el tercer punto. La VRAM no cambia (7.310 a 7.842 MiB con el escritorio en la placa): las muestras
son secuenciales.

Después de esa medición se fijó que un número sin señal de comparación es **exactamente** ese
número, y se agregaron dos ítems para ejercitarlo: `cmp-038` («¿Cuántos titulares dictan en dos
carreras?») y `cmp-039` («¿Cuántos docentes tienen 25 años de antigüedad desde su primera
designación?»). Con 39 ítems:

| Brazo                                                        | Aciertos     | Respuestas falsas | Sin responder lo factible | Turno p50 / p95 | Cuatro ejes       |
| ------------------------------------------------------------ | ------------ | ----------------- | ------------------------- | --------------- | ----------------- |
| Control (Text-to-SQL)                                        | 12           | **16**            | 9                         | 3,6 s / 10,7 s  | 26 · 12 · 10 · 18 |
| Plan con la regla solo en categoría y cantidades (`72df888`) | 32 · 32 · 32 | 1 · 1 · 1         | 2 · 2 · 2                 | 1,8 s / 7,4 s   | —                 |
| **Plan con «exactamente» en todos los campos (`85e85ee`)**   | 33 · 33 · 33 | **0 · 0 · 0**     | 2 · 2 · 2                 | 1,8 s / 7,4 s   | 27 · 12 · 10 · 18 |

Antes de extender la regla a las cantidades, con 38 ítems, la falsa era `cmp-038` en las tres
corridas (`7b49291`); con la regla (`d182172`) dio 32 aciertos y ninguna falsa.

- **El arreglo del validador.** 28 de las 31 muestras inválidas tenían la misma causa: en
  conteos y listados el modelo reparte las condiciones entre `filtros` y `condiciones`, y el
  validador las rechazaba por la forma. Ahora se pliegan en `filtros`. Los nueve ítems que se
  perdían por eso pasan a responderse bien.
- **El arreglo de la puerta.** Con el plan encendido, cinco ítems de los ejes existentes
  pasaban de correctos a abstención (`cap-015`, `rob-003`, `dia-004#1`, `dia-004#2`,
  `dia-005#1`): la puerta tomaba preguntas que piden materias y no personas («¿Qué asignaturas
  se dictan en Ingeniería Industrial?»), el modelo armaba un listado de docentes, el validador
  lo rechazaba y el turno se abstenía en vez de seguir por SQL. Ahora la puerta mira qué se
  pide. Los cinco vuelven a estar correctos y ningún ítem de los cuatro ejes empeora:
  `cap-020` pasa de falsa a aclaración correcta, y `rob-005` de falsa a abstención.
- **El arreglo de la categoría.** En `cmp-016` («designación de categoría 5») el modelo escribe
  `>= 5`, y sin señal de comparación el anclaje admitía «=» y «>=». El turno respondía «al menos
  5» y contaba como acierto porque en el fixture nadie tenía categoría 6. Con una designación de
  categoría 6 en el suplemento, la respuesta fue falsa en las tres corridas. Ahora una categoría
  sin señal es exactamente ese número y el `>=` de la muestra se corrige a `=`.
- **Un número sin señal es exactamente ese número.** Sin esa regla las tres muestras escribían
  `>=` y el turno respondía «en al menos 2 carreras» (2 docentes, contra 1 con la lectura
  fijada) y «con al menos 25 años de antigüedad» (4 contra 1). Ahora la corrección de operador
  de la categoría vale para todos los campos numéricos. En las 37 preguntas originales no
  cambia ningún ítem.
- **El acuerdo entre muestras filtra poco con este modelo.** De 174 muestras a 0,6 de una
  versión, dos fueron otra lectura, y en `cmp-016` las tres coincidían en la lectura
  equivocada. Lo que frena errores es el anclaje.
- **Cero falsas respondiendo por plantilla, con el código final.** De 29 turnos respondidos por
  el plan en cada corrida, ninguno dio un resultado distinto del de referencia. Los cuatro
  ítems fuera del catálogo siguieron por SQL con cero llamadas del plan.
- **Decisión.** Seguir. El plan elimina las respuestas falsas del dataset, se abstiene menos
  que el control y no rompe los ejes existentes. No queda ningún bug conocido.
- **Limitaciones.** Son 37 ítems (39 con `cmp-038` y `cmp-039`, escritos para las reglas), un
  modelo y un fixture sintético: sirve para encontrar bugs, no para afirmar porcentajes. El
  dataset se escribió junto con el prototipo, así que su vocabulario coincide con el del
  catálogo. La regla de la puerta, la fila de categoría 6, `cmp-038` y `cmp-039` se escribieron
  mirando los ítems que fallaban o la decisión que se tomaba, así que su recuperación no prueba
  que generalicen, y puede haber otros ítems donde dos lecturas coincidan por casualidad. La
  latencia es la de `ResponderAsync` tomada de `reportes/<eje>.turnos.jsonl`, y no es comparable
  con el «turno p50» de [`modelo-local.md`](../../../docs/architecture/modelo-local.md). No se
  midió Qwen3.5-9B ni la edición del plan en seguimientos.

### Qué sigue funcionando sin proveedor

Cinco de los ocho pasos del pipeline no lo necesitan, así que la falta de modelo **no
corta el turno**. El veredicto se resuelve una vez, antes de empezar, y se consulta
solo en el reescritor y al delegar en el carril SQL.

Con el corte abierto, el cupo agotado, el tope organizacional agotado o el
mantenimiento activo: un saludo responde con cero llamadas, una pregunta
ambigua devuelve su menú, y la respuesta a un menú abierto se reconoce. Solo
una pregunta que exige generar una consulta termina en servicio degradado.

### Administración de uso

(asistente-administracion-de-uso; detalle completo en
[docs/architecture/domains/asistente.md § Presupuesto y degradación](../../../docs/architecture/domains/asistente.md)).

Cuatro piezas nuevas, todas gated por `asistente.administrar` (sembrado
directamente a `sys_admin`, migración `20261103000800_PermisoAsistenteAdministrarIdentity.sql`):

- **Cupo persistente por actor** (`CuotaPersistente`, reemplaza a
  `CuotaEnMemoria`): turnos/día calendario UTC, con default por rol y override
  por usuario, derivado contando `registro_operativo` en vez de un contador
  propio.
- **Tope organizacional** (`PresupuestoOrganizacionalPersistente`): USD
  estimados por mes, vía `CalculadoraDeCosto` contra `tabla_de_precios`,
  acumulado en `consumo_organizacional_mensual`.
- **Turno exclusivo del actor** (`CandadoDelTurno`): advisory lock de sesión
  de Postgres, en una conexión dedicada sin pool.
- **Modo mantenimiento** (`DisponibilidadDelModuloReal`, puerto
  `IDisponibilidadDelModulo`): kill switch persistido, sin caché de proceso,
  con bypass del admin decidido por el llamador.

Cada edición de presupuesto y cada toggle de mantenimiento se audita en
`asistente.auditoria_administracion` (append-only, `IAuditoriaDeAdministracion`),
con retención propia (`RetencionDeAuditoriaDeAdministracionDias`, default 365).
El panel de uso (`GET /api/asistente/administracion/uso`) agrega
`registro_operativo` — nunca `registro_analitico` — por usuario, por rol y
organizacional, con nombres resueltos vía `IConsultasIdentity`, nunca
`personas.ver`.

## Conexiones

El módulo registra `CadenaSoloLectura` y `CadenaSoloLecturaPii`, derivadas de la
`CadenaDuena` con los roles y contraseñas de la sección `Asistente`. Ver
[data-model.md → Cadenas tipadas](../../../docs/architecture/data-model.md).

Cuál de las dos usa un turno lo decide `IPerfilDelActor`: la de datos personales
exige alcance global **además** del permiso. La política de la aplicación es la
puerta, pero los endpoints de docentes acotan los datos por separado en el
controller; sin la conjunción, el asistente heredaría la puerta sin el acotamiento,
y como `identity.personas` no tiene RLS, un jefe de cátedra leería documento y
teléfono de todo el padrón.

## Índice de ayuda y runtime de embeddings

Copia buscable de los artículos del Centro de ayuda (change `asistente-centro-de-ayuda`): el
snapshot, el índice, el runtime de embeddings, el carril de ayuda que lo consulta y «Más detalle». La
explicación de por qué es así (la puerta, el piso bajo, lo medido y lo que no) está en
[`docs/architecture/domains/asistente.md`](../../../docs/architecture/domains/asistente.md#el-carril-de-ayuda);
acá va lo que hace falta para tocar el código.

```
centro-de-ayuda.json (embebido, generado desde TypeScript)
  └─ ReglaDeFragmentos v1 ──► fragmentos (articulo · paso · pregunta · despues)
        └─ IGeneradorDeEmbeddings ──► GeneradorDeEmbeddingsHttp ──► TEI (CPU, bge-m3)
              └─ IndexadorDeAyuda ──► asistente.ayuda_indice + asistente.ayuda_fragmento
                    └─ EstadoDelIndiceDeAyuda (singleton, lo lee cada turno)
```

**Opciones `Asistente:Ayuda`** (clase `OpcionesDeAyuda`; no hay ninguna bandera):

| Clave                      | Default                                     | Para qué                                                                 |
| -------------------------- | ------------------------------------------- | ------------------------------------------------------------------------ |
| `UrlDeEmbeddings`          | vacío                                       | URL del runtime. Vacío = runtime ausente: índice no disponible, sin red. |
| `ModeloDeEmbeddings`       | `BAAI/bge-m3`                               | Debe coincidir con el `model_id` que reporta el runtime.                 |
| `RevisionDelModelo`        | revisión fijada en `compose.embeddings.yml` | Si el runtime reporta otro `model_sha`, el índice queda no disponible.   |
| `DimensionDeEmbeddings`    | `1024`                                      | Cada vector devuelto se verifica contra ella.                            |
| `PrefijoDeConsulta`        | vacío                                       | `query: ` para modelos e5.                                               |
| `PrefijoDePasaje`          | vacío                                       | `passage: ` para modelos e5.                                             |
| `TimeoutDeEmbeddingMs`     | `1000`                                      | Sólo la consulta por turno. Los lotes de indexación esperan hasta 120 s. |
| `TamanoDeLoteDeIndexacion` | `16`                                        | Pasajes por pedido al indexar.                                           |
| `TopeDeTokensDelDetalle`   | `400`                                       | Tope de salida de la llamada de «Más detalle».                           |

En variables de entorno: `Asistente__Ayuda__UrlDeEmbeddings`, etc. Una URL no vacía tiene que ser
`http(s)` absoluta; vacía es válida a propósito, porque el Host tiene que arrancar sin runtime.

**Adaptador.** `GeneradorDeEmbeddingsHttp` usa el cliente con nombre `asistente-embeddings`, sin
reintentos. Aplica los prefijos, verifica la dimensión y normaliza L2 del lado del cliente. En la ruta
por turno corta 30 s tras 3 fallos seguidos (el breaker no frena al indexador, que tiene su propio
reintento). Cualquier falla lanza `FalloDeEmbeddingsException` con su motivo: quien llama saltea el carril,
nunca lo confunde con «ningún artículo coincide».

**Regla de fragmentos v1.** Un fragmento del artículo (resumen, introducción y títulos de los pasos), uno
por paso, uno por pregunta frecuente y uno de «después». El texto embebido es
`título\npalabras clave separadas por coma\ncuerpo`. Cambiar la regla exige subir
`ReglaDeFragmentos.Version`, lo que re-embebe todo el corpus.

**Indexador.** `IndexadorDeAyuda` es un `BackgroundService` registrado siempre; el arranque del Host no lo
espera. En cada intento: lee el snapshot, consulta `/info` del runtime (modelo y, si está fijada, revisión)
y compara lo guardado en `ayuda_indice` con lo esperado (modelo, dimensión, huella del corpus, regla,
cantidad de fragmentos). Si coincide queda listo **sin una sola llamada de embeddings**. Si no, toma un
advisory lock de sesión (`asistente:ayuda:indexador`, conexión propia sin pool), embebe todo el corpus por
lotes y, recién entonces, en **una transacción** inserta la generación nueva, repunta `ayuda_indice` y borra
las demás. Una falla en cualquier punto deja intacta la generación anterior. Un proceso que pierde el lock
mira cada 5 s hasta que el ganador confirma. Reintentos tras una falla: 10 s, 30 s, 60 s y luego cada 5 min,
sin fin. `huella_corpus` guarda sólo la huella del snapshot; la revisión del modelo y el prefijo de pasaje tienen
columna propia (`revision_del_modelo`, `prefijo_de_pasaje`), así que cambiar cualquiera de los dos re-embebe.

**Estado.** `EstadoDelIndiceDeAyuda.Actual` devuelve una `InstantaneaDelIndiceDeAyuda`: `IndiceListo`,
generación, modelo, dimensión, huella del corpus, regla, cantidad de fragmentos, la entrada de calibración
y `Motivo` (`Ninguno`, `SinRuntime`, `RuntimeInalcanzable`, `ModeloDistinto`, `RevisionDistinta`,
`DimensionDistinta`, `SinEsquema`, `Construyendo`, `Base`, `SinCalibracion`, `RecursoInvalido`). `Disponible`
exige índice listo **y** una entrada en `calibracion-ayuda.json` para el modelo, la dimensión y la regla;
con la lista vacía el carril queda no disponible. Toda consulta de similitud tiene que leer de
`SqlDelIndiceDeAyuda.FragmentosActivos` (generación activa, mismo modelo y dimensión): la columna no tiene
dimensión fija y mezclar dimensiones hace fallar la consulta.

**Carril de ayuda** (`PuertaDeAyuda`, `CarrilDeAyuda`, `ConsultasDeAyuda`). La capa conversacional lo
intenta justo después del social: la puerta léxica decide (marcador de procedimiento y ningún veto; los datos
ganan), el carril embebe la pregunta (`IGeneradorDeEmbeddings`, 1000 ms, breaker), lee los códigos de permisos
del actor de `IConsultasIdentity` y `ConsultasDeAyuda` corre **una** sentencia: generación activa, mismo modelo y
dimensión, predicado de permisos del módulo y del artículo **antes** de ordenar, mejor fragmento por artículo,
piso de `calibracion-ayuda.json` y los tres mejores, con `statement_timeout` local a la transacción. Sin índice
listo o sin entrada de calibración, con el runtime caído, con timeout, con el breaker de embeddings abierto o
con una falla de la consulta el carril se **omite** y el turno sigue por el carril SQL. Todo lo demás termina
ahí: una lista (`respondida`, token de retroalimentación) o el texto fijo «No encontré un artículo de ayuda sobre
eso» (`no_contestable`, sin token); en los dos casos cero llamadas al modelo y sin cupo. El texto de la lista se
copia del snapshot (`TextoDeAyuda`): un marco fijo, el texto literal del primer artículo según el tipo de su mejor
fragmento; los otros candidatos viajan sólo en `ayuda.articulos` y el cliente los lista una vez, como enlaces. El hilo guarda la última lista servida (`UltimaListaDeAyuda`) para
«Ninguno me sirve» (que vuelve a contestar la pregunta por el carril SQL y registra la causa `ayuda_descartada` sólo si el hilo la tiene); un fallo `sin_articulo` guarda la pregunta sin artículos para «Buscar en los datos». Los logs llevan resultado,
tipo del mejor fragmento, puntaje redondeado y milisegundos; nunca la pregunta ni nada de un artículo oculto.

**«Más detalle»** (`CarrilDeDetalle`, `InstruccionesDelDetalle`, `RenderizadorDeArticulo`, `DetectorDeAbstencionDelDetalle`; sin flag). `CapaConversacional` lo resuelve en la rama de acciones de ayuda, después de decidir si hay modelo: sin
modelo (cupo, tope, mantenimiento, breaker) el turno es `servicio_degradado` con cero llamadas y la lista del hilo queda
intacta. Con modelo, `CarrilDeDetalle` sirve el artículo sólo si `UltimaListaDeAyuda` lo contiene y
`IConsultasDeAyuda.EsVisibleAsync` (el mismo `PredicadoDePermisos` de la búsqueda, con los permisos que identidad tiene
ahora) lo confirma; un artículo nunca listado, un hilo vencido, una visibilidad perdida y una falla de esa consulta
terminan en **la misma** respuesta sin llamada (`detalle_no_disponible`, texto fijo del carril de ayuda). Después hace
**una** llamada por el `IProveedorDeModelo` del turno (misma cadena: techo, breaker, compuerta, medidor): prefijo estable
`InstruccionesDelDetalle` (el texto de la corrida C del spike, byte a byte; un test fija su SHA-256), mensaje con la pregunta
original y el artículo como texto plano determinista, temperatura 0, esfuerzo mínimo y salida acotada a
`Ayuda:TopeDeTokensDelDetalle`. La salida que contiene la frase de abstención, normalizada, se reemplaza por la oración fija
«Este artículo no responde esa pregunta.»; una salida cortada en el tope o vacía se trata igual, con la causa
`generacion_cortada` o `respuesta_ininteligible`. El registro usa el carril de siempre para un turno con llamadas y la categoría
`ayuda_detalle` lo separa. Los logs llevan sólo el desenlace y los milisegundos: nunca la pregunta, el texto del
artículo ni la salida del modelo. El detalle no pasa por el enmascarador: el texto del artículo es contenido público del Centro de
ayuda y la pregunta viaja como en la generación y la redacción.

**Activo sólo con una calibración que coincida.** El carril exige en `calibracion-ayuda.json` una entrada para el modelo, la
dimensión y la regla de fragmentos. El archivo trae la de `BAAI/bge-m3` (piso 0,469, producida por `--calibrar-ayuda` el 2026-12-02
contra el runtime real): con ese modelo configurado y el servicio de embeddings levantado, el carril corre. Con otro modelo, otra
dimensión u otra regla queda omitido con el motivo `SinCalibracion`, aunque el índice ya esté construido. No hay ninguna bandera que
lo prenda o lo apague.

**Qué no rompe el arranque:** runtime caído o ausente, extensión `vector` sin instalar (tablas ausentes),
calibración sin entrada y un recurso embebido mal formado dejan el índice "no disponible" con su motivo y un
log estructurado; ninguno lanza. `--validar-recursos` parsea el snapshot y la calibración y falla con el
motivo si alguno está mal formado.

## Evaluación

La métrica primaria del proyecto —corrección con abstención— se mide con el
evaluador de [`backend/eval/`](../../eval/README.md). El carril de ayuda tiene su propio eje
(`--ayuda`, `--calibrar-ayuda`, `--detalle-ayuda`; ver «El eje de ayuda» en ese README), con su dataset,
su sello y su línea de base, que no toca los sellos de los ejes del carril SQL.

Está partido en dos por **qué cuesta dinero**: `ArsDocendi.Evaluacion.Nucleo` está
en la solución y tiene tests en el CI; el ejecutable, que es lo único que
instancia un proveedor real, está fuera, con un guard adentro que falla si vuelve
a entrar.

**Al agregar un ejemplo al catálogo** de este módulo, un test verifica que no
choque con ninguna pregunta del dataset de capacidad. Si chocara, la métrica
mediría cuán bien el sistema reproduce ejemplos que ya vio.

## Dependencias

`ArsDocendi.Shared` y su propio `.Contracts`, que implementa para que el Host lea
la auditoría de administración y el modo mantenimiento sin SQL directo (ver
[Modules.Asistente.Contracts/README.md](../Modules.Asistente.Contracts/README.md)).
No referencia ningún otro módulo ni `Contracts` ajeno: esas aristas llegan con el
carril determinista de API. El carril de ayuda no agregó ninguna: lee identidad por
`IConsultasIdentity` (`ArsDocendi.Shared`) y el contenido del Centro de ayuda por un snapshot
embebido, no por el frontend ni por otro módulo.

Paquetes: `Anthropic` para el proveedor cloud y `Npgsql` para las conexiones de
migración y de solo lectura. No declara EF Core ni MediatR: el módulo no tiene
entidades ni `DbContext`.

## Schema PostgreSQL

El asistente **lee** los schemas de otros módulos a través de dos roles de solo
lectura, con privilegios enumerados columna por columna, y **escribe** un schema
propio, `asistente`, con sus dos registros, la tabla de retroalimentación, las
tres del historial de conversaciones y su auditoría de soporte, y las siete de
administración de uso —trece tablas que no se cruzan entre sí. Las trece las
escribe la conexión dueña y sus propios roles de lectura las tienen revocadas
enteras, sin ningún `GRANT` propio que declarar: todas heredan la denegación
del schema.

**`hilo_historico`/`turno_historico` son, a propósito, actor-vinculadas — a
diferencia de `registro_analitico`/`registro_operativo`.** Son telemetría de
privacidad distinta: los dos registros existen para NO poder responder «quién
preguntó qué»; el historial existe exactamente para poder responderlo, para su
propio dueño y para un lector de soporte permisionado y auditado. Nunca
referencian a los otros tres —ni al revés—, para no reabrir por otro lado el
cruce que separar los dos registros existe para impedir.

**`auditoria_acceso_historial` no lleva clave foránea hacia `hilo_historico`, a
propósito**: la fila de auditoría tiene que sobrevivir a que el propio dueño
borre esa conversación (borrado permanente, sin papelera). Sin FK, un id que ya
no existe sigue siendo una fila de auditoría perfectamente legible.

**Lectura de `comisiones`.** Cuatro de las cinco tablas del snapshot de Guaraní se
conceden a los dos roles (`011_asistente_grants_dominios.sql`, columna por columna; `sga_importaciones`
queda denegada). La RLS (`ENABLE`, predicado `comisiones.ver` sin ámbito) y los `COMMENT ON`
son migraciones de Designaciones, que es el dueño del schema; el `GRANT` corre después.
Ver BR-asistente-010.

**Lectura de `aulas`.** La única tabla del schema, `aulas.solicitudes_reserva`, se concede
entera a los dos roles (`011_asistente_grants_dominios.sql`); la RLS (`ENABLE`, `aulas.aprobar` todas /
`aulas.solicitar` las propias) y los `COMMENT ON` son migraciones de Aulas
(`RlsAsistenteSolicitudesAulas`, `ComentariosAsistenteSolicitudesAulas`). Ver BR-asistente-011.

El DDL vive en `database/asistente/*.sql` y se embebe como recurso de **este**
assembly, igual que `database/designaciones/*.sql` en su módulo.
`MigradorAsistente` lo ejecuta en el arranque `--migrate`, **último** de todos los
migradores: los `GRANT` necesitan que las tablas de `identity` y `designaciones`
ya existan.

No usa EF Core. El módulo no tiene entidades de dominio, así que no hay nada que
versionar con un historial de migraciones; los scripts convergen por construcción y
re-ejecutarlos no cambia nada.

**Convergir no es lo mismo que no fallar, y la diferencia costó un defecto.** Un
`CREATE TABLE IF NOT EXISTS` contra una base que ya tiene la tabla es un no-op: una
columna agregada al `CREATE` no aparece nunca ahí. Por eso toda columna que se sume
después de que la tabla exista va **en los dos lugares** —el `CREATE TABLE` y un
`ALTER TABLE ... ADD COLUMN IF NOT EXISTS`—, que es la única forma que el guard de
arquitectura permite: agrega lo que falta, no toca lo que está y no depende del
orden. `DROP`, `RENAME` y `ALTER COLUMN ... TYPE` siguen prohibidos.

Y si alguien se olvida del ALTER, `MigradorAsistente` **no deja arrancar**: después
de aplicar los scripts verifica contra `information_schema.columns` que estén todas
las columnas que el registro escribe, y falla nombrando la que falta. Sin esa red, la
columna faltante hace reventar el `INSERT` del registro en cada turno, el escritor se
traga el fallo para no tumbar el servicio y el registro deja de guardar en silencio.

Los archivos corren en orden y el orden importa: `001_asistente_grants.sql`
concede la lectura (está protegido en `database/migraciones-protegidas.json`: lo que se
sume después, comisiones, aulas y `portal.proyectos`, va en
`011_asistente_grants_dominios.sql`, que `MigradorAsistente` aplica justo después); `002_asistente_registros.sql` crea el schema propio y se lo
revoca a los dos roles —para revocar un schema, primero tiene que existir—;
`003_asistente_retroalimentacion.sql` crea la tabla de retroalimentación **después**,
porque su clave primaria es una FK hacia `registro_analitico`; y
`004_asistente_historial.sql`/`005_asistente_auditoria_soporte.sql` crean las tres
tablas del historial y su auditoría, sin necesidad de orden relativo a la
retroalimentación —no hay ninguna FK entre ellas—. Ninguna de las tres necesita
revocar nada por su cuenta: la denegación del schema completo ya las cubre.

`006_asistente_administracion.sql` suma las siete tablas de administración de
uso (asistente-administracion-de-uso): `presupuesto_rol`, `presupuesto_usuario`,
`tope_organizacional`, `consumo_organizacional_mensual`, `tabla_de_precios`,
`modo_mantenimiento` (fila única) y `auditoria_administracion` (append-only), más
`acceso_usuario_revocado` y la columna `presupuesto_rol.acceso_habilitado`
(asistente-acceso-granular: el acceso operativo por rol, que un administrador
puede quitarle a un usuario puntual pero nunca darle). Igual que el resto, sin necesidad de orden relativo a las anteriores y sin
ningún `GRANT` propio. Ver «Administración de uso» más abajo y
[docs/architecture/data-model.md](../../../docs/architecture/data-model.md).

`database/asistente/manifiesto-privilegios.json` es la fuente de verdad de qué se
concede. Un test lo compara contra los privilegios efectivos de la base en tres
direcciones: si alguien agrega una tabla o cambia un `GRANT` sin tocar el
manifiesto, el CI falla.

Los `COMMENT ON` de las tablas y columnas legibles viven en el DDL de **cada
módulo dueño** —`database/identity/013_*.sql` y
`database/designaciones/010_*.sql`—, por el mismo criterio con que las policies RLS
viven en el de `designaciones`. No son documentación: el proveedor de esquema los
lee del catálogo y los pone en el prompt, así que una columna sin comentar le llega
al modelo como un nombre pelado y un tipo.
