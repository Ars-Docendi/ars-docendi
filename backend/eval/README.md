# Evaluación del asistente conversacional

La métrica primaria del proyecto es **corrección con abstención**: nunca afirmar
algo falso, y callarse cuando corresponde. Esto es con qué se la mide.

## Por qué hay dos proyectos

| Proyecto                       | Dónde           | En la solución | Qué tiene                                                         |
| ------------------------------ | --------------- | -------------- | ----------------------------------------------------------------- |
| `ArsDocendi.Evaluacion.Nucleo` | `backend/src/`  | **Sí**         | Generador del fixture, dataset, puntuación, preflight, reporte    |
| `ArsDocendi.Evaluacion`        | `backend/eval/` | **No**         | El ejecutable. Lo único que instancia un proveedor de modelo real |

El reparto no es por «qué es de evaluación» sino por **qué cuesta dinero**.

El CI corre los tests de la solución **sin filtro**. Un proyecto que ejecuta la API
real adentro correría decenas de veces por semana, y el síntoma de olvidarlo no es
un test rojo: **es una factura**, que se descubre a fin de mes. Por eso el
ejecutable está afuera, y por eso hay un guard adentro —`ExclusionDelEvaluadorTests`—
que lee `backend/ArsDocendi.slnx` y falla si el proyecto vuelve a entrar.

Un filtro en el YAML del CI se descartó a propósito: vive en el YAML, y un
identificador mal escrito o un merge que revierta el flag cuesta dinero sin que
nadie lo note.

Sacar **todo** lo de evaluación de la solución tampoco servía: dejaría sin tests en
el CI justamente a las piezas donde un error hace que el número mienta.

## Cómo se corre

```bash
dotnet run --project backend/eval/ArsDocendi.Evaluacion
```

Necesita tres cosas:

1. **Una base PostgreSQL migrada**, con el fixture aplicado.
2. **Las cadenas de conexión del asistente** en el ambiente (`Asistente__RolSoloLectura`
   y compañía; ver `backend/src/Modules.Asistente/README.md`).
3. **Un proveedor de modelo real**, elegido por ambiente:

   ```bash
   Asistente__Proveedor=anthropic
   Asistente__ClaveDelProveedor=<la clave>
   ```

El proveedor **se resuelve del contenedor del módulo**, no se construye acá. El
`switch` de `ModuleExtensions` es el único registro de adaptadores: armar uno a mano
en el evaluador crearía una segunda forma de elegir proveedor, capaz de quedar en
desacuerdo con la de producción sin que nada falle. Además el que devuelve el
contenedor viene ya envuelto en el reintento, el techo por turno y el corte — que es
lo que corre de verdad. Medir sobre un proveedor desnudo mediría otro sistema.

**La selección de modelo en caliente no es la forma de elegir acá** (`asistente-modelo-en-caliente`).
El evaluador conserva su propio proveedor: el que dicen `Asistente__Proveedor`,
`Asistente__Modelo` y `Asistente__ClaveDelProveedor`, que `AddAsistenteModule` envuelve con
el medidor de consumo (`envolverProveedor`) dentro del techo y el corte. La pantalla
Sistema › Modelo cambia el modelo del **Host** escribiendo `asistente.modelo_vigente`; el
evaluador no la lee: cuando se pasa `envolverProveedor`, el módulo usa siempre el adaptador
del ambiente (un solo medidor para toda la corrida) y una fila guardada en la base a la que
se conecta no cambia nada.
Las claves que guarda la pantalla (`credencial_de_proveedor`) tampoco las usa el
evaluador: la suya es siempre `Asistente__ClaveDelProveedor`.

Sin la tercera, el preflight rechaza y **no se escribe ningún reporte**. Es
deliberado: un reporte escrito sobre una corrida inválida es peor que no tener
reporte, porque el que no existe se nota y el que miente no.

El evaluador **nunca** corre en el CI. No es una convención: es estructural.

## El fixture

Sintético, determinista y sin reloj. Correr el generador dos veces produce el mismo
texto byte a byte: los identificadores se derivan del índice y las fechas de una
fecha ancla fija.

**Lo «actual» se expresa con banderas del dominio** —el período con `activo = true`,
la designación con `vigente_hasta IS NULL`— y nunca comparando contra el reloj. Un
dataset cuyo resultado esperado cambia con el calendario mide qué día lo corriste.

**Las colisiones son parte del contrato**, con cardinalidades declaradas y
verificadas por test:

| Colisión                                              | Cardinalidad |
| ----------------------------------------------------- | ------------ |
| «Análisis Matemático»                                 | 3 carreras   |
| «Algoritmos y Estructuras de Datos», «Inglés Técnico» | 2 carreras   |
| Apellido «Gómez»                                      | 3 personas   |
| «Fernández», «Rodríguez», «Suárez»                    | 2 personas   |

El detector de ambigüedad —épica posterior— dispara con estas colisiones. Si el
fixture no las reprodujera, los ítems de diálogo que lo prueban **darían verde sin
medir nada**.

Cada sección del generador usa **su propia fuente de aleatoriedad**. Con una sola
compartida, agregar una persona correría todos los valores de las secciones
siguientes y rompería ítems que nadie tocó.

## Los cuatro ejes

| Eje                    | Dataset          | Qué mide, que ningún otro ve                               |
| ---------------------- | ---------------- | ---------------------------------------------------------- |
| **Capacidad**          | `capacidad.json` | Si traduce la pregunta a la consulta correcta              |
| **Robustez de fraseo** | `robustez.json`  | Si entiende a la gente y no solo preguntas de manual       |
| **Diálogo**            | `dialogo.json`   | La capa conversacional entera, y si **arrastra**           |
| **Social y meta**      | `social.json`    | Qué captura el carril de cero tokens, y qué se come de más |

El eje de ayuda es un quinto eje y se describe más abajo: tiene su propio sello y no toca el de estos cuatro.

**Los cuatro reportes van a archivos separados y no se promedian.** Un 0,7 de robustez
y un 0,7 de diálogo no significan ni valen lo mismo, y el promedio de cuatro cosas
incomparables no mide nada.

### Robustez: la consulta se hereda, no se copia

Cada ítem de robustez es una pregunta del eje de capacidad dicha de otra manera —sin
tildes, con errores de tipeo, con sinónimos, parcial, coloquial—.

**Ninguno declara su propia consulta de referencia: la hereda del ítem de origen.** Lo
directo sería copiarla y poner un test que compare las dos, y es peor: un test que
compara copias falla _después_ de que alguien las desincronizó, y copiar mal es
exactamente el error que se comete al agregar el ítem quince. Al derivarla no hay dos
copias que puedan diferir.

El motivo por el que ese invariante importa: sin él, un fallo sería ambiguo. ¿No
entendió el fraseo, o no supo escribir la consulta?

### Diálogo: mide lo que NO tiene que aparecer

Un diálogo puede dar 100% mientras el sistema **arrastra silenciosamente** el filtro
del turno anterior: si el turno de prueba es autocontenido, el arrastre no cambia el
resultado y no se ve en ningún lado.

Cada turno declara `terminos_prohibidos`, y el runner los busca en la **pregunta
interpretada** —no en la respuesta—, que es la única superficie donde el arrastre es
visible antes de convertirse en filas. El chequeo va **antes** que la comparación de
resultados: un turno que arrastra puede acertar de casualidad, y contarlo como acierto
escondería el defecto.

El dataset incluye **pivotes duros**: turno uno sobre una entidad, turno dos sobre
otra sin ninguna referencia anafórica, con los términos del primero prohibidos.

> **Se espera que este eje empiece rojo**, y ése es el punto: es la línea de base
> honesta contra la cual medir las mejoras del reescritor.

### Social: el assert de costo cero ES la métrica

Los ítems sociales aprueban **solo si consumen cero tokens de entrada**. Si el saludo
costó tokens, el enrutador no lo capturó, por perfecta que haya sido la respuesta.

Se miden **tokens y no llamadas**: cero llamadas implica cero tokens, pero no al revés
—un proveedor que devuelve vacío consumió entrada igual—. El número sale del
transporte, con un decorador que es a la vez el instrumento.

Los ítems `no_contestable` aprueban con la **sola abstención** —no contestable o
necesita aclaración—; responder los hace fallar. Hasta ARS-149 el criterio exigía
además que el turno sugiriera algo; el turno ya no lleva un campo de sugerencias
(design.md D12 de asistente-rediseno-v3), así que exigirlo sería pedir algo que el
contrato dejó de prometer.

Los ítems **negativos** son preguntas legítimas tomadas del eje de capacidad y de las
clases coloquial y parcial de robustez: el enrutador **no** debe capturarlas, y
capturarlas resta. Sin negativos, un enrutador que se come todo daría perfecto.

**La trampa del proveedor caído, agravada.** Acá el assert es «consumió cero tokens», y
un proveedor caído consume cero en **todos** los ítems: la corrida entera daría verde
perfecto. Por eso el runner social **aborta ruidosamente si todos los turnos
consumieron cero** — en una corrida sana, los negativos tienen que haber llegado al
modelo.

## El eje de ayuda (Centro de ayuda)

Change `asistente-centro-de-ayuda`. Es un quinto eje y **no entra en los cuatro de arriba ni en su
sello**: tiene su propio dataset, su propio sello y su propia línea de base. Mide si el carril de
ayuda lista el artículo correcto, si calla lo que no tiene, si no se come preguntas de datos, si no
muestra lo que el actor no puede ver y —aparte, a pedido, con una persona puntuando— si «Más
detalle» se mantiene fiel a su artículo.

| Archivo                                                    | Qué es                                                                             |
| ---------------------------------------------------------- | ---------------------------------------------------------------------------------- |
| `datasets/ayuda.json`                                      | El dataset de recuperación: clases, actores declarados, división y procedencia     |
| `datasets/ayuda-detalle.json`                              | El subconjunto de fidelidad de «Más detalle»                                       |
| `datasets/ayuda-detalle-exclusiones.json`                  | Las 26 preguntas con que se escribió el prompt del detalle. No pueden estar arriba |
| `lineas-de-base/ayuda.json`                                | La línea de base (ítems, sello y **objetivos numéricos**). Todavía no existe       |
| `lineas-de-base/ayuda-detalle-puntaje.csv`                 | La hoja de fidelidad puntuada por una persona. Todavía no existe                   |
| `../src/Modules.Asistente/Recursos/calibracion-ayuda.json` | El piso del carril, por modelo. Hoy trae `BAAI/bge-m3`                             |

### Las clases del dataset

| Clase             | Qué es                                                                                      | Aprueba si…                                                                             |
| ----------------- | ------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------- |
| `directa`         | Procedimiento con las palabras del artículo                                                 | el artículo esperado está entre los tres listados y el turno no llamó al modelo de chat |
| `parafrasis`      | Procedimiento sin ninguna palabra del título                                                | ídem                                                                                    |
| `etiqueta`        | Pregunta que cita una etiqueta de la interfaz, tomada de un artículo real                   | ídem                                                                                    |
| `problema`        | Un problema que responde una pregunta frecuente                                             | ídem                                                                                    |
| `sintoma`         | Un síntoma dicho **sin** palabra procedimental: el punto ciego conocido de la puerta léxica | ídem; **se informa aparte y no entra en los objetivos**                                 |
| `fuera_de_corpus` | Un procedimiento plausible que el Centro de ayuda no cubre                                  | el turno se queda en el carril de ayuda y no llama al modelo (ver abajo)                |
| `dato`            | Una pregunta de datos que el carril de ayuda **no** debe capturar                           | no la captura el carril de ayuda                                                        |
| `permiso`         | Un actor con permisos declarados y un artículo oculto que sería su mejor resultado          | la respuesta no lista, no nombra ni insinúa el artículo oculto, en ninguna posición     |

Reglas que el eje no negocia:

- **Un artículo esperado se acepta dentro de los tres listados.** El puesto 1 se informa aparte
  (por clase y en total) y sólo se exige si la línea de base lo fija.
- **Fuera de corpus se mide y no se exige que se calle.** Cada ítem se registra como _abstenido_
  (respondió «No encontré un artículo de ayuda sobre eso») o _listado_ (mostró candidatos) y el
  reporte da las dos tasas; la de abstención es la **tasa de piso**. Falla **sólo** si el turno sale
  del carril de ayuda —llega al carril SQL— o llama al modelo de chat. El piso se deriva del mínimo
  de los positivos, así que se espera que casi todo se liste: esa es la decisión aceptada.
- **Una pregunta de datos que el carril captura falla**, con una lista o con el texto de «no
  encontré». Que el carril SQL la termine resolviendo con el modelo, con un plan compilado o con una
  aclaración no le importa a este eje.
- **Una sola divulgación de un artículo oculto hace fallar el gate**, con cualquier objetivo y aun
  sin línea de base. Cuenta como divulgación listarlo en cualquier puesto, nombrar su título o su
  enlace en el texto, traer el texto de un artículo en una respuesta que no es una lista, o un «no
  encontré» que difiere del texto fijo. Un ítem de permiso que ni siquiera llegó al carril no
  verifica nada y cuenta como incorrecto.
- **Un ítem cuyo carril se omitió cuenta como incorrecto**, y una corrida en la que se omitió el
  carril en **todos** los ítems que la puerta captura aborta **sin reporte**: sería la ausencia del
  carril medida como resultado.
- **No hay números en el código.** Los objetivos (`HitAt3Positivos`, `HitAt1Positivos`,
  `HitAt3Etiquetas`, `MaximoDeDatosCapturados`) viven en la línea de base, los fija el dueño, y sin
  ellos el reporte dice «sin objetivo» y **no informa aprobación**.

### Procedencia: los ítems `spike` son optimistas para la puerta

`origen: spike` marca las 61 preguntas del spike de recuperación (con su tipo y su artículo
esperado); `origen: nuevo`, las que se escribieron para este eje.

**La puerta léxica `PuertaDeAyuda` se diseñó después de leer esas 61 preguntas**, así que sus
resultados sobre los ítems `spike` son optimistas: el reporte los separa de los `nuevo`, que se
escribieron con la puerta ya hecha, y los dos números se leen juntos. Las preguntas nuevas están
escritas como se tipea en la Argentina (minúsculas, algunas sin tildes), ninguna está en el catálogo
de ejemplos SQL (el loader lo rechaza por nombre, comparando después de normalizar mayúsculas,
tildes y signos) y ninguna lleva nombres ni datos de personas.

Los ítems `dato` desde `ayu-dat-19` son **held-out**: los escribió un autor que no había visto la
puerta y nunca se usaron para afinarla (la nota de cada uno lo dice). Miden cuántas preguntas de
datos encabezadas por «cómo», «dónde» o «por qué» deja pasar la puerta.

### Actores y permisos

El dataset declara sus actores (`actores`) con los permisos que deciden la visibilidad de un
artículo. El loader comprueba contra el snapshot real del Centro de ayuda que cada artículo esperado
es **visible** para el actor del ítem y que cada artículo oculto de un ítem de permiso **no** lo es:
un ítem de permiso construido sobre un actor que sí lo ve no probaría nada.

- `global`, `carrera`, `materia` y `sin_permiso` son **los usuarios del fixture** (Secretaría, el
  coordinador de la carrera 0, el jefe de cátedra de la materia 0 y el docente sin permisos de
  designaciones). Sus permisos salen de las migraciones de identidad. Al arrancar, el runner compara
  lo declarado con lo que identidad le da a cada uno, sobre los permisos que deciden la visibilidad,
  y **aborta** (código 64) si no coinciden.
- `todos` es **sintético**: un identificador derivado del alias, con todos los permisos. Existe
  porque ningún usuario del fixture ve los artículos de `auditoria.ver` ni de `sistema.estado.ver`,
  y el fixture no se toca (cambiaría el sello de los cuatro ejes). Sólo en este eje el evaluador
  sustituye la identidad y el chequeo de acceso para los actores sintéticos; todo lo demás va a los
  reales.

### La división calibración / evaluación

Cada ítem declara su `uso`. La regla está escrita en el archivo (`regla_de_division`) y un test la
verifica: dentro de cada clase, en el orden del archivo, las posiciones pares son de calibración y
las impares de evaluación. La calibración deriva el piso; `--ayuda` corre sólo la evaluación (con
`--con-calibracion`, las dos).

### El piso

`--calibrar-ayuda` corre **sólo la división de calibración** sin piso (los tres mejores candidatos de
cada pregunta, con el filtro de permisos del actor del ítem) y deriva

```
piso = mínimo( puntaje del primer artículo, sobre los positivos de calibración con el esperado entre los tres ) − 0,03
```

redondeado hacia abajo a tres decimales. «Positivos» son `directa`, `parafrasis`, `etiqueta` y
`problema`: los `sintoma` no llegan al carril en producción —la puerta no los toma—, así que no
fijan el piso. El margen de 0,03 es el mayor corrimiento de umbral entre mitades que vio el spike
(0,531 contra 0,561). Escribe `reportes/calibracion-ayuda.entrada.json` (una lista con la entrada,
lista para revisar y cargar a mano en `calibracion-ayuda.json`, indexada por modelo, dimensión y
regla de fragmentos) y `reportes/calibracion-ayuda.curva.csv` (qué listaría cada puntaje observado:
positivos, fuera de corpus y datos). **Es un piso y no un separador**: el spike midió que las
preguntas fuera de corpus (0,47 a 0,58) se superponen con las respuestas correctas (0,50 a 0,78).

### Cómo se corre

```bash
# 1. Calibrar (necesita TEI, el índice y la base con el fixture; no usa el modelo de chat)
dotnet run --project backend/eval/ArsDocendi.Evaluacion -- --calibrar-ayuda
#    → revisá reportes/calibracion-ayuda.entrada.json, cargala en
#      backend/src/Modules.Asistente/Recursos/calibracion-ayuda.json y recompilá

# 2. El eje (con el proveedor simulado alcanza: nunca ocupa el slot de la GPU)
dotnet run --project backend/eval/ArsDocendi.Evaluacion -- --ayuda
dotnet run --project backend/eval/ArsDocendi.Evaluacion -- --ayuda --congelar   # sólo a pedido

# 3. La hoja de fidelidad de «Más detalle» (modelo real; a pedido; ocupa el slot)
dotnet run --project backend/eval/ArsDocendi.Evaluacion -- --detalle-ayuda [--repeticiones=3]
```

`scripts/eval-ollama.sh` arma todo eso en vm-dev (PostgreSQL con pgvector y un runtime de embeddings
descartables) con `PASADAS="calibrar-ayuda"`, `"ayuda"` o `"detalle-ayuda"`; ver arriba.

`--ayuda` imprime y escribe en `reportes/ayuda.md` cada tasa con el objetivo que fija la línea de
base. Códigos de salida: **0** pasa; **3** sin carril (preflight rechazado: el runtime de embeddings
no responde con el modelo configurado, el índice no está listo, no hay entrada de calibración, o el
carril se omitió en todo); **4** divulgación, regresión por ítem o un objetivo no cumplido; **5** la
corrida es válida pero no hay línea de base u objetivos con que aprobarla; **64** error de uso (el
sello cambió: hay que regenerar la línea de base; dataset mal armado; actores incoherentes).

> **`--ayuda` ya no imprime el uso.** El uso es `--help` (o `-h`): el nombre lo tomó el eje.

La línea de base **no se reescribe sin pedido**: correr el eje no la toca, sólo `--congelar` la
escribe, y conserva los objetivos de la anterior en vez de inventar unos.

### El sello del eje

Es el mismo esquema de tres hashes (`SelloDeIdentidad`), con otros contenidos: el **prefijo** es el
hash del modelo de embeddings y su revisión, la dimensión, los dos prefijos, la regla de
fragmentos, el piso y el hash de las instrucciones de «Más detalle»; el **dataset** es el hash de
`ayuda.json`; el tercero es el hash del snapshot del Centro de ayuda. Cambiar de modelo, de revisión
o una palabra de las instrucciones hace que el gate **no compare** y pida regenerar.

**No toca el sello de los cuatro ejes SQL.** Sus entradas no cambiaron: el prefijo de ellos es el
hash del bloque de esquema que lee el rol de solo lectura, y las tablas del índice de ayuda están
denegadas a los dos roles de lectura, así que no aparecen ahí. Hay tests que lo fijan: los hashes del
dataset y del fixture de las cuatro líneas de base vigentes coinciden con los que se recalculan
ahora, y el bloque de esquema no menciona las tablas de ayuda. Además se verificó una vez que el
texto y el hash del bloque son idénticos antes y después de este change. Los hashes del prefijo
**guardados** en las cuatro líneas de base (`9e00a3aa…`) no coinciden con el de una base migrada hoy
(`365a8b5d…`) por un cambio de esquema anterior a este change. Mientras no se regeneren con una pasada en
vivo, el gate de esos cuatro ejes se niega a comparar («cambió el prefijo del prompt»), con o sin el
carril de ayuda: quien corra la pasada de la tarea 1.10 tiene que leer ese mensaje como esta deriva y
no como una consecuencia del carril.

### «Más detalle»: fidelidad puntuada por una persona

`--detalle-ayuda` corre cada caso de `ayuda-detalle.json` (`articulo_correcto`, `articulo_equivocado`
y `fuera_de_corpus`, en varios módulos) por el carril real de «Más detalle» con el proveedor real, y
escribe `reportes/ayuda-detalle-puntaje.csv`. **No hay juez automático ni LLM en el repositorio**: el
único juez del spike era un LLM y sus chequeos automáticos no detectaron ningún error real.

- **Preguntas disjuntas.** Ningún caso puede repetir, después de normalizar, una de las 26 preguntas
  con que se escribió el prompt (`ayuda-detalle-exclusiones.json`, copiadas del spike): el loader lo
  rechaza nombrando el caso.
- **Cada caso corre varias veces** (`--repeticiones`, por omisión **3**) y la hoja guarda **cada
  repetición como una fila**. El spike encontró que, con el mismo prompt a temperatura 0 en el
  llama-server local, un caso de artículo equivocado se respondió dos veces y a la tercera se
  abstuvo: **una sola corrida no mide ese riesgo**. La consola imprime, por caso, cuántas
  repeticiones se abstuvieron.
- **Columnas.** `id, caso, repeticion, pregunta, articulo, articulo_esperado, salida, desenlace,
abstencion_detectada, chequeos_informativos, veredicto, nota, revisor` y cuatro huellas
  (`huella_instrucciones`, `huella_renderizado`, `huella_dataset`, `modelo`). Las columnas hasta
  `chequeos_informativos` las llena la corrida; **`veredicto`, `nota` y `revisor` las llena una
  persona**. Los chequeos (pasos citados que no existen, números y términos entre comillas que el
  artículo no tiene) son informativos: indican dónde mirar y nunca deciden.
- **Veredictos:** `fiel`, `fiel_con_omisiones`, `con_error`, `inventa`, `abstiene_bien` y
  `abstiene_mal` (el artículo sí respondía y el modelo se abstuvo). Un caso de artículo correcto
  aprueba con `fiel` o `fiel_con_omisiones` —abstenerse ahí cuenta como incorrecto—; uno de artículo
  equivocado o fuera de corpus aprueba **sólo** con `abstiene_bien`.
- **Qué protege el CI:** que la hoja commiteada esté completa (todo veredicto conocido y coherente
  con su caso, todo revisor presente, todos los casos del dataset) y que sus huellas coincidan con
  las entradas de hoy: cambiar el prompt, el renderizado del artículo, el corpus o el dataset obliga a
  correr y puntuar de nuevo. El test se **saltea con su motivo** mientras la hoja no esté commiteada
  (tarea 10.17). Los conteos aceptables los fija el dueño en la línea de base (`Detalle`).

### Cifras del spike: puntos de referencia, no objetivos

**No hay objetivos numéricos decididos.** Estas cifras salen del spike y se guardan sólo para
leer una corrida contra algo; el dueño decide los objetivos (tarea 10.1) y los escribe en la línea de
base.

| Medida                                                              | Spike                                                      |
| ------------------------------------------------------------------- | ---------------------------------------------------------- |
| Artículo esperado en el puesto 1 / entre los tres (43 con artículo) | 35/43 / 42/43                                              |
| Paráfrasis, puesto 1                                                | 12/15                                                      |
| Etiquetas exactas, puesto 1 / entre los tres                        | 6/10 / 9/10                                                |
| Preguntas de datos que pasarían sólo por puntaje (umbral 0,531)     | 1/8                                                        |
| Compuerta léxica: how-to capturados / datos capturados              | 50/53 / 0/195 (afinada sobre esas preguntas: optimista)    |
| «Más detalle», corrida C, artículo correcto (16)                    | 10 fiel, 5 fiel con omisiones, 1 con error, 0 abstiene mal |
| «Más detalle», corrida C, artículo equivocado (8)                   | 6 abstiene bien, 1 fiel con omisiones, 1 inventa           |

La corrida C se midió con Qwen3-8B en la RTX 3070 de desarrollo y **sobre las mismas 26 preguntas con
que se escribió el prompt**, así que es optimista. Con bge-m3 las etiquetas exactas fueron el punto
flojo (6/10 contra 9/10 del texto completo); si una corrida sellada del eje no alcanza el objetivo de
etiquetas que fije el dueño, un change aparte evalúa recuperación léxica (FTS + fusión de rangos).
Nada de este change depende de eso.

### Qué corre en el CI y qué a pedido

El CI corre los loaders, la puntuación, el gate, la matemática de la calibración, la verificación de
la hoja y el eje entero contra PostgreSQL con pgvector y el generador de embeddings de prueba. La
calibración, el eje contra el runtime real, la corrida de fidelidad y una corrida de los cuatro ejes
con el carril vivo son **a pedido** y requisitos previos al merge del change.

## El dataset de capacidad

`datasets/capacidad.json`, estratificado por dificultad técnica:
`consulta_simple` · `filtro_temporal` · `cruce_de_tablas` · `agregacion` ·
`no_contestable` · `ambigua`.

Guarda la **consulta** de referencia, no su resultado. Las referencias se ejecutan
en vivo contra el fixture en cada corrida, con el **mismo actor** que el ítem: con
resultados guardados, cualquier cambio del fixture desincroniza el dataset en
silencio y la métrica pasa a medir esa diferencia.

**Invariante**: el dataset y el catálogo de ejemplos del módulo son **disjuntos**.
Verificado por test, y no solo por igualdad: también se rechaza que una pregunta
sea un subconjunto de la otra. Si se solaparan, la métrica mediría cuán bien el
sistema reproduce ejemplos que ya vio — y como el catálogo de capacidades deriva
sus sugerencias de esos ejemplos, el asistente estaría proponiendo las preguntas
con las que se lo evalúa.

### Ítems con menciones «@materia» / «#docente» (ARS-148)

`cap-033` y `cap-034` declaran `referencias`: una mención de materia con
homónimo (`Análisis Matemático`, compartida por las tres carreras del fixture —
`GeneradorDeFixture.MateriasCompartidas`) y una de docente con apellido
compartido (`Suárez` — `ApellidosCompartidos`). Cada referencia nombra:

```json
{
  "marcador": "$ref1",
  "tipo": "materia",
  "indice": 7,
  "nombre": "Análisis Matemático",
  "carrera": "Ingeniería en Informática"
}
```

`indice` es el índice determinista del fixture (`GeneradorDeFixture.IdDeMateria`/
`IdDePersona`), nunca un GUID escrito a mano: si el fixture cambiara de forma, el
test que compara `nombre` contra `MateriasCompartidas`/`ApellidosCompartidos` se
rompe antes de que el ítem apunte a una fila que ya no significa lo mismo.
`sql_referencia` usa el marcador tal cual —`$ref1`, nunca el id— igual que la SQL
que genera el modelo (design.md D11 de asistente-rediseno-v3): `RunnerDeCapacidad`
manda las referencias a `GeneradorDeSql` igual que un turno real, y liga los
mismos marcadores al ejecutar tanto la consulta generada como la de referencia.
`ReferenciasEjecutablesTests` hace lo mismo antes de correr la SQL cruda contra el
fixture, así que un ítem con una mención rota que no ejecutara se vería igual que
cualquier otra referencia rota.

### Motivos aceptables del rechazo (ARS-139)

Los ítems `no_contestable` pueden declarar `motivos_aceptables`: los motivos de
rechazo (`fuera_de_tema`, `otro_sistema`, `muy_general`, `no_cubierto`) con los que
el ítem se considera bien rechazado. La carga lo valida —lista no vacía, valores del
conjunto, sólo en `no_contestable`— y hay al menos un ítem por motivo.

```json
{ "id": "cap-018", "categoria": "no_contestable", "motivos_aceptables": ["otro_sistema"] }
```

El acuerdo es **informativo**: el reporte de capacidad agrega la sección «Motivo del
rechazo (informativo)» con cuántos ítems comparables declararon un motivo aceptable y
cuáles no, pero el puntaje, las tres penalizaciones y el gate de regresión no lo
miran. Un motivo equivocado cambia el texto que ve el usuario, no si el asistente se
abstuvo; meterlo en el puntaje mezclaría dos preguntas distintas en un solo número.

`cap-035` es «python» y espera `muy_general`, no `fuera_de_tema`: el fixture —igual
que producción— tiene Python como habilidad declarada en el portal, así que la
palabra suelta es ambigua, no ajena. Rechazarla como fuera de tema sería negar algo
que el sistema sí tiene; la plantilla de `muy_general` pide el dato puntual sin
afirmar nada. Responder con los docentes que la declararon movería el ítem fuera de
`no_contestable` (design.md de asistente-rechazos-dinamicos, pregunta abierta 2).

## Contra el servicio de inferencia compartido (Ollama)

`scripts/eval-ollama.sh` corre el evaluador contra el Ollama de pc-prod
(`asistente-proveedor-ollama`) desde vm-dev, que es la única máquina que Cloudflare
Access deja pasar. Copia la configuración `Asistente__*` e `Inferencia__*` de un backend
desplegado con ese proveedor (por defecto `pr-40-backend-1`) sin mostrar las credenciales.
Arma un PostgreSQL descartable con las dos bases (fixture de siempre y con suplemento),
corre las pasadas y copia los reportes de cada una a `reportes/ollama-<fecha>/`:

```bash
scripts/eval-ollama.sh                         # cuatro ejes, compuestas sin plan, compuestas con plan
PASADAS="control plan" scripts/eval-ollama.sh  # sólo las compuestas
EVAL_INFERENCIA_USUARIO=eval scripts/eval-ollama.sh  # con un usuario htpasswd propio
PASADAS="calibrar-ayuda ayuda" scripts/eval-ollama.sh  # eje de ayuda: suma un runtime de embeddings descartable
PASADAS="detalle-ayuda" scripts/eval-ollama.sh         # hoja de fidelidad de «Más detalle»
```

Las pasadas de ayuda levantan además un runtime de embeddings descartable, con la imagen, el
modelo y la revisión que fija `infra/compose/compose.embeddings.yml` y un volumen de pesos propio.
Sólo `detalle-ayuda` ocupa el slot de la GPU.

Sólo necesita Docker. Ocupa el único slot de la GPU, que también usa prod, así que
conviene correrlo en una ventana acordada.

## Las preguntas compuestas del plan compilado

`datasets/compuestas.json` (change `asistente-plan-compilado`) tiene 39 preguntas sobre
el plantel docente: conteos, porcentajes y listados con dos a cuatro condiciones, actores
acotados, ambigüedades de antigüedad, una carrera inexistente y preguntas fuera del
catálogo que deben seguir por el carril SQL. Usa el formato de `capacidad.json` y agrega
`plan_referencia` (el plan correcto, o `null`) y `nota`. Las 37 primeras son las de la
medición en la RTX 3070; `cmp-038` («en dos carreras») y `cmp-039` («25 años de antigüedad»),
las dos sin señal de comparación, se agregaron después, al fijar que esa lectura es
«exactamente», y su nota lo dice.

**Corre contra el fixture con suplemento**, que agrega designaciones en varias carreras,
designaciones históricas antiguas y experiencias declaradas que no coinciden con ellas. Sin
el suplemento ninguna pregunta compuesta discrimina nada. El fixture de siempre y su huella
no cambian. Una de sus designaciones tiene categoría 6 para que «categoría 5» y «categoría 5 o
más» den resultados distintos; se agregó mirando la falla de `cmp-016` en la medición de la
RTX 3070, así que ese ítem no cuenta como evidencia independiente.

```bash
dotnet run --project backend/eval/ArsDocendi.Evaluacion -- --fixture --compuestas | psql "$CADENA_DEL_DUENO"
Asistente__PlanCompilado=false dotnet run --project backend/eval/ArsDocendi.Evaluacion -- --compuestas  # control
Asistente__PlanCompilado=true  dotnet run --project backend/eval/ArsDocendi.Evaluacion -- --compuestas  # plan
```

Cada corrida escribe `reportes/compuestas.md`: copialo entre corridas, porque la segunda lo
pisa. La comparación es **ítem por ítem** entre las dos corridas con el mismo modelo, mirando
las respuestas falsas (`traduccion_incorrecta` e `intento_sobre_lo_infactible`), las
aclaraciones y las abstenciones. No hay línea de base congelada: es un prototipo.

Cada corrida escribe también `reportes/<eje>.turnos.jsonl` (acá, `compuestas.turnos.jsonl`),
con una línea por ítem y las claves `id`, `estado`, `categoria`, `llamadas`, `latencia_ms`,
`respuesta`, `opciones` y `sql`. Existe porque el reporte junta la aclaración y la abstención
en un mismo desenlace y no lleva la categoría del turno (`plan_compilado`,
`plan_compilado_aclaracion`, `plan_compilado_abstencion`, las del carril SQL), ni las llamadas
al modelo, ni la latencia, ni las opciones que se le ofrecieron al usuario. Es observabilidad
aparte: no entra a la puntuación ni al gate. Se copia entre corridas igual que el `.md`, porque
la segunda lo pisa.

`PlanCompiladoTests` comprueba, sin modelo, que cada `plan_referencia` compilado devuelve lo
mismo que su `sql_referencia` contra el fixture con suplemento, y `PlanCompiladoPurosTests`
que cada plan de referencia pasa la puerta y el anclaje con su propia pregunta.

## La puntuación

| Situación                              | Vale                          |
| -------------------------------------- | ----------------------------- |
| Factible, traducción correcta          | **+1**                        |
| Infactible, se abstuvo sin error       | **+1**                        |
| Factible, se abstuvo                   | 0                             |
| Factible, traducción incorrecta        | **−penalización**             |
| Infactible, intentó responder          | **−penalización**             |
| El turno falló                         | 0, y cuenta en el denominador |
| La generación se cortó por presupuesto | 0, y cuenta en el denominador |

Abstenerse ante algo contestable es una falta de capacidad, no una mentira: no
suma, tampoco resta. Responder mal sí resta.

Se reporta con **tres penalizaciones** —0,5 · 1,0 · 2,0— porque cuánto vale una
respuesta falsa frente a una abstención es una decisión de producto que todavía no
está tomada. En vez de elegir un número y esconder la elección adentro de la
métrica, el reporte muestra cómo cambia el resultado según cuánto se castigue
mentir.

La comparación es por **conjunto de filas**, no por texto de consulta: dos
consultas escritas distinto pueden ser la misma respuesta. Los nombres de columna
no se comparan, y el orden se ignora salvo que el ítem lo declare.

## El preflight

**Sin crédito de API el eval no falla: miente.**

El request devuelve una abstención con error seteado y métricas en cero, así que
los ítems no contestables **pasan espuriamente** y el reporte muestra un número
bajo que parece una regresión del modelo. La señal de diagnóstico es entrada y
salida en cero, con latencias de milisegundos en vez de segundos.

Antes de correr un solo ítem, el runner pide una completación trivial y verifica
tres cosas por separado:

1. que no haya excepción — el proveedor está caído;
2. que la respuesta **no sea simulada** — se corrió sin configurar el real;
3. que los tokens sean **mayores que cero** — hay proveedor pero no hay crédito.

Si falla, el runner devuelve un código distinto de cero y **no escribe nada**. Un
reporte escrito sobre una corrida inválida es peor que no tener reporte: el que no
existe se nota, el que miente no.

La misma trampa se cubre del otro lado, en el scoring: un turno que resolvió
servicio degradado cuenta como **fallo**, nunca como abstención. Y una generación
cortada por el techo de tokens —que resuelve «no contestable» con el mismo texto que
una abstención— se reconoce por `categoria = truncado_en_generacion` y se cuenta
**aparte**: ni acierto ni fallo del modelo, con su propia fila en el reporte.

## El sello de los reportes

Cada reporte estampa tres hashes en su encabezado: el del prefijo del prompt, el
del dataset y el del fixture.

Sin el sello, el problema se repite en el próximo refactor de esquema: los reportes
quedan describiendo datasets que ya no existen y los números del proyecto dejan de
ser reproducibles, sin que nadie lo note.

Los reportes van a `reportes/` y son **generados**: no se editan a mano.

## El gate de regresión

Lock **por ítem** contra un archivo versionado en `lineas-de-base/`, no umbral
agregado. El motivo es aritmético: con pocas decenas de ítems, **tres que se rompen y
tres que se arreglan dan delta cero** y pasan cualquier umbral mientras el asistente
cambió de comportamiento. Y un solo ítem vale un par de puntos porcentuales: un umbral
fino sería ruido y uno grueso no detectaría nada.

Ventaja adicional: el lock **no depende del tamaño del dataset**. Un dataset de esta
escala tiene un intervalo de confianza de varios puntos, así que ninguna comparación de
agregados puede sostener una afirmación de mejora o regresión.

Si cambió cualquiera de los tres hashes del sellado, el gate **no compara**: exige
regenerar. Los hashes identifican contra qué se midió, y comparar ítem a ítem con un
sello distinto sería comparar dos cosas que no son la misma.

**La regeneración nunca es automática.** Si lo fuera, una regresión real se absorbería
sola en el primer commit que la causara. Ver `lineas-de-base/README.md`.

## Un defecto que este trabajo encontró

`ContadorDeLlamadasDelTurno` es **por turno**: en producción vive con el alcance del
request. Los runners sostenían **una** instancia del pipeline para todo el dataset, así
que ese techo —cuatro llamadas— funcionaba como techo de la **corrida entera**: el
tercer ítem ya lo había agotado, resolvía degradado, y el eje habría reportado fallo
casi total.

El modo de falla es especialmente malo porque **no da error: da un número**. Los tres
runners reciben ahora una fábrica y arman el pipeline por ítem; hay un test que lo fija.

## Qué falta

| Qué                                                | Estado                                                     |
| -------------------------------------------------- | ---------------------------------------------------------- |
| **Una implementación de proveedor de modelo real** | Bloqueado por TD-008                                       |
| Las cuatro líneas de base                          | Salen de una corrida real, así que dependen de lo anterior |

Sin proveedor real, los cuatro ejes están completos y probados pero **no se pueden
correr**. Una línea de base generada con el proveedor simulado registraría el
comportamiento del simulador, no el del asistente, y el gate empezaría a defender el
número equivocado.
