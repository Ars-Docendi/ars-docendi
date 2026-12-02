# Modelo propio del asistente: RTX 5070, 2 a 30 usuarios (y prueba en RTX 3070)

Investigación y dimensionamiento para correr el asistente contra un modelo propio en **una NVIDIA GeForce RTX 5070** (12 GB GDDR7, ~672 GB/s, Blackwell de consumo `sm_120`, tensor cores FP8/FP4) con un **Intel Core i9**, atendiendo **entre 2 y 30 usuarios**.

Las decisiones están en los changes [`asistente-proveedor-local`](../../openspec/changes/archive/2026-10-26-asistente-proveedor-local/design.md) y [`asistente-optimizaciones-modelo-local`](../../openspec/changes/archive/2026-10-26-asistente-optimizaciones-modelo-local/design.md). Este documento junta la evidencia que las sostiene, lo que se dejó para después y cómo probarlo en una RTX 3070 (§8).

> **Cómo leer los números.** La investigación se hizo el 2026-10-02 desde un entorno cuyo proxy bloqueaba HuggingFace, arXiv, la documentación de vLLM y la mayoría de los blogs. Por eso solo se leyeron completas las fuentes de GitHub (issues, PRs, READMEs). El resto proviene de extractos de búsqueda.
>
> Todo lo marcado **[estimado]** es una extrapolación propia y no una medición. **Ningún número de este documento reemplaza el piloto de la sección 7.**

## 1. Lo que el código le pide a la GPU

Medido sobre las 109 respuestas que se grabaron contra Claude (un corpus que ya no se versiona: Anthropic dejó de ser proveedor de producción):

| Llamada           | Cuándo                                   | Prefijo estable                                                                 | Entrada total | Salida (mediana / máx.)        |
| ----------------- | ---------------------------------------- | ------------------------------------------------------------------------------- | ------------- | ------------------------------ |
| Reescritura       | Solo en seguimientos con historial       | ~350 tokens                                                                     | 694–733       | 23 / 219                       |
| Generación de SQL | Siempre que el turno llega al carril SQL | **~12.000 tokens** (instrucciones + vocabulario + esquema, 2 variantes por rol) | 12.294–13.399 | 132 / 1.033 (con razonamiento) |
| Reintento         | Consulta vacía de un actor global        | Idéntico a la generación                                                        | Idéntico      | —                              |
| Redacción         | Solo si hubo filas                       | ~190 tokens                                                                     | 363–898       | 83 / 272                       |

Tres consecuencias ordenan todo lo demás:

- **El prefijo de 12k es el costo dominante.** Sin caché de prefijo, cada generación procesa ~12,3k tokens. En una 5070 eso son unos 3–4 s solo de prefill **[estimado: ~3,5k tok/s de prefill con Qwen3-8B Q4 a 4k de contexto]**. Con caché, el servidor procesa solo la parte variable, de ~0,3–1,3k tokens.
- **El prefijo ya es estable byte a byte.** `RenderizadorDeEsquema` es determinista, lo variable va en el mensaje de usuario y solo hay dos variantes (rol básico y rol con datos personales). Es exactamente lo que la caché automática de prefijo necesita.
- **Las salidas son cortas.** Sin razonamiento, un turno típico genera ~210 tokens. El cuello de botella es el **ancho de banda de memoria en el decode** compartido entre turnos, no el cómputo.

## 2. Servidor de inferencia

### Estado en `sm_120` (octubre de 2026)

| Motor                          | Estado                                                                                                                                                                                                            | Para este caso                                                                                                              |
| ------------------------------ | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------- |
| **vLLM**                       | Funciona con la imagen oficial (CUDA 13, `TORCH_CUDA_ARCH_LIST` incluye 12.0). AWQ/GPTQ vía Marlin y FP8 W8A8 tienen kernels `sm_120`. NVFP4 sobre GeForce todavía cae a Marlin W4A16, que es más lento (#47749). | **Elegido.** Prefix caching con bloques compartidos entre requests, batching continuo, chunked prefill, métricas Prometheus |
| **llama.cpp** (`llama-server`) | Es el más maduro en `sm_120`; tiene NVFP4 nativo desde el build b8967. Binarios para Windows y Linux.                                                                                                             | **Alternativa.** Guarda una copia del KV del prefijo por slot (ver §4)                                                      |
| SGLang                         | Funcional, con bugs abiertos de FlashInfer/FA4 en `sm_120` (#42012). Solo Linux.                                                                                                                                  | Viable, sin validar en 12 GB                                                                                                |
| Ollama                         | Sobre llama.cpp. Bug abierto en Windows con RTX 50 que detecta 0 B de VRAM (#18581). Menor control de slots y caché.                                                                                              | Descartado                                                                                                                  |
| TensorRT-LLM, LMDeploy         | Soporte `sm_120` parcial; hay que construir un engine por modelo.                                                                                                                                                 | Descartados                                                                                                                 |

### Por qué vLLM y no llama-server

La razón es una sola, y la da el prefijo de 12k.

- **vLLM** guarda el KV de los bloques comunes **una vez** y lo comparte entre todos los requests en vuelo (_automatic prefix caching_).
- **llama-server** reutiliza el prompt **dentro de cada slot**: N slots en paralelo guardan N copias del prefijo.

Con 12k tokens de prefijo, esa diferencia define cuántos turnos entran en 12 GB (§4).

**Windows o Linux:** producción en **Linux nativo** (Ubuntu 24.04, driver NVIDIA ≥ 580 para CUDA 13). vLLM en WSL2 funciona con reparos: hay que desactivar `pin_memory` y hubo cuelgues en la captura de CUDA graphs (#37242, #58849). Si el host tiene que ser Windows, la alternativa es `llama-server` nativo.

### Funciones que importan, por peso

1. **Caché de prefijo compartida.** Con un hit, el TTFT de una generación baja de segundos a ~0,2–0,5 s **[estimado]**.
2. **KV cache en FP8** (`--kv-cache-dtype fp8`): duplica la capacidad con pérdida despreciable (blog de vLLM, abr-2026: >98 % de recuperación en Qwen3).
3. **`max-num-seqs` dimensionado y una cola acotada**, que en este sistema es la compuerta del backend.
4. **CUDA graphs encendidos.** `--enforce-eager` es ~8× más lento (#37242).
5. **Speculative decoding: secundario.** EAGLE-3 rinde con batch 1 y pierde la ganancia al crecer el batch. El _n-gram / prompt lookup_ sirve para SQL porque copia secuencias que ya están en el pedido: medido en la 3070 con llama-server, +16 % de velocidad de salida sin VRAM extra (§8). En vLLM no se probó.

## 3. Modelo

### Candidatos que entran en 12 GB

| Modelo                            | Arquitectura                            | Pros                                                                                           | Contras                                                                                                                                                             |
| --------------------------------- | --------------------------------------- | ---------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Qwen3-8B** (AWQ 4-bit)          | Transformer, GQA (36 capas, 8 KV heads) | Atención pura: prefix caching estable en vLLM. Apache 2.0, buen español. Thinking desactivable | En BIRD queda debajo de los especialistas (~46 % en una evaluación de protocolo dudoso)                                                                             |
| **Qwen3.5-9B** (mar-2026)         | Híbrido Gated DeltaNet 3:1              | El generalista más fuerte de ≤10B, con KV chico (8 capas de atención)                          | **Prefix caching frágil en híbridos**: logits NaN tras un hit en vLLM 0.28 (#55766), corrupción con MTP+APC (#53912), modo `align` experimental. Sin BIRD publicado |
| XiYanSQL-QwenCoder-7B-2504        | Qwen2.5-Coder                           | El mejor 7B en BIRD con soporte de PostgreSQL (62 % con M-Schema)                              | Prompt pensado en chino/M-Schema; no redacta bien en español                                                                                                        |
| Arctic-Text2SQL-R1-7B, OmniSQL-7B | Qwen2.5-Coder + RL                      | BIRD 64–69 %                                                                                   | Razonan largo antes del SQL (latencia) y están entrenados sobre SQLite: pierden mucho en PostgreSQL                                                                 |
| Gemma 4 12B                       | Denso, sliding window                   | Multilingüe                                                                                    | Entra justo con KV; en llama.cpp la ventana deslizante impide reutilizar el prefijo sin `--swa-full`                                                                |
| Qwen3-14B / Phi-4                 | —                                       | —                                                                                              | **No dejan KV en 12 GB** con vLLM. Phi-4 además no es multilingüe                                                                                                   |

**Recomendación:** **Qwen3-8B-AWQ** con thinking apagado. **Qwen3.5-9B** queda como candidato A/B, a medir con el evaluador cuando el prefix caching de los híbridos se estabilice. Para fine-tuning a mediano plazo hay evidencia de que ~800 ejemplos propios verificados llevan a Qwen3-8B a 69 % en BIRD (LIMIT, sep-2026).

### Medido con el evaluador en la RTX 3070 (ARS-162)

Medido el 2026-10-03 con `backend/eval` contra llama-server (build 11371): un slot de 16.384 tokens, todas las capas en GPU y KV `q8_0`. El perfil A lleva las optimizaciones apagadas; el B es el bloque de la 3070 de `.env.example`. La tabla muestra aciertos por eje.

| Modelo y cuantización  | Perfil | Capacidad (34) | Robustez (15) | Diálogo (11) | Social (20) | Falsas en capacidad | Turno p50 | VRAM máx. |
| ---------------------- | ------ | -------------- | ------------- | ------------ | ----------- | ------------------- | --------- | --------- |
| Qwen3-8B Q4_K_M        | A      | 24             | 11            | 9            | 20          | 8                   | 5,1 s     | 7.431 MiB |
| **Qwen3-8B Q4_K_M**    | **B**  | **26**         | **12**        | **10**       | **18**      | **7**               | **2,9 s** | 7.391 MiB |
| Qwen3-8B Q5_K_M        | —      | no entra       | —             | —            | —           | —                   | —         | —         |
| XiYan-7B 2504 Q4_K_M   | A      | 17             | 10            | 9            | 20          | 8                   | 5,2 s     | 6.425 MiB |
| XiYan-7B 2504 Q4_K_M   | B      | 14             | 7             | 7            | 17          | 9                   | 3,4 s     | 6.398 MiB |
| XiYan-7B 2504 Q5_K_M   | A      | 20             | 10            | 9            | 20          | 6                   | 5,4 s     | 7.100 MiB |
| XiYan-7B 2504 Q5_K_M   | B      | 18             | 9             | 7            | 17          | 10                  | 4,9 s     | 7.082 MiB |
| Arctic-R1 7B Q4_K_M    | A      | 14             | 10            | 7            | 20          | 13                  | 6,5 s     | 6.361 MiB |
| Arctic-R1 7B Q4_K_M    | B      | 23             | 10            | 6            | 17          | 5                   | 3,7 s     | 6.367 MiB |
| Arctic-R1 7B Q5_K_M    | A      | 15             | 9             | 7            | 20          | 14                  | 6,6 s     | 7.287 MiB |
| Arctic-R1 7B Q5_K_M    | B      | 22             | 11            | 9            | 17          | 8                   | 4,8 s     | 7.290 MiB |
| Qwen3-4B-Instruct Q6_K | A      | 24             | 13            | 6            | 20          | 6                   | 4,7 s     | 6.303 MiB |
| Qwen3-4B-Instruct Q6_K | B      | 23             | 12            | 9            | 17          | 9                   | 3,5 s     | 6.299 MiB |

«Falsas en capacidad» suma la traducción incorrecta y la respuesta a lo infactible: las dos formas de afirmar algo falso. La VRAM es el uso total de la placa, con el escritorio ocupando ~1,3 GiB. La baja de social en el perfil B es un artefacto de la medición (caché de consultas y plantillas responden con cero tokens), no una pérdida de calidad.

**Decisión para la 3070: Qwen3-8B en Q4_K_M, con el perfil B.** Es la línea de base local de los tickets siguientes: 26 · 12 · 10 · 18.

- **Los especialistas no mejoran como reemplazo directo.** Reciben el mismo prompt en español y el mismo esquema, con la salida restringida al JSON de la generación, no su plantilla de entrenamiento. Así medidos, ninguno alcanza a Qwen3-8B en capacidad, robustez ni diálogo.
- **XiYan se abstiene de más.** Deja sin responder entre 6 y 11 preguntas contestables de capacidad, contra 1 o 2 de Qwen3-8B, y el perfil B lo empeora en los cuatro ejes.
- **Arctic-R1 depende del perfil B.** Sin él afirma 13 o 14 cosas falsas en capacidad. Con él, en Q4 es el que menos afirma en falso (5): con penalización 2,0 queda apenas arriba de Qwen3-8B en capacidad (38,2 % contra 35,3 %) y muy abajo en robustez (13,3 % contra 53,3 %) y en diálogo (36,4 % contra 72,7 %). Acierta cuatro ítems de capacidad que Qwen3-8B falla y pierde siete que Qwen3-8B acierta.
- **Responder lo que había que abstener** —el riesgo de un modelo que no fue entrenado para declarar `es_contestable`— sólo aparece en Arctic-R1 Q5: responde 4 de los 8 ítems infactibles, contra 1 o 2 en el resto.
- **Q5 no paga en esta placa.** Qwen3-8B Q5 no entra: falla al reservar el KV con 16.384 de contexto y también con 12.288. En XiYan suma 3 o 4 aciertos de capacidad sin alcanzar a Qwen3-8B; en Arctic-R1 no cambia la capacidad y responde más ítems infactibles.
- **Qwen3-4B Q6 es un piso alto.** En el perfil A iguala al 8B en capacidad y lo supera en robustez, pero cae en diálogo (6 contra 9). En el B queda igual o debajo en los cuatro ejes, con más respuestas falsas (9 contra 7). Usa 6,3 GiB contra 7,4: sigue siendo el respaldo cuando el 8B no entra.
- **La corrida es determinista.** El perfil B de Qwen3-8B Q4 se repitió tres veces, reiniciando el servidor entre corridas, y ningún ítem cambió de veredicto. En este montaje —temperatura 0, un slot, la misma imagen— un ítem que cambia entre dos corridas es efecto de lo que se cambió, no ruido.

**Decisión para la 5070 [estimado]:** sin cambios, Qwen3-8B en 4 bits (AWQ con vLLM). No se midió en esa placa. Lo que esta medición aporta es que los especialistas no justifican cambiar de modelo y que Q5 no mostró una mejora consistente en los dos modelos donde se pudo comparar. En 12 GB un Q5_K_M sí entra con llama-server (5,45 GiB de pesos): conviene medirlo ahí antes de adoptarlo.

**Lo que esta medición no dice.** Es una corrida por configuración sobre 80 ítems: sirve para ordenar modelos, no para afirmar un porcentaje. Y los especialistas no se midieron con su plantilla nativa (M-Schema en XiYan, razonamiento previo al SQL en Arctic-R1): eso exige otro prompt para la generación y es el alcance de ARS-167.

### Calidad esperada frente a Claude

- **En BIRD**, un generalista de 7–9B queda **15–25 puntos debajo** de Claude Sonnet 4.5, que obtiene 65 % sin reflexión.
- **En este sistema**, con esquema fijo y comentado, ejemplos verificados, vocabulario cerrado y validador, la brecha en preguntas frecuentes debería achicarse **[estimado]**.
- **En preguntas difíciles** (joins de 4 o más tablas, agregaciones anidadas) es esperable una brecha de 10 puntos o más.

No hay benchmark de text-to-SQL en español útil para modelos chicos: **la única medición válida es el evaluador del repo** (`backend/eval`) corrido contra el servidor real.

### Thinking: apagado

En Qwen3 el modo de razonamiento multiplica la salida por 5–20. El adaptador manda `enable_thinking: false` salvo con esfuerzo `alto`/`maximo`, y el servidor arranca con ese default (`--default-chat-template-kwargs`).

Hubo versiones que no respetaban el flag (vLLM #35574, #37794). Por eso el adaptador también descarta cualquier bloque `<think>…</think>` que se cuele.

## 4. Presupuesto de VRAM

**Fórmula:**

> KV por token = 2 × capas × KV heads × head_dim × bytes por elemento

Para Qwen3-8B (36 / 8 / 128):

| Precisión del KV | Por token | 16k tokens |
| ---------------- | --------- | ---------- |
| BF16             | 144 KiB   | 2,25 GiB   |
| FP8              | 72 KiB    | 1,13 GiB   |

| Configuración                                                    | KV disponible | Capacidad para este workload                                                                                                                                                                                                   |
| ---------------------------------------------------------------- | ------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| **vLLM, Qwen3-8B-AWQ (~5,9 GB), util 0,90, KV FP8**              | ~3,5–4 GiB    | Cada prefijo cuesta **una vez** ~0,85 GiB (12,3k × 72 KiB), y hay a lo sumo dos variantes. Cada turno en vuelo suma su parte única, 1–2,5k tokens (~0,1–0,2 GiB). **8 en vuelo usan ~2,5–3 GiB: entran con margen [estimado]** |
| llama-server, Qwen3-8B Q4_K_M (~5 GB), KV `q8_0` (~76 KiB/token) | ~5–5,5 GiB    | Cada slot copia el prefijo: **8 slots de 16k serían ~9,6 GiB y no entran**. Entran **4 slots de 16k** (~4,8 GiB)                                                                                                               |
| vLLM, Qwen3-8B FP8 de pesos (~8,8 GB)                            | ~1,5 GiB      | Dos o tres turnos. No conviene                                                                                                                                                                                                 |
| vLLM, Qwen3-14B-AWQ (~9,5 GB)                                    | ≤1 GiB        | Inviable                                                                                                                                                                                                                       |

**La GPU no debe manejar el monitor:** el escritorio come entre 0,3 y 1 GB de los 12.

## 5. Capacidad para 2–30 usuarios [estimado]

Velocidades de referencia en una 5070:

- **Un stream, llama.cpp:** Qwen3-8B Q4_K da ~86 tok/s de decode a 4k de contexto y ~59 tok/s a 16k.
- **Concurrencia, vLLM sobre Blackwell de consumo:** arXiv 2601.09527 midió 211 TPS agregados con TTFT de 361 ms (5070 Ti, Qwen3-8B NVFP4, concurrencia 8, RAG de 8k).
- **Extrapolación:** la 5070 tiene ~75 % del ancho de banda de la 5070 Ti.

| Carga                                             | Latencia de un turno (generación + redacción, prefijo en caché)                                                                         |
| ------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------- |
| 1–2 en vuelo                                      | ~3–5 s                                                                                                                                  |
| ~8 en vuelo                                       | ~7–12 s (cada stream baja a ~35–45 tok/s)                                                                                               |
| Turno frío (después de arrancar o de un desalojo) | +3–4 s de prefill del prefijo; se paga una vez por variante                                                                             |
| 30 usuarios, un turno por minuto cada uno         | ~0,5 turnos/s, dentro del agregado estimado (~250–350 tok/s de decode con 8 en vuelo)                                                   |
| 30 usuarios disparando **a la vez**               | La compuerta deja 8 en curso y encola el resto: los últimos esperan decenas de segundos y, pasados 45 s, reciben el texto de saturación |

Los techos de tokens importan más en local que en la nube. El servidor reserva KV según `prompt + max_tokens`, y un techo de 4000 sobre un prompt de 13k empuja contra el contexto de 16k. El perfil local los baja a 800 / 400 / 200, con margen sobre las salidas medidas sin razonamiento.

## 6. Qué se aplicó y qué no

### Aplicado en `asistente-proveedor-local`

| Técnica                                   | Dónde                                                                   | Efecto                                                                                                                                           |
| ----------------------------------------- | ----------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------ |
| Adaptador OpenAI-compatible               | `ProveedorLocal`                                                        | Corre contra vLLM, llama-server o SGLang sin tocar el pipeline                                                                                   |
| Prefijo estable primero, como `system`    | `ProveedorLocal.Cuerpo`                                                 | Aprovecha la caché automática de prefijo                                                                                                         |
| Tokens de caché informados                | `cached_tokens` / `timings.cache_n` → `tokens_de_cache`                 | El hit rate se ve en el registro operativo                                                                                                       |
| Thinking apagado salvo esfuerzo alto      | Adaptador + flag del servidor                                           | Salidas 5–20× más cortas                                                                                                                         |
| Decodificación restringida                | `EsquemaDeSalidaJson` de la generación → `response_format: json_schema` | Sin JSON roto: un objeto ilegible era una abstención. Anthropic lo ignora                                                                        |
| Compuerta de concurrencia con prioridad   | `CompuertaDelModelo`, `ProveedorConCompuerta`                           | La GPU nunca recibe más de `max-num-seqs`. La espera en cola no cuenta para el timeout ni para el breaker. Los turnos empezados terminan primero |
| Saturación distinta de caída              | `ProveedorSaturado`, `TextoProveedorSaturado`                           | «Probá en unos segundos» en lugar de «más tarde», sin abrir el breaker                                                                           |
| La reescritura que falla no tira el turno | `CapaConversacional`                                                    | Antes era una excepción no prevista                                                                                                              |
| Reintento por vacío apagable              | `ReintentarConsultaVacia`                                               | A temperatura 0 repetía la misma SQL: una llamada menos                                                                                          |
| Techos de tokens y timeouts del perfil    | `compose.asistente-local.yml`                                           | Menos KV reservado. El presupuesto del turno (90 s) queda debajo del corte de 100 s de Cloudflare                                                |
| Servidor compartido                       | `compose.llm.yml`                                                       | vLLM con AWQ, KV FP8, prefix caching y chunked prefill. Alternativa `llama-server` con la caché de slots ociosos apagada por privacidad (#27148) |

### Aplicado en `asistente-optimizaciones-modelo-local`

Todo opt-in: con los defaults el prompt no cambia. Los perfiles de `infra/compose/` y la guía de la §8 las prenden; las opciones están en el [README del módulo](../../backend/src/Modules.Asistente/README.md#optimizaciones-para-un-modelo-propio).

| Técnica                                      | Opción                              | Efecto esperado                                                                                                                    |
| -------------------------------------------- | ----------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------- |
| Esquema compacto                             | `EsquemaCompacto`                   | ~10 % menos prefijo con la misma información: tipos abreviados, `?` para nulables, FK en línea                                     |
| Ejemplos verificados en el prefijo           | `EjemplosEnElPrefijo`               | Prompt estable y cacheable. Con vLLM se comparte entre turnos; con llama-server cada slot paga la copia, y aun así mide mejor (§8) |
| Reintento por vacío con contexto             | `ReintentoConContexto`              | El reintento ya no repite el prompt idéntico: dice qué consulta no trajo filas                                                     |
| Una ronda de reparación con el error saneado | `RepararConsultaFallida`            | +3–10 puntos en modelos de 7B según la literatura. Ningún literal ajeno a la consulta llega al modelo                              |
| Plantillas para resultados triviales         | `RedaccionConPlantillas`            | Una llamada menos cuando el resultado es un valor o una lista corta sin matices                                                    |
| Caché de SQL por pregunta + rol + día        | `VigenciaDeCacheDeConsultasMinutos` | Cachea la consulta y no las filas: se re-ejecuta siempre bajo RLS                                                                  |
| Reescritura dentro de la generación          | `ReescrituraEnLaGeneracion`         | Una llamada menos por seguimiento. El modelo devuelve `pregunta_interpretada` junto con la SQL                                     |
| Streaming SSE de la redacción                | `StreamingDeRedaccion`              | Las primeras palabras apenas termina el prefill de la redacción, en vez de esperar la respuesta entera                             |
| Telemetría del servidor en el panel          | —                                   | Tarjeta «Servidor del modelo»: en curso, en espera, KV cache, aciertos de prefijo y la compuerta                                   |

### Aplicado en `asistente-redaccion-sin-enmascarado-local`

Opt-in (`RedaccionSinEnmascarar`, default `false`): con proveedor `local` (o `ollama`, desde `asistente-proveedor-ollama`), el prompt de redacción lleva el valor real de las columnas `sensible-valor` en vez del marcador. Con cualquier otro proveedor se sigue enmascarando y el arranque advierte. `sensible-texto` se suprime siempre. La exposición —los valores entran en la caché KV y en el camino de las solicitudes del servidor— exige hardware del Departamento y, con llama-server, `--cache-ram 0`; está en el [README del módulo](../../backend/src/Modules.Asistente/README.md#la-frontera-de-salida).

Medido el 2026-10-03 contra Qwen3-8B (llama-server, RTX 3070) con el fixture sintético, 3 preguntas × 2 variantes × 3 repeticiones:

| Métrica                          | Enmascarado | Sin enmascarar |
| -------------------------------- | ----------- | -------------- |
| Redacción con una fila           | 0,45 s      | 0,57 s         |
| Redacción con tres filas         | 0,42 s      | 0,70 s         |
| Prompt con 24 filas              | base        | +28 %          |
| Valores inventados en 9 llamadas | —           | 0              |

**No es una mejora de rendimiento.** Es más lenta, y ningún puntaje del evaluador puede moverse: la generación de SQL nunca ve filas y ningún ítem del dataset toca una columna sensible. Lo que cambia es la calidad de la narración: enmascarada no lleva ningún valor útil; sin enmascarar dice los valores, sobre datos sintéticos muy regulares (evidencia débil). La tabla sigue siendo la fuente de verdad de las filas.

Verificado además por el carril real (generación, ejecución con el rol de datos personales y redacción contra el modelo), con la opción apagada y prendida sobre las mismas preguntas: en las dos que el modelo tradujo, la narración sin enmascarar coincidió con las filas («20000000, 20000137 y 20000274»; «20-20000548-4»). Enmascarada, una dijo «documento 1, documento 2 y documento 3» y la otra «El CUIL de Hugo Fernández es 1»: el modelo recortó el marcador y la oración quedó falsa. La tercera pregunta falló en la generación de SQL con las dos variantes, sin relación con la opción.

### Disponible y apagado: `asistente-razonamiento-en-segunda-generacion`

Opt-in (`RazonamientoEnSegundaGeneracion`, default `false`, con su techo `MaximoDeTokensDeSegundaGeneracion`): la segunda generación de un turno —el reintento por consulta vacía y la reparación de un rechazo del motor— se pide con esfuerzo alto, que en el proveedor local prende el razonamiento. La primera generación, la reescritura y la redacción no cambian. **No está en ningún perfil.**

**Precondición del servidor.** Medido contra llama-server (build 11371) con Qwen3-8B Q4_K_M:

| Flags del servidor                                                         | Pedido sin parámetros | `enable_thinking: false` | `enable_thinking: true`               |
| -------------------------------------------------------------------------- | --------------------- | ------------------------ | ------------------------------------- |
| `--reasoning-budget 0` (perfil de la 3070 y alternativa llama-server)      | no razona             | no razona                | **no razona**: la opción no hace nada |
| `--reasoning-budget -1`                                                    | razona                | no razona                | razona                                |
| `--reasoning-budget -1 --chat-template-kwargs '{"enable_thinking":false}'` | no razona             | no razona                | razona                                |

El razonamiento convive con la salida restringida (`response_format: json_schema`): el servidor lo devuelve aparte, en `reasoning_content`, y el JSON llega solo. Con un techo de tokens corto la respuesta vuelve vacía con `finish_reason: length`, que el generador registra como `truncado_en_generacion`. En vLLM no se probó.

**Medición.** 2026-10-03, evaluador contra Qwen3-8B Q4_K_M con el perfil de la 3070 (un slot de 16.384) y el servidor con la tercera fila de la tabla. La línea de base local es la de ARS-162: 26 · 12 · 10 · 18.

| Corrida                                             | Capacidad (34) | Robustez (15) | Diálogo (11) | Social (20) | Capacidad @1,0 | Capacidad @2,0 | Truncados | Duración |
| --------------------------------------------------- | -------------- | ------------- | ------------ | ----------- | -------------- | -------------- | --------- | -------- |
| Línea de base (`--reasoning-budget 0`)              | 26             | 12            | 10           | 18          | 55,9 %         | 35,3 %         | 0         | 317 s    |
| Servidor con razonamiento permitido, opción apagada | 26             | 12            | 10           | 18          | 55,9 %         | 35,3 %         | 0         | 316 s    |
| Opción prendida, techo de 2.000                     | 26             | 12            | 10           | 18          | 58,8 %         | 41,2 %         | 0         | 398 s    |

- **El cambio de flags del servidor es inocuo**: con la opción apagada ningún ítem cambió de veredicto.
- **No sumó aciertos.** Cambió un solo ítem, `cap-008`: de traducción incorrecta a abstención. El puntaje sube porque abstenerse no resta, no porque la consulta salga bien. Cinco segundas generaciones razonaron (693 a 1.231 tokens de salida) y cuatro no cambiaron nada.
- **El techo no fue el límite**: ninguna llamada llegó a los 2.000 tokens y no hubo truncados.
- **Costo**: la corrida tardó 26 % más, la llamada más lenta pasó de 10,3 s a 23,3 s y el p95 del turno de 7,8 s a 9,6 s.

**Decisión: queda apagada.** Cumple el criterio de no empeorar ningún eje, pero el efecto es un ítem y no es el que se buscaba (que razonar corrigiera la consulta). Para probarla de nuevo —con otro modelo, o cuando exista la reparación del rechazo del validador (ARS-75)— hace falta arrancar el servidor con la tercera fila de la tabla y poner `Asistente__RazonamientoEnSegundaGeneracion=true` y `Asistente__MaximoDeTokensDeSegundaGeneracion=2000`.

### Disponible y apagado: `asistente-glosario-institucional`

Opt-in (`GlosarioEnElPrefijo`, default `false`): agrega al prefijo el glosario institucional (24 términos del Departamento con el valor exacto que les corresponde en el esquema, `Recursos/glosario.json`) y las dedicaciones como catálogo cerrado, «Categoría 1» a «Categoría 6» con su código. Va después del esquema y antes de los ejemplos. Cada columna y cada valor del glosario se verifican contra la base migrada.

Con la opción apagada el prefijo es el de siempre, byte a byte.

Medido el 2026-10-03 con el evaluador contra Qwen3-8B Q4_K_M en una RTX 3070 (llama-server build 11371, un slot de 16.384 tokens), perfil optimizado (el bloque RTX 3070 de `.env.example`). La corrida es determinista: tres corridas idénticas no cambiaron ningún ítem. Los reportes están en `eval-local/ARS-164/control/` y `eval-local/ARS-164/glosario/` (sin versionar).

**Tamaño del prompt.** El bloque del glosario mide 4.836 caracteres; el prefijo completo con él, 31.018 (esquema compacto). La solicitud más larga crece 1.237 tokens, de 9.797 a 11.034: entra en el slot de 16.384 y en el de 13.312 que documenta §8.

| Corrida                  | Capacidad (aciertos) | Capacidad normalizada @0,5 / @1,0 / @2,0 | Robustez | Diálogo | Social (aciertos) | Truncadas | Prompt más largo | Duración | Turno p50 / p95 |
| ------------------------ | -------------------- | ---------------------------------------- | -------- | ------- | ----------------- | --------- | ---------------- | -------- | --------------- |
| Control (opción apagada) | 26/34                | 66,2 % / 55,9 % / 35,3 %                 | 12/15    | 10/11   | 18/20 (80,0 %)    | 0         | 9.797 tokens     | 307 s    | 2,9 s / 7,5 s   |
| `GlosarioEnElPrefijo`    | 25/34                | 61,8 % / 50,0 % / 26,5 %                 | 12/15    | 10/11   | 17/20 (70,0 %)    | 1         | 11.034 tokens    | 319 s    | 3,5 s / 7,2 s   |

El control reproduce la línea de base local (ARS-162: 26/34, 12/15, 10/11, 18/20) sin cambiar ningún ítem: el entorno es la línea de base y el hash del prefijo es el de ella. Con la opción prendida el hash cambia, y con él el sello del evaluador, como corresponde.

**Ítems que cambiaron (capacidad).**

| Ítem      | Pregunta                                                        | Control    | Con glosario                     |
| --------- | --------------------------------------------------------------- | ---------- | -------------------------------- |
| `cap-014` | «¿Cuántas solicitudes de baja se presentaron?»                  | incorrecto | correcto                         |
| `cap-023` | «¿Qué solicitudes de la asignatura que dirijo puedo consultar?» | se abstuvo | correcto                         |
| `cap-013` | «¿Qué nombramientos ya se cerraron?»                            | correcto   | incorrecto                       |
| `cap-016` | «¿Qué solicitudes están marcadas como urgentes?»                | correcto   | incorrecto                       |
| `cap-026` | «¿Quiénes tienen un posgrado terminado?»                        | correcto   | incorrecto (0 filas en vez de 3) |
| `cap-008` | «¿Qué solicitudes puedo ver de mi carrera?»                     | incorrecto | truncado por el techo de tokens  |

En social cambió `soc-016`: de correcto a «el enrutador capturó una pregunta legítima». En robustez y diálogo no cambió ningún ítem. Neto en capacidad: 2 ganados, 3 perdidos, una respuesta falsa más y una truncación que antes no existía.

**Decisión: no se promueve** (regla de promoción, design D10: capacidad y robustez mejoran, diálogo y social no empeoran). Capacidad y social empeoran, así que la opción sigue apagada; `.env.example` e `infra/` no se tocan.

**Hipótesis, sin verificar.** Los reportes no guardan la SQL generada, así que la causa no está comprobada. Dos de las tres pérdidas usan «cerraron» y «terminado»; el glosario declara «cerrado» y «terminado» como sinónimos de «finalizado», un estado de pedido, y pudo arrastrar preguntas sobre designaciones y formación hacia el estado del pedido. Esos dos sinónimos entraron en el borrador sin una fuente en el repositorio; los que salen de la interfaz o de las PRs sí la tienen.

**Seguimiento posible, no hecho.** Una segunda versión que conserve sólo los sinónimos con fuente. Tiene un riesgo que hay que declarar: se corregiría mirando justo los ítems del dataset donde falló, y eso rompe la disyunción entre glosario y evaluación. Si se hace, la segunda versión se mide sobre el dataset completo y no sólo sobre esos ítems.

### Evaluado y dejado para después

| Técnica                                                  | Por qué no                                                                                                                                                                                                                                                                             |
| -------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Podar el esquema por pregunta (schema linking, M-Schema) | Es el mayor ahorro de prefill y KV, pero **la literatura es mixta**: en esquemas de tamaño institucional, el schema linking empeoró a modelos de 7–32B (nl2sql-onprem-bench). Además rompe el prefijo estable que la caché necesita. Necesita su propio change medido con el evaluador |
| Self-consistency / votación                              | +0,13 puntos con p95 de 10,6 a 50 s en el benchmark on-prem. **No**                                                                                                                                                                                                                    |

### Aplicado en `asistente-proveedor-ollama`: el servicio compartido de pc-prod

Develop puso en pc-prod un Ollama compartido con **qwen3.5:9b**. Lo publica Traefik y lo protege Cloudflare Access ([operación](../operations/ollama-compartido.md)). Las opciones del módulo están en el [README](../../backend/src/Modules.Asistente/README.md); este documento sólo registra en qué cambia la estimación.

`ProveedorOllama` (`Asistente__Proveedor=ollama`) habla la API nativa, `/api/chat`, porque Traefik no deja pasar `/v1`. Usa las credenciales `Inferencia__*` de cada ambiente.

Diferencias con el diseño de la §2:

- **Un pedido a la vez.** Ollama fuerza `NUM_PARALLEL=1` para qwen3.5, y ese slot lo comparten prod, staging y los previews. Las cifras de concurrencia de la §5, que suponen vLLM, no aplican acá. El perfil `compose.asistente-ollama.yml` deja la compuerta en 1 por ambiente.
- **Arranque en frío (`asistente-modelo-en-reposo`).** El modelo se descarga por ocio (`OLLAMA_KEEP_ALIVE`), al recrear Ollama o cuando otro inquilino carga uno distinto. El backend lo detecta con `GET /api/ps` (ruta que Traefik debe admitir, ver [operación](../operations/ollama-compartido.md)), cacheado 30 s, y el chat ofrece «Activar modelo», que lanza `POST /api/generate` con el modelo y el mismo `num_ctx` que los turnos (otro valor lo haría recargar). Presupuesto de la credencial compartida (30/min): como mucho 2 `/api/ps` y 2 precargas por minuto y por ambiente, sólo mientras alguien tiene el asistente abierto.
- **Contexto.** El servidor arranca en 4096. Con ese valor, Ollama recortaría en silencio el esquema del prefijo. Por eso el adaptador manda `truncate: false` y `num_ctx`, y el servidor necesita `OLLAMA_CONTEXT_LENGTH=16384`, que es el mismo valor que `Asistente__ContextoDelModelo`.
- **Caché de prefijo parcial.**
  - Qwen3.5 es híbrido: Gated DeltaNet más 8 capas de atención completa. El KV cuesta ~32 KiB por token y 16k entran en ~8–8,5 GB.
  - El estado recurrente se reutiliza por checkpoints cerca del final del prompt, y el slot único alterna entre los tres prompts de sistema.
  - Se espera prefill de 2,5–6 s por llamada sin caché. La medición real sale de `prompt_eval_cached_count`, que se informa como tokens de caché.
- **Calidad.** Qwen3.5-9B mejora a Qwen3-8B en seguimiento de instrucciones: IFEval 91,5 e IFBench 37,8 frente a 28,6, en ambos casos sin razonamiento. No publica números de text-to-SQL. La decisión sigue siendo del evaluador (§7), corrido contra el servicio.
- **Redacción sin enmascarar.** La GPU es del Departamento: el perfil prende `RedaccionSinEnmascarar`.
- **Imagen ≥ 0.31.2.** Antes de esa versión, `format` con `think: false` ignora el esquema en qwen3.5.

## 7. Piloto antes de pasar un ambiente a `local`

1. **Levantar el servidor y verificar que responde:**
   ```bash
   docker compose -p llm -f infra/compose/compose.llm.yml up -d
   ```
   Verificar `GET /health` y una completación de prueba.
2. **Correr el evaluador** con `Asistente__Proveedor=local`. Comparar contra la línea de base de Claude: **la métrica es la diferencia, no el valor absoluto**.
3. **Prueba de carga** con prompts reales a concurrencia 1, 4, 8 y 12. Medir:
   - p50 y p95 del turno;
   - `vllm:time_to_first_token_seconds`;
   - hit rate de prefijo (`vllm:prefix_cache_hits` / `queries`, objetivo ≥ 80 %);
   - `kv_cache_usage_perc`.

   Ajustar `--max-num-seqs` y `ASISTENTE_MAX_LLAMADAS_CONCURRENTES` **juntos**.

4. **Si con KV FP8 aparece texto incoherente** (bug de FlashInfer en `sm_120`, #41651), probar `--attention-backend TRITON_ATTN` o KV en BF16, con menos concurrencia.
5. **Recién entonces** cambiar `ASISTENTE_PROVEEDOR=local` en el ambiente. **Rollback:** volver a `anthropic`.

## 8. Probar en una RTX 3070

Para probar el asistente contra un modelo propio en una PC de desarrollo con **RTX 3070** (8 GB GDDR6, ~448 GB/s, Ampere `sm_86`). No es un perfil de producción: es una sola persona probando, y la 3070 tiene dos tercios de la memoria de la 5070.

### Qué cambia respecto de la 5070

| Decisión               | 5070 (ambientes)                      | 3070 (prueba local)                                                          |
| ---------------------- | ------------------------------------- | ---------------------------------------------------------------------------- |
| Servidor               | vLLM, Qwen3-8B-AWQ, KV FP8            | **llama-server**, Qwen3-8B Q4_K_M, KV `q8_0`. vLLM deja muy poco KV con 8 GB |
| Turnos en vuelo        | 8                                     | **1** slot de 16.384 tokens (`--ctx-size 16384 --parallel 1`)                |
| Ejemplos en el prefijo | Sí (vLLM comparte el prefijo)         | **Sí**: medido, acierta más que eligiendo cuatro por pregunta (ver abajo)    |
| Techos de tokens       | 800 / 400 / 200                       | **600 / 300 / 150**                                                          |
| Presupuesto del turno  | 90 s (debajo del corte de Cloudflare) | 120 s (no hay Cloudflare en el medio)                                        |

**VRAM:** pesos ~4,7 GiB + KV de 1 slot ~1,2 GiB (16.384 × ~76,5 KiB) + buffers ~0,6 GiB. **Medido el 2026-10-03** en una 3070 con el escritorio usando ~1,3 GB: la placa llegó a 7,3 GiB en total; el 2026-11-07, con ~1 GB de escritorio, a 6,9 GiB. El perfil anterior, de 2 slots de 13.312, no entró en VRAM (falló al reservar 1.989 MiB de KV) y con comisiones tampoco alcanza para el pedido (ver abajo); por eso el default es 1 slot desde el 2026-11-07.

**Por qué 16.384 y no 13.312.** Medido el 2026-11-07, con el schema `comisiones` en el prefijo (change `asistente-lee-comisiones`): evaluador completo (cuatro ejes) contra Qwen3-8B Q4_K_M en llama-server, un slot de 16.384, con el perfil de esta sección. Los números salen de los logs del servidor (`n_tokens` al liberar el slot, menos los tokens generados), sobre 129 llamadas:

| Medida                                   | Tokens |
| ---------------------------------------- | ------ |
| Pedido más largo (sólo entrada)          | 12.846 |
| Mediana de entrada                       | 12.541 |
| Salida más larga observada               | 322    |
| Pedido más largo + techo de salida (600) | 13.446 |

- **Entra en 1 slot de 16.384**, con 2.938 tokens de margen. Ninguna llamada se truncó.
- **No entra con garantía en 2 slots de 13.312.** Con el techo de 600 tokens el peor caso pide 13.446. En la corrida no falló nada porque la salida real más larga fue de 322 tokens, pero una generación que use el techo entero se cortaría.
- **Cuánto creció.** El 2026-10-03 el pedido más largo era de 9,8k tokens. Ahora es de 12,8k: suman los schemas `portal` y `comisiones` (este último, ~6,9k caracteres de prefijo) y los ejemplos nuevos.
- **Por qué no se compactó.** Hacía falta sólo si el pedido no entraba en 16.384, y entra.

**Con aulas, proyectos del portal y enlaces (misma tarde).** Misma medición tras `asistente-lee-aulas`, `asistente-portal-jefe-catedra` y `asistente-enlaces-personas-y-aulas`, sobre 162 llamadas:

| Medida                                   | Tokens |
| ---------------------------------------- | ------ |
| Pedido más largo (sólo entrada)          | 14.977 |
| Mediana de entrada                       | 14.474 |
| Salida más larga observada               | 600    |
| Pedido más largo + techo de salida (600) | 15.577 |

- **Sigue entrando en 1 slot de 16.384, pero con 807 tokens de margen.** Ninguna llamada se truncó por contexto. Una generación llegó al techo de 600 tokens de salida.
- **El próximo dominio no entra sin compactar.** El prefijo creció ~2,1k tokens en una tarde. Antes de sumar otro schema hay que compactar comentarios y después ejemplos, o volver a medir con `EjemplosEnElPrefijo=false`.

### Pasos

1. **Servidor.** Docker Desktop con WSL2 (Windows) o `nvidia-container-toolkit` (Linux), y driver NVIDIA reciente:

   ```bash
   docker compose -p llm-3070 -f infra/compose/compose.llm-3070.yml up -d
   docker compose -p llm-3070 -f infra/compose/compose.llm-3070.yml logs -f   # la primera vez baja ~5 GB
   curl -s http://localhost:8000/health
   curl -s http://localhost:8000/v1/models -H "Authorization: Bearer local-3070"
   ```

   Sin Docker, el mismo servidor nativo (binario de [releases de llama.cpp](https://github.com/ggml-org/llama.cpp/releases) con CUDA):

   ```bash
   llama-server --hf-repo Qwen/Qwen3-8B-GGUF --hf-file Qwen3-8B-Q4_K_M.gguf --alias qwen3-8b \
     --n-gpu-layers 99 --ctx-size 16384 --parallel 1 --flash-attn on \
     --cache-type-k q8_0 --cache-type-v q8_0 --jinja --reasoning-budget 0 \
     --spec-type ngram-simple --spec-ngram-simple-size-n 6 --spec-ngram-simple-size-m 24 \
     --metrics --cache-ram 0 --api-key local-3070 --host 127.0.0.1 --port 8000
   ```

2. **Backend.** En el `.env` de la raíz, descomentar el bloque «Modelo propio en una RTX 3070» de `.env.example` (reemplaza `Asistente__Proveedor` y `Asistente__ClaveDelProveedor`). Con el slot único del servidor, `Asistente__MaximoDeLlamadasConcurrentes` tiene que valer `1`. El Host lo lee sólo en Development. Después, el resto como siempre (README del módulo, «Levantar el asistente entero en local»):

   ```bash
   dotnet run --project backend/src/ArsDocendi.Host
   pnpm --filter frontend dev
   ```

3. **Verificar.**
   - En Sistema → Asistente aparece la tarjeta **«Servidor del modelo · llama.cpp»** con los slots en curso y el uso de KV. Si dice que no responde, revisar `UrlDelProveedorLocal` (debe terminar en `/v1`) y la clave.
   - Una pregunta simple («¿cuántos docentes hay?») responde y la redacción aparece mientras se escribe.
   - En los logs de llama-server, la segunda pregunta del mismo rol debe reusar el prefijo (`n_past` alto, prompt procesado chico). La primera paga ~11k tokens de prefill **[estimado: 3–5 s en una 3070]**.
   - En el registro operativo, `tokens_de_cache` de la generación debe ser casi todo el prompt a partir del segundo turno.

### Ejemplos: todos en el prefijo, no cuatro por pregunta

Medido el 2026-10-03 con el evaluador contra Qwen3-8B (llama-server, 1 slot de 16.384, el resto del perfil igual). Aciertos por eje:

| Ejemplos                         | Capacidad (34) | Robustez (15) | Diálogo (11) | Social (20) |
| -------------------------------- | -------------- | ------------- | ------------ | ----------- |
| 20, cuatro elegidos por pregunta | 24             | 11            | 10           | 17          |
| 20, todos en el prefijo          | 26             | 12            | 10           | 18          |
| 28, cuatro elegidos por pregunta | 21             | 10            | 10           | 17          |
| 28, todos en el prefijo          | 28             | 12            | 9            | 17          |

- **Por qué el perfil lleva `EjemplosEnElPrefijo=true`.** El selector elige por parecido de palabras, y a este modelo lo que recibe lo mueve mucho: con los mismos 20 ejemplos, mandarlos siempre acierta más que elegirlos. El punto de social es ruido: `soc-016` cambia con el estado de la caché de consultas.
- **Costo.** La corrida tarda ~18 % más (341 s contra 290 s) y el servidor evalúa ~32 % más tokens de prompt. El pedido más largo usa 9,8k tokens: entra en el slot de 16.384 y también en el de 13.312.
- **Agregar ejemplos sólo ayuda en este modo**, y no gratis: con 8 más, capacidad sube 2 y diálogo baja 1. Dos de esas mejoras vienen de un ejemplo escrito sabiendo qué ítems fallaban, así que el número es optimista. Los candidatos no están en el catálogo.
- **Una corrida por configuración**, sobre pocas decenas de ítems: sirve para elegir entre dos modos, no para afirmar un porcentaje.

### Decodificación especulativa: por n-gramas, sin modelo borrador

Medido el 2026-10-03 (ARS-166) con el evaluador contra Qwen3-8B Q4_K_M, perfil optimizado, un slot de 16.384, llama-server build 11371:

| Variante                                       | Veredictos frente a la base | Salida     | Turno p50 / p95 | Corrida | VRAM máx.   |
| ---------------------------------------------- | --------------------------- | ---------- | --------------- | ------- | ----------- |
| Sin especulación (base)                        | —                           | 58,3 tok/s | 2,9 s / 7,5 s   | 307 s   | 7.413 MiB   |
| `ngram-simple`, valores por defecto (12 / 48)  | **cambió 1 ítem**           | 64,2 tok/s | 2,7 s / 7,1 s   | 282 s   | 7.416 MiB   |
| **`ngram-simple` con 6 / 24**                  | **iguales, en 3 corridas**  | 67,6 tok/s | 2,4 s / 6,6 s   | 278 s   | 7.416 MiB   |
| Borrador Qwen3-0.6B Q4_K_M, contexto de 16.384 | no arranca                  | —          | —               | —       | sin memoria |
| Borrador Qwen3-0.6B Q4_K_M, contexto de 12.288 | no arranca                  | —          | —               | —       | sin memoria |

- **El modelo borrador no entra en la 3070.** Con Qwen3-8B Q4_K_M cargado, el servidor falla al reservar el KV con los dos contextos. Bajar más el contexto no sirve: el pedido más largo ya usaba 9,8k tokens, y con comisiones usa 12,8k (2026-11-07).
- **Los n-gramas no cargan otro modelo.** Proponen tokens copiando secuencias que ya aparecieron en el pedido, y el modelo principal los verifica en lote. Rinde porque las consultas se parecen a los ejemplos del prefijo. Con 6 / 24 se aceptó el 24 % de lo propuesto, que cubre el 20 % de los tokens de salida.
- **Los tamaños importan.** Con los valores por defecto de la imagen cambió un veredicto (`cap-023`, de abstención a traducción incorrecta), así que la especulación no es inocua por definición. Con 6 / 24 los veredictos fueron los de la línea de base en tres corridas, y la velocidad se repitió (67,5 a 67,7 tok/s). Cambiar esos tamaños exige volver a medir.
- **Decisión.** El perfil de la 3070 (`compose.llm-3070.yml`) lleva `--spec-type ngram-simple --spec-ngram-simple-size-n 6 --spec-ngram-simple-size-m 24`: 16 % más de velocidad de salida y 9 % menos de tiempo de corrida, sin VRAM extra. No se midió en `compose.llm.yml` (vLLM ni su alternativa llama-server), que queda sin cambios.

### Si algo falla

| Síntoma                                                                      | Causa probable                                         | Qué hacer                                                                                                                 |
| ---------------------------------------------------------------------------- | ------------------------------------------------------ | ------------------------------------------------------------------------------------------------------------------------- |
| El servidor no arranca: `out of memory` / `failed to allocate`               | No entran pesos + KV                                   | Desconectar el monitor de la GPU, o `LLAMA_GGUF=Qwen3-4B-Instruct-2507-Q6_K.gguf` con su repo                             |
| El turno degrada y el log del servidor dice que el pedido excede el contexto | El pedido no entra en el slot (`LLAMA_CTX` más chico)  | Volver a `LLAMA_CTX=16384`. Confirmar `Asistente__EsquemaCompacto=true`; si aun así no entra, `EjemplosEnElPrefijo=false` |
| Respuestas pobres o abstenciones de más                                      | Un 8B en 4 bits es más débil que Claude                | Esperado. Medir con el evaluador (§7) antes de sacar conclusiones, y probar las opciones de a una                         |
| Todo anda pero la redacción aparece de golpe                                 | Un proxy en el medio bufferea `text/event-stream`      | Con el proxy de Vite no pasa; revisar que no haya otro                                                                    |
| `401` en la tarjeta o en el turno                                            | `Asistente__ClaveDelProveedor` distinta de `--api-key` | Igualarlas                                                                                                                |

**Respaldo de modelo:** Qwen3-4B-Instruct-2507 en Q6_K (~3,1 GiB de pesos; 6,3 GiB de placa con un slot de 16k y el escritorio) deja más lugar para el KV, a costa de calidad: con el perfil optimizado acierta 23 · 12 · 9 · 17 contra 26 · 12 · 10 · 18 del 8B (§3, «Medido con el evaluador en la RTX 3070»). Se cambia con `LLAMA_HF_REPO` y `LLAMA_GGUF`, y `Asistente__Modelo` no necesita cambiar si se mantiene el `--alias`.

## 9. El índice de ayuda y «Más detalle»

El carril de ayuda (ver [El carril de ayuda](domains/asistente.md#el-carril-de-ayuda)) agrega dos cargas que no existían: embeddings de las preguntas y una llamada al modelo de chat por cada «Más detalle». Esta sección registra qué costó en la PC de prueba y qué **no** se midió en producción. Todos los números son del spike del change `asistente-centro-de-ayuda` (2026-12-02), en la PC de desarrollo; la muestra es chica y no se extrapola.

### Los embeddings nunca se cargan en el Ollama compartido

El Ollama compartido corre con `OLLAMA_MAX_LOADED_MODELS=1` (`infra/ollama/compose.yml`) y un solo slot: pedirle un segundo modelo descargaría el de chat, y recargarlo cuesta segundos en el primer turno de todos los ambientes, que comparten ese slot. Por eso los embeddings **no pasan por Ollama ni por la GPU**: corren en CPU, en el contenedor `arsdocendi-embeddings` de cada host (Text Embeddings Inference `cpu-1.10`, `BAAI/bge-m3`, sin `gpus`, `devices` ni `runtime`; un test de `infra/` falla si eso cambia). Cómo se levanta, su límite de 4 GiB y su red interna están en [infra/README.md §2c](../../infra/README.md#2c-runtime-de-embeddings-del-índice-de-ayuda). Un modelo de embeddings en el Ollama compartido, o un segundo Ollama sólo de CPU (un error de configuración lo cargaría en la 5070), quedaron descartados.

### Qué se midió y con qué hardware

| Medida                                                      | Valor                                                                                           | Dónde y con qué cuidado                                                                                                                                |
| ----------------------------------------------------------- | ----------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Embedding de una pregunta (`bge-m3`, TEI `cpu-1.10`)        | media ≈ 79 ms, p95 ≈ 153 ms (máximo 236,6 ms)                                                   | i5-9400F de 6 núcleos, un solo cliente, en caliente, 183 muestras en dos corridas; el p95 varió ≈2× entre corridas con la PC en uso                    |
| Memoria residente del runtime                               | ≈ 3,1 GiB con `--max-batch-tokens 2048`; ≈ 10 GiB sin el flag                                   | Mismos vectores con y sin el flag (diferencia máxima 0,0 en 61 consultas). El flag es obligatorio y un test lo verifica                                |
| Construir el índice (313 fragmentos)                        | ≈ 100–121 s en CPU                                                                              | Un cliente, lotes de 16; es lo que tarda cada backend al arrancar con un corpus o un modelo nuevo                                                      |
| Búsqueda en PostgreSQL (filtro de permisos + coseno exacto) | p50 8,6 ms sobre 313 fragmentos                                                                 | Escaneo exacto, sin índice aproximado                                                                                                                  |
| Llamada de «Más detalle»                                    | p50 ≈ 1,2–1,5 s (1,23 s con el prompt final; 1,53 s con una versión anterior), p95 ≈ 1,9–2,1 s  | RTX 3070, llama-server, Qwen3-8B Q4_K_M, un slot de 16.384, sin caché de prompt en RAM; las abstenciones tardan 0,4–0,8 s; la memoria de GPU no cambia |
| Costo de la **siguiente** llamada SQL                       | reprocesa ≈ 14.970 tokens de prefijo, ≈ +6,7 s de prefill (6.754 ms frente a 46 ms en caliente) | Mismo servidor. Dos «Más detalle» seguidos cuestan lo mismo que uno: el costo es de salir del prefijo, no se suma por llamada                          |

**Esa penalidad no es nueva.** `SQL → redacción → SQL` con el prompt real de redacción dio la misma penalidad (+6,7 s): con un solo slot, cualquier llamada con otro prompt de sistema entre dos preguntas de datos hace que la segunda reprocese el prefijo, y la redacción ya lo hacía. «Más detalle» agrega un +6,7 s **nuevo** sólo cuando entre dos preguntas de datos no habría corrido ninguna otra llamada con un prompt distinto (frecuencia sin medir).

### Presupuesto de la llamada de detalle

El prefijo estable de «Más detalle» es el prompt de la corrida C del spike y el mensaje lleva la pregunta original y el artículo renderizado como texto plano. En el spike los pedidos midieron 724–1.796 tokens de entrada (mediana 1.126) y las salidas 18–142 tokens, contra un contexto de **16.384** tokens y un tope de salida de **400** (`Asistente:Ayuda:TopeDeTokensDelDetalle`). Un test renderiza cada artículo del snapshot con una pregunta de 2.000 caracteres y falla si supera una cota de caracteres calculada con una relación caracteres por token conservadora (2,0, frente a 3,45–3,76 medidos); el artículo más largo más esa pregunta ronda los 8.700 caracteres, y la cota es de 25.824. Un artículo futuro que no entre falla en el CI en vez de recortarse en silencio.

### Producción: sin medir

**Nada de lo anterior se midió en producción.** Producción usa el Ollama compartido con `qwen3.5:9b` (arquitectura híbrida, con una caché de prefijo que se comporta distinto, §6) en una RTX 5070 y un host con un i9: la magnitud de los +6,7 s, que no se acumulen, la latencia de la llamada y la del embedding **no se pueden trasladar**. Tampoco se midió concurrencia sobre el runtime de embeddings ni la fracción de turnos reales que se redactan con modelo. La calidad de la prosa de «Más detalle» se midió con Qwen3-8B, no con `qwen3.5:9b`.

La abstención de «Más detalle» ante un artículo equivocado **no es determinista** con temperatura 0 en el servidor local de la PC de prueba (el mismo caso se abstuvo en una corrida y no en dos idénticas); no hay datos de `qwen3.5:9b`.

### Medición posterior al despliegue (tarea 12 del change) — pendiente

> **Pendiente. No hay datos acá todavía.** Lo completa quien opera, después de desplegar. Informa, no bloquea.

| Medida                                                                                                                        | Cómo                                                                                                                                                                                                                                                                                                                                                                                                                                                                             | Resultado                   |
| ----------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------- |
| Caché de prefijo y latencia de una pregunta SQL **precedida por «Más detalle»**, frente a una precedida por otra pregunta SQL | De `registro_operativo`: `tokens_de_cache` (`prompt_eval_cached_count` de Ollama) y `latencia_ms` de los turnos SQL, según qué turno del mismo actor los precede (orden por `ocurrido_en`). Los dos registros no se pueden cruzar a propósito y `categoria` vive sólo en el analítico, que no guarda la hora: un turno de detalle se reconoce en el operativo por su entrada de ~1–2 mil tokens frente a los ~15 mil de uno SQL. Conviene una ventana acordada con un solo actor | _sin medir (staging, prod)_ |
| Latencia del embedding de la pregunta por host (p50 y p95)                                                                    | Del log del carril de ayuda (milisegundos por turno) y de `GET /info`/`docker stats` en cada host; se registra además en [infra/README.md §2c](../../infra/README.md#2c-runtime-de-embeddings-del-índice-de-ayuda)                                                                                                                                                                                                                                                               | _sin medir (por host)_      |
| Memoria residente de `arsdocendi-embeddings` y duración de la indexación al arrancar                                          | `docker stats --no-stream arsdocendi-embeddings` y la línea de log del indexador «Índice del Centro de ayuda construido» (generación, modelo, dimensión, fragmentos, milisegundos), o «al día» si no hubo que reconstruir                                                                                                                                                                                                                                                        | _sin medir (por host)_      |

## Fuentes

**Motores y `sm_120`**

- vLLM:
  - Dockerfile: https://github.com/vllm-project/vllm/blob/main/docker/Dockerfile
  - Prefix caching: https://github.com/vllm-project/vllm/blob/main/docs/features/automatic_prefix_caching.md
  - Structured outputs: https://github.com/vllm-project/vllm/blob/main/docs/features/structured_outputs.md
  - Métricas: https://docs.vllm.ai/en/stable/usage/metrics/
  - KV FP8: https://vllm.ai/blog/2026-04-22-fp8-kvcache
- Issues de vLLM:
  - #47749 (NVFP4 en GeForce)
  - #41651 (FlashInfer + KV FP8 en `sm_120`)
  - #37242 (5090 y WSL2: CUDA graphs, FP8)
  - #58849 (pin memory en WSL2)
  - #45238 y #37554 (caché en modelos híbridos)
  - #55766 y #53912 (Qwen3.5: NaN y MTP+APC)
  - #58192 (cola con 503)
  - #35574 y #37794 (thinking que no se apaga)
- llama.cpp:
  - README del server: https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md
  - Benchmarks en RTX 50: https://github.com/ggml-org/llama.cpp/discussions/15013
  - Escalado con batch: https://github.com/ggml-org/llama.cpp/discussions/18030
  - #27148 (caché de slots ociosos que restaura KV ajeno)
  - #22384 (reproceso en híbridos)
- SGLang: https://github.com/sgl-project/sglang/issues/19637 · https://github.com/sgl-project/sglang/issues/42012
- Kernels de Blackwell de consumo: https://github.com/lna-lab/blackwell-geforce-nvfp4-gemm
- Ollama: https://github.com/ollama/ollama/issues/18581

**Benchmarks**

- Inferencia privada en Blackwell de consumo: https://arxiv.org/abs/2601.09527
- Qwen3-8B y 14B en RTX 5070: https://smeltcore.com/recipes/qwen3-8b-on-rtx-5070-q4-k-m-gguf-via-ollama-or-llama-cpp/ · https://smeltcore.com/recipes/qwen3-14b-on-rtx-5070-q4-k-m-gguf-via-ollama-or-llama-cpp
- Comparaciones llama.cpp vs vLLM: https://developers.redhat.com/articles/2026/06/15/llamacpp-vs-vllm-choosing-right-local-llm-inference-engine · https://llmkube.com/blog/qwen3-6-27b-bakeoff

**Modelos y text-to-SQL**

- Qwen: https://huggingface.co/Qwen/Qwen3-8B · https://qwen.readthedocs.io/en/latest/deployment/vllm.html · https://huggingface.co/Qwen/Qwen3.5-9B
- Especialistas en SQL:
  - OmniSQL: https://github.com/RUCKBReasoning/OmniSQL
  - XiYanSQL-QwenCoder: https://github.com/XGenerationLab/XiYanSQL-QwenCoder
  - Arctic-Text2SQL-R1: https://arxiv.org/pdf/2505.20315
  - LIMIT: https://arxiv.org/html/2609.24186
- Benchmarks y calidad de los benchmarks:
  - nl2sql-onprem-bench: https://github.com/beskvladimir-create/nl2sql-onprem-bench
  - Reflect-SQL (Claude en BIRD): https://arxiv.org/pdf/2609.02944
  - Errores de anotación en BIRD/Spider: https://www.vldb.org/cidrdb/papers/2026/p5-jin.pdf
- Técnicas:
  - Decodificación restringida (XGrammar): https://arxiv.org/pdf/2411.15100
  - Selección de ejemplos (DAIL-SQL): https://github.com/BeachWang/DAIL-SQL
  - Reescritura vs historial completo: https://www.mdpi.com/1999-5903/17/11/527
  - Prefix caching con tráfico multi-tenant: https://dev.to/marcuswwchen/prefix-caching-in-vllm-under-multi-tenant-agent-traffic-5e2j
