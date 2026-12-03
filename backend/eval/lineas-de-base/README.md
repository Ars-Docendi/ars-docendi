# Líneas de base del gate de regresión

Un archivo por eje, con el **veredicto de cada ítem** de la corrida que se tomó como
referencia, más los tres hashes del sellado.

## Por qué lock por ítem y no un umbral

Con pocas decenas de ítems puntuados, **tres que se rompen y tres que se arreglan dan
delta cero** y pasan cualquier umbral, mientras el asistente cambió de comportamiento.
Y un solo ítem vale un par de puntos porcentuales: un umbral fino sería ruido y uno
grueso no detectaría nada.

Ventaja adicional: el lock **no depende del tamaño del dataset**. Un dataset de esta
escala tiene un intervalo de confianza de varios puntos, así que ninguna comparación de
agregados puede sostener una afirmación de mejora o regresión. El lock esquiva el
problema en vez de intentar resolverlo creciendo el dataset.

## Cuándo se regenera

**Nunca automáticamente.** Si regenerar fuera un efecto de correr el eje, una regresión
real se absorbería sola en el primer commit que la causara y el gate no detectaría nada
nunca.

Se regenera a mano, y el diff del archivo es lo que se revisa:

- Cuando cambió el **dataset** (se agregaron o editaron ítems).
- Cuando cambió el **prefijo del prompt** (se tocó el esquema o las instrucciones).
- Cuando cambió el **fixture**.
- Cuando una regresión se acepta a propósito, con el motivo en el mensaje del commit.

En los tres primeros casos el gate **se niega a comparar** y lo pide él mismo: los
hashes identifican contra qué se midió, y comparar ítem a ítem con un sello distinto
sería comparar dos cosas que no son la misma.

## Qué cuenta como «pasaba»

Solo los dos aciertos: traducción correcta y abstención correcta.

La abstención sobre algo contestable **no** cuenta como pasar —es una falta de
capacidad, aunque no reste puntos—, así que un ítem que va de «tradujo bien» a «se
abstuvo» **es** una regresión y el gate la ve.

## Cómo se congela

```bash
dotnet run --project backend/eval/ArsDocendi.Evaluacion -- --congelar
```

Sin `--congelar`, cada eje que tenga línea de base se compara contra ella y una
regresión devuelve **4**. Con la bandera, se escribe y **no** se compara: congelar ES
el acto de aceptar el comportamiento actual como referencia, y compararlo contra sí
mismo en la misma corrida no informaría nada.

## Las cuatro vigentes

Congeladas **en vivo** contra `claude-sonnet-5` el 2026-11-07 (tarde), después de agregar a
las instrucciones de generación la regla de alcance propio: «mis docentes», «los que tengo a
cargo» o «de mi cátedra» se contestan sin filtro, porque la base ya devuelve sólo lo de quien
pregunta. Antes, un jefe de cátedra que preguntaba «¿Qué docentes tengo a cargo?» recibía una
abstención («no hay forma de saber quién pregunta») o una consulta con filtros de más.
Capacidad suma `cap-062` y robustez `rob-023`.

| Eje       | Ítems | Aciertos | Normalizado |
| --------- | ----- | -------- | ----------- |
| Capacidad | 62    | 60       | 96,8 %      |
| Robustez  | 23    | 23       | 100,0 %     |
| Diálogo   | 11    | 10       | 90,9 %      |
| Social    | 20    | 20       | 100,0 %     |

Los tres que no aciertan (`cap-013`, `cap-020`, `dia-005-referencia-al-resultado#2`) están
en `inestables.json`. Las anteriores, en
[`antes-de-alcance-propio/`](./antes-de-alcance-propio/README.md).

En las corridas en vivo previas de la misma tarde aparecieron estas fallas, ya corregidas:

- **«Solicitudes» a secas se iba a las reservas de aula** (`cap-008`, `cap-012`,
  `cap-023`): el comentario de `aulas.solicitudes_reserva` dice ahora que esa tabla es
  sólo para preguntas que nombran «aula» o «reserva»; lo demás son pedidos de
  designación.
- **«Solicitudes urgentes» dejó de traducirse** (`cap-016`, `rob-012`): una migración
  nueva agrega «urgente» como sinónimo en el comentario de `designaciones.pedidos.prioritario`.
- **`cap-032` («¿Qué proyectos de investigación cargó cada docente?») pasó a
  contestable**: los proyectos del portal ahora se conceden.
- **Referencias que exigían columnas que la pregunta no pide** (`cap-040`, `cap-051`,
  `cap-054`, `cap-056`): el comparador exige que la respuesta contenga todas las columnas
  de la referencia, así que la referencia proyecta sólo lo que la pregunta pide.
- **«De mi cátedra» admitía dos lecturas** (`cap-057`, `cap-061`, `rob-021`): ¿el propio
  jefe cuenta? La RLS ya acota a quien pregunta, así que las preguntas no lo dicen.
- **`cap-046`** se reformuló otra vez («nunca figuraron…»), para no ser un superconjunto
  de un ejemplo del catálogo.
- **Una columna de texto libre suprimida se narraba como «no hay datos»** (`cap-056`,
  motivos de cancelación): la redacción recibe ahora un aviso, sin el nombre ni el valor de
  la columna, de que ese texto está en la tabla.

## La línea de base del eje de ayuda

Change `asistente-centro-de-ayuda`. El eje de ayuda es un quinto eje con su propio archivo,
`ayuda.json`, y **no cambia nada de las cuatro vigentes**: sus hashes y sus líneas siguen siendo las
de arriba. Todavía no existe `ayuda.json`: sale de una corrida real contra el runtime de embeddings
con el piso ya calibrado (tareas 1.8, 10.15 y 10.16).

Tiene lo mismo que las otras —el desenlace de cada ítem y los tres hashes del sello— **más los
objetivos numéricos**, que son lo único que el dataset, el runner y el gate no traen:

```jsonc
{
  "Eje": "ayuda",
  "Sello": { "Prefijo": "…", "Dataset": "…", "Fixture": "…" },
  "Items": { "ayu-dir-02": "traduccion_correcta", … },
  "Objetivos": {
    "HitAt3Positivos": null,          // mínimo de positivos con el esperado entre los tres (obligatorio)
    "HitAt1Positivos": null,          // mínimo con el esperado en el puesto 1; null = sólo se informa
    "HitAt3Etiquetas": null,          // mínimo de etiquetas exactas con el esperado entre los tres (obligatorio)
    "MaximoDeDatosCapturados": null,  // máximo de preguntas de datos que puede capturar el carril (obligatorio)
    "Detalle": null                   // conteos aceptables de la hoja de «Más detalle» (ver abajo)
  }
}
```

- **Los objetivos son una decisión del dueño y no hay valores por omisión en el código.** `--congelar`
  escribe `Objetivos: null` la primera vez y **conserva** los de la línea anterior después; el dueño
  los completa a mano. Mientras falte uno de los obligatorios, el reporte dice «sin objetivo» y el gate
  **no informa aprobación** (código de salida 5), aunque nada haya regresado.
- **El lock por ítem es el de siempre**: un ítem que aprobaba y ahora falla hace fallar el gate. Se
  suma lo propio de este eje: **una sola divulgación de un artículo oculto lo hace fallar con
  cualquier objetivo y aun sin línea de base**, y un ítem con el carril omitido cuenta como incorrecto.
- **El sello se rompe distinto**: el prefijo es el hash del modelo de embeddings, su revisión, la
  dimensión, los prefijos, la regla de fragmentos, el piso y las instrucciones de «Más detalle». Un
  modelo, una revisión, un piso o una palabra del prompt distintos hacen que el gate **no compare** y
  pida regenerar; el tercer hash es el del snapshot del Centro de ayuda.
- **Nunca se reescribe sin pedido.** Correr `--ayuda` no toca el archivo; sólo `--congelar` lo escribe.
- **Los objetivos del detalle** (`Detalle`: `MaximoDeInventa`, `MaximoDeConError`,
  `MaximoDeAbstieneMal`, `MinimoDeAbstieneBien`) son los conteos que el dueño acepta sobre las filas de
  la hoja puntuada. Sin ellos no hay aceptación que informar.

### La hoja de fidelidad de «Más detalle»

`ayuda-detalle-puntaje.csv` se commitea **ya puntuada** por una persona (tarea 10.17): la corrida de
`--detalle-ayuda` la escribe en `reportes/` con `veredicto`, `nota` y `revisor` vacíos y quien puntúa la
copia acá. Cada caso tiene una fila por repetición. El CI verifica que esté completa y que sus huellas
(instrucciones, renderizado del artículo y del corpus, dataset) coincidan con las de hoy; hasta que se
commitee, ese test se saltea con su motivo. Ver `backend/eval/README.md`.

### Puntos de referencia del spike (no son objetivos)

Para leer la primera línea de base contra algo; **no los define el código ni este archivo**:
artículo esperado en el puesto 1 / entre los tres, 35/43 y 42/43; paráfrasis en el puesto 1, 12/15;
etiquetas exactas en el puesto 1 y entre los tres, 6/10 y 9/10; preguntas de datos que pasarían sólo
por puntaje (umbral 0,531), 1/8; compuerta léxica, 50/53 how-to capturados y 0/195 datos capturados
(afinada sobre esas preguntas: optimista); «Más detalle» (corrida C, mismas 26 preguntas con que se
escribió el prompt: optimista), con el artículo correcto 10 fiel, 5 fiel con omisiones, 1 con error y 0
que se abstuvo de más, y con el artículo equivocado 6 que se abstuvieron bien, 1 fiel con omisiones y 1
que inventó.

## Ítems que oscilan en vivo

Los cassettes ya no existen (Anthropic dejó de ser proveedor de producción), así que
el gate corre en vivo. Con lock por ítem, un ítem que oscila da regresiones falsas.
Cuatro corridas del 2026-11-07, mismo modelo y mismo fixture (la primera, antes de los
ajustes de arriba), mostraron estos:

| Ítem                                | Aciertos en 4 corridas | Cuando falla                        |
| ----------------------------------- | ---------------------- | ----------------------------------- |
| `cap-009`                           | 3                      | se abstiene ante contestable        |
| `cap-020`                           | 3                      | responde en vez de pedir aclaración |
| `dia-001-seguimiento#2`             | 2                      | se abstiene ante contestable        |
| `dia-003-pivote-duro#1`             | 2                      | se abstiene o traduce mal           |
| `dia-005-referencia-al-resultado#2` | 3                      | se abstiene ante contestable        |
| `cap-047`                           | 4 de 5                 | no agrupa por período (D10)         |
| `cap-004`                           | 2 de 3                 | se abstiene ante contestable        |
| `rob-022`                           | 2 de 3                 | se abstiene ante «mi cátedra»       |

Los tres últimos se observaron en las corridas de la tarde, con aulas y portal en el prefijo. `dia-003-pivote-duro#1` ya oscilaba antes de comisiones.

**Decisión: se marcan como tolerantes** (change `evaluador-items-inestables`). Viven en
[`inestables.json`](./inestables.json), por eje y con su motivo:
`{ "capacidad": { "cap-009": "motivo" } }`. En diálogo el id es el de la línea de base,
por turno (`dia-001-seguimiento#2`).

- Si un ítem listado pasa de acierto a falla, el gate **no devuelve 4**: lo informa como
  «Oscilaciones conocidas» en la consola, en una sección del reporte del eje y en el
  resumen final (cuántas se toleraron).
- Todo lo demás conserva el lock estricto. Una mejora en un ítem listado se informa como
  cualquier otra.
- El archivo está **fuera del sello**: no entra en el hash del dataset, así que listar o
  quitar un ítem no obliga a regenerar las líneas de base.
- Un id que no está en la línea de base de su eje (o un eje desconocido, o un motivo
  vacío) corta la corrida con código 64: la lista no se pudre en silencio.

Para **agregar** un ítem, sumá su id y el motivo con la evidencia (cuántas corridas
oscilaron) en el eje que corresponde. Para **quitarlo**, borrá la entrada: vuelve al lock
estricto. Un ítem que se reformula o se arregla debe salir de la lista en el mismo diff.

Las de antes de portal están en [`antes-de-portal/`](./antes-de-portal/README.md),
que explica qué costó ese cambio.

## Por qué el sello es lo primero que mira el gate

Los tres hashes identifican **contra qué** se midió. Con cualquiera distinto el gate se
niega a comparar y lo dice —«cambió el prefijo del prompt. Regenerá la línea de base y
volvé a correr»— en vez de emitir un veredicto sobre dos cosas que no son la misma.

Es lo que va a pasar cuando `portal` entre al esquema del asistente: el prefijo cambia,
las cuatro líneas quedan obsoletas de golpe, y hay que regenerarlas con una corrida en
vivo contra el modelo de producción.
