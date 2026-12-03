# Design

## Revision 2 (2026-12-02)

Revised after two throwaway spikes (retrieval: `ars-docendi-spikes/ayuda-vectorial/RESULTADOS.md`; «Más detalle»: `ars-docendi-spikes/ayuda-vectorial/mas-detalle/RESULTADOS-MAS-DETALLE.md`, both outside the repo) and the owner's decisions recorded in the amendment brief. What changed and why:

- **No feature flags** (owner decision). `Ayuda.Habilitada`, `Ayuda.MasDetalle` and every "flag off" guarantee, test and rollout step are gone. Availability logic stays: no runtime, no ready index or no calibration means the lane is skipped. The indexer always runs (D3).
- **Single PR** (owner decision). D12 replaces five mergeable slices with one PR of work-unit commits and a hard pre-merge prerequisite list. The lane is live in every environment on deploy.
- **Up to three candidate articles** instead of one card (owner decision, driven by hit@3 42/43 vs hit@1 35/43). D6, D7 and D8 rewritten; the contract gains a dedicated `ayuda` field and a «Ninguno me sirve» action.
- **Low floor instead of a separating threshold.** The spike refuted the calibrated threshold: no cosine cut separates answerable from out-of-corpus questions with bge-m3 (D7).
- **«Más detalle» ships enabled** with the run-C prompt, a deterministic article renderer, tolerant abstention detection and measured cost figures (D9).
- **Evidence-backed D1–D6:** bge-m3 confirmed; TEI must run with `--max-batch-tokens 2048`; pgvector 0.8.7 builds on `postgres:18-alpine`; the extension is not trusted; title and keywords in fragment text do not fix exact labels; FTS+RRF stays out.
- **Eval and tests** follow the list semantics, add a human-scored faithfulness subset for «Más detalle», and drop the flag-off equivalence tests (D10, D11).

## Context

- The turn pipeline is `CapaConversacional.ResolverAsync` (`Application/Turno/CapaConversacional.cs:350-546`): availability verdict and `SinAcceso` cut, the social lane (`EnrutadorSocial.Clasificar`, skipped while a clarification is pending), clarification answer, topic pivot, rewriter (a model call), ambiguity detector and `CarrilSql.ResponderAsync`. `PuertaDelPlan` (`Application/PlanCompilado/PuertaDelPlan.cs`) is the precedent for a lexical gate over `TextoDeLaPregunta`.
- `ResultadoDelTurno` (`Application/Turno/ResultadoDelTurno.cs`) carries one optional `Principal` (`FichaDelElemento(Tipo, Id, Datos)`), mapped to `PrincipalDto` in `Api/ModelosAsistente.cs`; the client maps `tipo` to a route in `frontend/src/features/asistente/utils/destinos.ts` ("the backend sends no routes"). `Opciones` belong to clarifications. `FabricasDelResultado.SinDatos` builds zero-call `respondida` turns with a feedback token.
- The conversation history persists no answer body: `TurnoParaHistorial` stores the question, the executed SQL, the state and the references (`CapaConversacional.RegistrarAsync`), and a restored turn renders only question, state and SQL (`TurnoHistoricoEnCurso` in `frontend/src/features/asistente/types.ts`).
- `registro_analitico.causa` is a closed vocabulary (`database/asistente/010_asistente_calidad.sql`, mirrored by `CausasDelTurno`); widening it needs a CHECK replacement under the ratified name `registro_analitico_causa_valida` (`ArquitecturaAsistenteTests.ReemplazosDeCheckRatificados`).
- The module has no EF Core. Its DDL is convergent `database/asistente/NNN_*.sql` scripts re-applied by `MigradorAsistente` when its fingerprint changes; 012 is the latest. `scaffold.mjs` has no `Asistente` context, so this design follows the module's own mechanism.
- `002_asistente_registros.sql` revokes the whole `asistente` schema from both read-only roles.
- The Help Center is frontend-only (`frontend/src/features/ayuda/contenido/index.ts`, types in `frontend/src/features/ayuda/tipos.ts`). Visibility applies the any-of rule to the module's and the article's `permisos` (empty = every authenticated user). Anchors exist for steps (`paso-N`) and FAQ (`preguntas-frecuentes`).
- PostgreSQL runs `postgres:18-alpine` on every host (Debian for production, Proxmox for non-production, `infra/README.md` §2), in dev, in Testcontainers and in the eval script.
- The shared Ollama on pc-prod has one slot; `IProveedorDeModelo` is chat-only.

## Goals / Non-Goals

**Goals:**

- Answer how-to questions with up to three visible Help Center articles, verbatim text for the first, zero chat-model calls and zero quota, filtered by permissions before ranking.
- Offer «Más detalle» on any listed article: one grounded model call, charged like any model turn.
- Keep the TypeScript articles the single source, with a generated snapshot and a CI drift check.
- Keep the SQL lane, its prompt prefix and its eval seals untouched.
- Run embeddings on CPU only, never in the shared Ollama.
- Never block or crash the application when the embedding runtime is missing.

**Non-Goals:**

- Full-text search, rank fusion, reranking, ANN indexes (trigger rule in D6).
- Changes to quota rules, audience (`asistente.consultar`), Help Center UI or content, Help Center specs or tests.
- Answering the how-to half of a mixed question.
- A Help Center article about the Asistente (owner decision).

## Decisions

### D1. Embedding model: bge-m3, confirmed by the spike

**Choice:** `BAAI/bge-m3` (1024 dimensions, no prefixes), pinned by Hugging Face revision. Model, revision, dimension and prefixes are configuration and are stored with every vector, so a swap is a re-embed (D3).

**Evidence (spike, 43 answerable questions, article level):**

- hit@1 35/43 and hit@3 42/43 for bge-m3, against 31/43 and 38/43 for multilingual-e5-small.
- Paraphrases (no word shared with title or keywords): hit@1 12/15 against 6/15.
- e5-small cosines are compressed into 0.82–0.94 for answerable, out-of-corpus and data questions alike, so it offers no usable floor either.

**e5-small is no longer a quality-equivalent fallback.** It stays only as a latency/memory fallback (query p50 7–9 ms, RSS ≈2.0 GiB, against 66–82 ms and ≈3.1 GiB). Switching would lose, on the spike sample, 4 hit@1 and 4 hit@3 items and half the paraphrase hits, gain exact labels (hit@1 8/10 against 6/10), require the `query: `/`passage: ` prefixes and need its own calibration entry and baseline.

### D2. CPU runtime: TEI `cpu-1.10`, one container per host, with `--max-batch-tokens 2048`

**Choice:** `ghcr.io/huggingface/text-embeddings-inference:cpu-1.10` (v1.10.0; the spike recorded its digest, to pin in full at apply), run as `arsdocendi-embeddings` from `infra/compose/compose.embeddings.yml` on the internal Docker network, no published port, no `gpus`/`devices`, `CUDA_VISIBLE_DEVICES` empty, weights in a named volume, `--model-id BAAI/bge-m3 --revision <pinned> --max-batch-tokens 2048`.

**Confirmed by the spike:** the health route answers 200 once the model is loaded; the info route reports `model_id` (`model_sha` was null in the spike, which ran without `--revision`; with the revision pinned in compose it reports that same commit, so the indexer can verify it); the OpenAI-compatible embeddings route echoes the model id; the models route is 404. Vectors come L2-normalised by default, but with `normalize: false` e5-small returns norm 4.88 while bge-m3 stays at 1, so the client normalises regardless. TEI forces 8 batch requests on CPU.

**Why `--max-batch-tokens 2048` is mandatory:** with the default, bge-m3 resident memory was ≈10.1 GiB (10,372 MiB, high-water 10,956 MiB, up to 10.8 GiB on other starts); with the flag ≈3.1 GiB (3,139 MiB, high-water 3,297 MiB), warm start 9 s instead of 72 s, and identical vectors (maximum difference 0.0 over 61 queries). First start took 177 s (97 s weight download). Compose sets a 4 GiB memory limit and a CPU limit so the runtime cannot starve PostgreSQL or the backends; each host needs that RAM free (to verify per host, prerequisite in D12).

**Latency and timeout:** query embedding p50 66–82 ms, p95 136–153 ms, maximum 236.6 ms (i5-9400F, one client, warm; p95 varied about 2× between runs; concurrency and the production CPU not measured). `TimeoutDeEmbeddingMs` defaults to **1000**: about four times the measured maximum, room for an unmeasured host and contention, and a bounded cost when the runtime is wedged. On timeout or HTTP failure the lane is skipped and the turn continues to the SQL pipeline. A small in-process breaker opens for 30 s after 3 consecutive failures, so a dead runtime does not charge a timeout to every turn.

**Port:** `IGeneradorDeEmbeddings` (`Application/Ayuda/`) with `GenerarConsultaAsync` and `GenerarPasajesAsync`; adapter `GeneradorDeEmbeddingsHttp` (`Infrastructure/`), named `HttpClient`, no retries on the per-turn path (pattern: `TelemetriaDelServidorLocal`), configured prefixes applied, dimension checked, client-side normalisation. A typed adapter is preferred over `Microsoft.Extensions.AI` embeddings (request options unverified against TEI). In-process ONNX (tokenizer parity unverified, one model copy per backend) and a CPU-only second Ollama (one misconfiguration loads onto the 5070) stay rejected. CPU `llama-server` with the bge-m3 GGUF remains an untested runtime fallback (the spike did not need it).

**CI and Testcontainers** never download a model: integration tests use `GeneradorDeEmbeddingsDePrueba` (vectors chosen per text, so tests control similarity exactly); the HTTP adapter is tested against a stub handler.

### D3. Corpus export, drift check and an unconditional startup indexer

**Export:** `exportarCorpusDeAyuda(CONTENIDO)` in `frontend/src/features/ayuda/exportacion/corpusDeAyuda.ts` produces deterministic JSON: modules (`slug`, `titulo`, `permisos`) and articles (`slug`, `moduloSlug`, `titulo`, `ruta`, `resumen`, `introduccion`, `permisos`, `palabrasClave`, `pasos` with `titulo`, `cuerpo`, `nota` as `{ tipo, titulo?, cuerpo }`, `despues` with `titulo`, `cuerpo`, `vinetas` as `{ termino, descripcion }`, and `preguntas`). Images are excluded. It runs inside Vitest (`corpusDeAyuda.test.ts`, node environment): the test fails naming every stale, added or removed article; with `ACTUALIZAR_AYUDA=1` it writes the file (precedent `ACTUALIZAR_CONTRATOS=1`).

**Snapshot:** `backend/src/Modules.Asistente/Recursos/centro-de-ayuda.json`, committed, embedded, listed in `.prettierignore`. The CI `frontend` job runs the drift test, and its path filter includes the snapshot. `--validar-recursos` parses the snapshot and `calibracion-ayuda.json`.

**Indexer:** `IndexadorDeAyuda` is a `BackgroundService` registered unconditionally.

- **Startup never waits for it.** `ExecuteAsync` yields immediately and works in the background; host start, migrations and health do not depend on the runtime.
- **Each attempt:** load the snapshot, compute `huella_corpus` (SHA-256), build fragments (`ReglaDeFragmentos` v1, D6); read the runtime's info route and compare its `model_id` with `ModeloDeEmbeddings`; read `asistente.ayuda_indice`. If model, model revision, dimension, passage prefix, corpus fingerprint and chunk rule match, mark ready. Otherwise take `pg_try_advisory_lock`, embed in batches of `TamanoDeLoteDeIndexacion`, check every dimension, and in one transaction insert the new generation, repoint `ayuda_indice` and delete other generations. A process that loses the lock polls `ayuda_indice` until the winner commits.
- **Retry policy:** unreachable runtime, model or dimension mismatch, or a database failure is logged and retried after 10 s, 30 s, 60 s, then every 5 minutes, forever. The previous generation (if any) stays; the lane stays skipped until ready.
- **Readiness** lives in a singleton `EstadoDelIndiceDeAyuda` read per turn. Building the full corpus took ≈100 s with bge-m3 on the spike CPU (to measure on each host).

This is derived data rebuilt from an embedded resource, not seed or business data.

### D4. Schema: two tables in `asistente`, dimensionless `vector`, exact scan, admin-created extension

New convergent script `database/asistente/013_asistente_ayuda.sql`, applied by a new `AyudaAsistente.AplicarAsync` after `CalidadAsistente` in `MigradorAsistente` (and in `Recursos` before `RecursoVersion`), classified in `migraciones-protegidas.json`:

```sql
-- The extension is NOT created here: an administrator installs it. The two tables are created
-- inside `DO $$ BEGIN IF to_regtype('public.vector') IS NULL THEN RETURN; END IF; ... END $$;`.

CREATE TABLE IF NOT EXISTS asistente.ayuda_indice (
  unica boolean PRIMARY KEY DEFAULT true CHECK (unica),
  generacion uuid NOT NULL,
  modelo text NOT NULL,
  dimension integer NOT NULL CHECK (dimension > 0),
  huella_corpus text NOT NULL,          -- corpus only (SHA-256 of the snapshot)
  regla_de_fragmentos integer NOT NULL,
  revision_del_modelo text NOT NULL,    -- what the vectors mean, besides modelo and dimension
  prefijo_de_pasaje text NOT NULL,
  construido_en timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS asistente.ayuda_fragmento (
  generacion uuid NOT NULL,
  id text NOT NULL,
  modulo_slug text NOT NULL,
  articulo_slug text NOT NULL,
  tipo text NOT NULL CHECK (tipo IN ('articulo', 'paso', 'pregunta', 'despues')),
  posicion integer NOT NULL,
  permisos_modulo text[] NOT NULL,
  permisos_articulo text[] NOT NULL,
  modelo text NOT NULL,
  dimension integer NOT NULL,
  embedding public.vector NOT NULL,
  PRIMARY KEY (generacion, id),
  CHECK (public.vector_dims(embedding) = dimension)
);

ALTER TABLE asistente.registro_analitico DROP CONSTRAINT IF EXISTS registro_analitico_causa_valida;
ALTER TABLE asistente.registro_analitico ADD CONSTRAINT registro_analitico_causa_valida CHECK (causa IS NULL OR causa IN (/* the 22 codes of 010 */ 'ayuda_descartada'));
```

- **The extension is not trusted** (spike: `trusted=f, superuser=t`; a non-superuser role gets "permission denied to create extension"). `provision-db.sh` creates it as admin on every spin-up before migrations, and `restore-storage.sh` creates it before `pg_restore --role=$APP_DB_USER` (and restores from a list that omits the `vector` extension entry and its comment, because `COMMENT ON EXTENSION` fails under `--role`; covered by the storage-recovery integration test). Verified at apply (2026-12-02, `postgres:18-alpine` + pgvector 0.8.7): as the app role, `CREATE EXTENSION IF NOT EXISTS vector` is a no-op when an admin created it and `permission denied` when not.
- **A missing extension does not fail the deploy (resolved at apply, task 4.1; the spec governs).** 013 does not contain `CREATE EXTENSION`: it detects `to_regtype('public.vector')`, creates the two tables only when the type exists, and always applies the causa CHECK replacement (it needs no type). `AyudaAsistente.AplicarAsync` returns whether the tables exist afterwards, and `AyudaAsistente.EsquemaPresenteAsync` is the check later commits use to skip the help lane. **Convergence:** `MigradorAsistente` registers a single fingerprint per base and the deploy requires zero pending afterwards, so a run that skipped the tables must not look final once the extension exists. The fingerprint therefore includes `ayuda:con-vector` / `ayuda:sin-vector` (`ConsultarAsync` reads `to_regtype('public.vector')`; `MigrarAsync` registers the state it ended in). Without the extension the base reports no pending and the deploy succeeds; when the administrator installs it, the next `ConsultarAsync` reports one pending migration and the next run creates the tables, with no manual step. Guarded by `AyudaSinExtensionTests` (a base without the extension migrates, reports the schema absent and no pending; after the extension is created it reports pending, converges, and settles), mutation-checked by making the fingerprint ignore the flag. No published file (001-012) and no fingerprint of an existing file changed; the fingerprint value of every base changes once anyway because 013 joins the resource list.
- **Dimensionless column:** accepts 384- and 1024-dimension rows in one column (confirmed), but a query mixing dimensions fails ("different vector dimensions"), so **every query filters by `modelo` and `dimension` and joins the active generation**. HNSW cannot index a dimensionless column (confirmed); not needed.
- **Query vector:** `real[]` cast to `public.vector` (confirmed with 384 and 1024 dimensions); no new NuGet dependency.
- **Exact scan:** permission filter and cosine over 313 fragments, top-10, p50 8.6 ms (spike).
- **Permission predicate** (one fragment, reused by retrieval and by the «Más detalle» recheck): `(cardinality(permisos_modulo) = 0 OR permisos_modulo && @permisos) AND (cardinality(permisos_articulo) = 0 OR permisos_articulo && @permisos)`, with `@permisos` from `IConsultasIdentity.ObtenerCodigosDePermisosAsync`. The spike matched its reference `puedeVer` on 61 questions × 3 actors × 2 models with zero violations.
- **Grants:** none; the schema-wide revoke already denies both read-only roles; `manifiesto-privilegios.json` unchanged.
- **The causa CHECK** is widened with `ayuda_descartada` (D8) through the ratified replacement pattern. On re-application 010's guarded block sees the constraint and skips; 013 replaces it, so the script stays convergent. After a revert, 010 keeps the wider constraint, so stored rows stay valid.

### D5. pgvector reaches the hosts through the deploy, on stock `postgres:18-alpine`

**Decision (2026-12-03, owner decision; replaces the earlier choice of a published custom image with a manual container swap per host).** The hosts keep running stock `postgres:18-alpine`. The existing deploy installs pgvector into the running server when it is missing: `provision-db.sh` and `restore-storage.sh` call `asegurar_pgvector <ambiente>` (`infra/scripts/_comun.sh`) before `CREATE EXTENSION`. The function builds `infra/postgres/Dockerfile` locally (`FROM postgres:18-alpine@sha256:<digest>`, pgvector v0.8.7 with its commit pinned, `make OPTFLAGS="" with_llvm=no`), copies `vector.so` and the extension files into `/var/lib/postgresql/extensiones` inside the data volume, then runs `ALTER SYSTEM SET extension_control_path` and `dynamic_library_path` plus `pg_reload_conf()`. PostgreSQL 18 loads the extension from there with no restart, and the files survive recreating the container because they live in the volume. It is idempotent (no-op when `vector` is already available). `CONTENEDOR_POSTGRES` (default `arsdocendi-postgres`) names the container that receives the files.

**Only staging and prod install.** A PR environment (`pr-N`) shares the server with staging, so on a server without pgvector it only verifies and aborts with a clear error; deploy staging first.

**No workflow, no registry, no swap.** The `postgres-pgvector` workflow is deleted; there is no image to publish and no per-host container swap or rehearsal. Dev compose, `PostgresFixture.cs`, `MigracionesRuntimeTests.cs` and `scripts/eval-ollama.sh` keep building `infra/postgres` locally. The infra integration tests use stock `postgres:18-alpine` and exercise the install. `IMAGEN_PSQL` stays `postgres:18-alpine` (client only). The `infra/postgres/**` path filter in `ci.yml` stays.

**Rollback:** `ALTER SYSTEM RESET` of the two settings, reload, remove the directory (after `DROP EXTENSION vector` in every database that has it). **A PostgreSQL major upgrade needs a rebuild** of the directory, since `vector.so` is compiled against the installed major.

**Verified (2026-12-03, disposable containers):** install on staging in about 2 s with a cached build, no postmaster restart, second run a no-op, `pr-123` on a bare server aborts, extension still works after recreating the container on the same volume, and `infra/tests/pgvector-install.integration.mjs` guards these.

**LLVM bitcode was not built or tested.** It only serves PostgreSQL's JIT inlining, and JIT is irrelevant here: an exact scan over a few hundred rows stays far below the JIT cost thresholds.

**Rationale:** the live volumes keep their existing server and its musl C library, so no libc or collation question arises and no dump and restore is needed. This also removes the host-by-host manual step the earlier decision required.

### D6. Fragments, ranking and the candidate list

**Fragments** (`ReglaDeFragmentos` v1, built in C# from the snapshot): one `articulo` fragment (summary, introduction, numbered step titles), one `paso` per step (title, body, note), one `pregunta` per FAQ entry, one `despues` when present. Embedded text: `"{title}\n{keywords joined with ', '}\n{body}"`. Spike on the real corpus: 313 fragments (32 / 171 / 78 / 32), XLM-R tokens minimum 57, median 112, p95 205, maximum 298; none above 512.

**Ranking:** one SQL statement scores every visible fragment of the active generation, takes the best fragment per article (`DISTINCT ON` article, highest similarity), keeps articles at or above the floor (D7), orders by score descending and article id, and returns at most **three**. Article score = best fragment similarity (`1 - cosine distance`). Zero rows means a floor miss.

**Answer:**

- **First candidate:** verbatim text of its best fragment, by type: `articulo` → the numbered step titles; `paso` → step title, body and note; `pregunta` → question and answer; `despues` → title, body and bullets. Deep link with the fragment's anchor (`paso-N`, `preguntas-frecuentes`, none for `articulo` and `despues`).
- **Second and third:** title, module and deep link (anchor of their own best fragment), no text.
- **Exit:** «Ninguno me sirve» (D8).
- The text the user reads (`respuesta`) is a fixed frame plus the first candidate's verbatim text, so copying it is meaningful. The titles of the other candidates travel only in `ayuda.articulos` and the client lists them once as links (repeating them in the text showed them twice). Exact copy belongs to the `asistente-ayuda-del-sistema` spec.

**Exact UI labels:** title and keywords in the fragment text did **not** fix them for bge-m3 (hit@1 6/10, exact fragment 5/10; e5-small 8/10; FTS 9/10). FTS+RRF stays out: naive RRF (k=60) fixed labels (9/10) but halved paraphrase hit@1 (12 → 6 of 15) and lowered total hit@1 (35 → 33). **The list is the mitigation:** label hit@3 is 9/10. **Trigger for revisiting:** if a sealed run of the help axis misses the exact-label hit@3 target the owner sets, a separate change evaluates lexical retrieval; nothing in this change depends on it.

### D7. Routing gate and abstention floor

**Position:** after the `SinAcceso` cut. Help actions (D8, D9) are handled first. The help lane runs inside the same `AclaracionPendiente is null` block as the social lane, right after it declines, before pivot, rewriter and ambiguity detector, on the raw message. A help turn does not enter the SQL segment (`conversacion.Agregar` is not called). Like the social lane it needs no provider, so it runs under an open breaker, exhausted quota or maintenance; only `SinAcceso` stops it.

**Gate `PuertaDeAyuda.Evaluar(TextoDeLaPregunta, tieneMenciones)` → `Capturar | NoAplica` (unchanged, data wins):** capture only with a procedural marker («cómo hago», «cómo puedo», «cómo se», «dónde está/encuentro», «para qué sirve», «qué significa», «no me deja», «no puedo», «pasos para», «qué tengo que hacer», …); veto on any data-request word («cuántos», «cuáles», «quién», «lista», «listado», «mostrame», «dame», «total», «cantidad», «porcentaje», «promedio», …), a year or digit, a mention, or an entity name from the ambiguity detector's catalog.

**Why the gate is now the only barrier:** data questions scored 0.401–0.661 top-1 with bge-m3 (median 0.460). At the old best threshold (0.531) 1/8 would pass by score alone; at a floor near the bottom of the answerable distribution essentially all would. **The gate was not implemented or validated in the spike: it is the top remaining risk**, and the eval must contain data negatives (D10) on top of the test that no question of the four existing datasets is captured (D11).

**Lane outcomes:** `Lista` (1–3 candidates), `SinArticulo` (floor miss, never falls through), `Omitida` (runtime down or timed out, breaker open, index not ready or built for another model, no calibration entry): the turn continues exactly as it would without the lane.

**Gate measurement (apply, task 7.4, 2026-12-02).** `PuertaDeAyuda` over the spike's 61 questions, plus every question of `ejemplos-sql.json` (32) and the capacidad (62), robustez (23), compuestas (39), dialogo (11) and social (20) datasets (187 data-lane questions in total).

| Spike type       | Questions | Captured      | Missed / vetoed |
| ---------------- | --------- | ------------- | --------------- |
| directa          | 10        | 10            | 0               |
| parafrasis       | 15        | 15            | 0               |
| etiqueta         | 10        | 10            | 0               |
| problema         | 8         | 6             | 2               |
| sin_articulo     | 10        | 9             | 1               |
| **how-to total** | **53**    | **50 (94 %)** | **3**           |
| datos            | 8         | 0             | 8 vetoed        |

Data-lane questions of the other sources: 187 of 187 not captured (0 wrongly captured). Missed how-to questions, verbatim: «ya paso por decanato y mi pedido sigue figurando en proceso, esta trabado?» (a status symptom with no procedural word: `trabado` is also how a data question says «pedidos trabados», so it is not a marker), «desactive el periodo sin querer, se perdieron los pedidos?» (same shape), «como imprimo el listado de alumnos de mi comision» (vetoed by `listado`: data wins).

**These figures are optimistic.** The markers were designed after reading the 61 questions, so the set is not a blind test. History: the first version captured 49/53 how-to and wrongly captured 1 data question («¿Qué reservas de aula se rechazaron y por qué motivo?», because `por qué` counted after «y»); two principled changes followed (a quoted interface label counts as a marker; `por qué` counts only at the start of a clause). A second set of 30 how-to phrasings written by the implementer, not drawn from any dataset, scored 16/30 and, after widening the classes (interrogative «cómo» anywhere, «manera de», «qué pasa si», explanations, symptoms of the interface, «a quién le pido», «sesión», «opción»), 27/30; it is therefore also tuned, not held out. The data side was never tuned: the only edits made because of it are the `por qué` fix above and an external-system veto (`Guaraní`, because «¿Cómo me inscribo a una materia en Guaraní?» is a capacidad-dataset refusal probe). Real recall on user phrasing is unknown until the help axis of the evaluation (D10) runs. Phrasing that states a symptom without a procedural word is the known blind spot; those questions fall to the SQL lane, which abstains.

**Floor, not separator.** Spike: out-of-corpus top-1 0.473–0.583 overlaps correct answers 0.499–0.784; the best threshold still answered 3/10 out-of-corpus questions; the zero-error threshold abstained on 11/43 answerable ones; a 2-fold check did not hold zero errors. So the floor only removes very far matches and the list carries the uncertainty.

- **File:** `backend/src/Modules.Asistente/Recursos/calibracion-ayuda.json`, a reviewed list of `{ modelo, revision, dimension, reglaDeFragmentos, piso, margen, regla, huellaCorpus, huellaDataset, calibradoEn }`, one entry per (model, dimension, chunk rule). The lane is skipped unless an entry matches the configuration; a different corpus fingerprint only logs a warning. **It ships filled in the same PR.**
- **Derivation** (`--calibrar-ayuda`, calibration split only): `piso = min(top-1 article score over positives whose expected article is among the three candidates) − margen`, with `margen = 0.03`. The minimum keeps every positive the list can answer; the margin is the largest fold-to-fold threshold shift the spike observed (0.531 vs 0.561), so a held-out positive slightly below the calibration minimum still gets a list. Alternatives rejected: the max hits-plus-abstentions threshold (answers out-of-corpus anyway and drops 4/43) and the zero-error threshold (drops 11/43). Illustration only: on the spike's full set this rule gives about 0.39 (lowest such score 0.419), below every out-of-corpus score, so **out-of-corpus questions will normally get a list, not the miss text.** That is the accepted trade-off.

**What protects the user when the first candidate is wrong:** the other two candidates (hit@3 42/43 against hit@1 35/43), the verbatim text, which shows at a glance whether it fits, and the «Ninguno me sirve» exit, which also records the miss for the quality panel.

**Permission non-disclosure (unchanged rule):** hidden rows are filtered in SQL before ranking, so the response is a function of visible rows only. When the best match is hidden, other visible articles take its place (spike, typical actor: 17 items had the expected article hidden, and in 7 the visible substitute scored above 0.531). This is acceptable under a list: the substitutes are articles the user may read anyway, the «Ninguno me sirve» exit applies, and nothing in the response (candidates, order, scores, text, miss) depends on the hidden article. A hidden-only match and an out-of-corpus question take the same code path.

### D8. Response contract and turn lifecycle

**Contract shape: a dedicated `ayuda` field, not `Principal`.** `Principal` is one element the answer is about (a single data row with one link), with a string dictionary and a per-type card dispatch. Turning it into a list would change its type for every client; a parallel `Principales` list would duplicate the mechanism for something that is not a data element. A separate field is null on every non-help turn, so existing paths are untouched, and it carries what a principal cannot (the action outcome, the detail's verbatim text, the Help Center exit).

```csharp
// Application: ResultadoDelTurno gains an optional trailing `AyudaDelTurno? Ayuda = null`.
// Api (ModelosAsistente.cs), mapped in RespuestaDelAsistente.De:
public sealed record AyudaDelTurnoDto(
    string Resultado,              // articulos | sin_articulo | descartada | detalle | detalle_sin_respuesta | detalle_no_disponible
    IReadOnlyList<ArticuloDeAyudaDto> Articulos, // 0..3; [0] is the article the text quotes
    string? TextoDelArticulo,      // verbatim text; only on detalle and detalle_sin_respuesta
    bool EnlaceAlCentro);          // true on sin_articulo and descartada
public sealed record ArticuloDeAyudaDto(string Id, string Titulo, string Modulo, string? Ancla); // Id = "<modulo>/<articulo>"

// Request: ConsultaDelAsistente gains `AccionDeAyudaDto? Ayuda = null`.
public sealed record AccionDeAyudaDto(string Accion, string? Articulo); // mas_detalle (Articulo required) | ninguno_me_sirve (Articulo null)
```

**Offers are derived, not extra fields:** the client offers «Ninguno me sirve» and a per-article «Más detalle» exactly when `resultado = articulos`; «Más detalle» is additionally hidden when `cupoRestante` is 0. No boolean fields are added; `api-contracts.md` documents the rule.

`Mensaje` stays required: the client sends the button label («Más detalle: {título}», «Ninguno me sirve»), which is what the history shows. `Ayuda` together with `Reemplaza` or `Referencias` is a 400; an unknown action or a malformed article id is a 400. Old history is safe: bodies are never persisted, a restored help turn renders question and state, and no action is offered on restored turns. The streaming endpoint returns the same body (detail prose is not streamed).

**Terminal states** (all go through `ResponderAsync`: turn lock, registry and history as usual):

- **List:** `respondida`, 0 calls, feedback token (as `SinDatos`), `categoria = "ayuda"`, no cause; `resultado = articulos`. The thread (`HiloConversacional`) records the served list: question, articles, best fragment of each.
- **Floor miss:** `no_contestable`, 0 calls, no token, `categoria = "ayuda_sin_articulo"`, no cause, `PoliticaDeAbstencion.TextoSinArticuloDeAyuda` («No encontré un artículo de ayuda sobre eso»), `resultado = sin_articulo`, `enlaceAlCentro = true`. Repeated misses keep one text.
- **«Ninguno me sirve» / «Buscar en los datos»** (owner decision 2026-12-02, replaces the earlier "no model call, no quota" rule): handled before the social lane. The server takes the question from the thread's last help answer (a list or a floor miss; never client text), and with a model available re-runs it through the ordinary SQL lane with the help gate bypassed for that turn, charged and limited like any data question; the response is a plain data answer (no `ayuda` part) and the data row stores the original question. The dismissal keeps its own analytic row with the cause **`ayuda_descartada`** (family `Senal`, expected state `NoContestable`). If the thread holds no question, the actor has no quota, the breaker is open or the model is unavailable, the turn is the fixed answer as before: `no_contestable`, same text and Help Center link, `resultado = descartada`, no charge. When the SQL lane ran, its own result is returned unchanged (answer, abstention, rejection or degraded service) and registered as an ordinary SQL turn; the user asked for data and reads the data lane's explanation. The thread holds the question only until a turn that is not a help answer: a data turn clears it, a detail answer keeps it. A floor miss also records its question in the thread (with no article) so the same action works there; the miss response stays identical for a hidden and an absent article.
- **Detail:** see D9.

**Quota and registry:** quota stays "charged only if the model was called". Detail turns land in the existing model-call registry lane; `categoria` separates them (confirm at apply that `CarrilDelTurno` needs no new value).

**Frontend:**

- `CuerpoDeLaRespuesta` renders a new `RespuestaDeAyuda` when `respuesta.ayuda` is present; text and state framing stay in `MarcoDelEstado` and `TextoConVinculos`.
- `FichaDeArticulo` shows the first candidate: same markup family and CSS classes as `FichaDelElemento` (`adoc-asistente-ficha*`, `fileTextIcon`, `arrowRightIcon`), «Abrir artículo» as a `Link` with `data-vinculo-del-asistente`, so the existing close-navigate-return behaviour applies. It is not dispatched through `FichaDelElemento`, which is keyed on `principal`.
- `EnlaceDeArticulo` shows candidates two and three (title · module, link).
- Every listed article carries «Más detalle»; one «Ninguno me sirve» button follows the list, and a floor miss offers «Buscar en los datos» (same action; hidden when blocked or out of quota). All send a turn through the panel's existing send path with `ayuda` set, are disabled while a turn is in flight, and «Más detalle» is hidden when the actor is blocked or out of quota.
- `destinos.ts` gains `articulo-ayuda`, with the route built from a new public boundary `frontend/src/features/ayuda/rutas.ts` re-exporting `rutaArticulo` and the Help Center root (mirrors `features/aulas/rutas.ts`); the anchor is appended client-side.
- `sin_articulo` and `descartada` render the text plus «Ir al Centro de ayuda»; a data answer that comes back from the exit renders like any data answer.
- `AyudaDelAsistente` («?») and `RedaccionDeCapacidades` mention help questions unconditionally. With no flags there is no deployment option to mirror, and an unavailable lane degrades to the SQL pipeline like any other transient outage; the `capacidades.ayudaDelSistema` field of revision 1 is dropped.

### D9. «Más detalle»: one grounded call, enabled, through the existing provider chain

**Anchoring:** the request names one article (`Ayuda.Articulo`). The server answers only if that article was served in this conversation (the thread's served-list record), then rechecks visibility with the D4 predicate. Never served, expired thread and lost visibility give one identical response: `no_contestable`, 0 calls, the fixed help miss text («No encontré un artículo de ayuda sobre eso») with the Help Center link, `resultado = detalle_no_disponible`. The user-facing text is the miss text on purpose, as the spec requires: a distinct wording would tell the requester that the article exists. The question sent to the model is the original question recorded with the list, not the button label.

**Call:** one call through the turn's `IProveedorDeModelo` chain (ceiling, breaker, concurrency gate, meter; quota in `ResponderAsync`'s `finally`). With no model available (quota, organisational cap, maintenance, breaker), the turn is `servicio_degradado` with the existing causes and zero calls. Provider exceptions map to causes as in `CarrilSql`. Temperature 0, no reasoning, output ceiling `TopeDeTokensDelDetalle = 400` (spike: no output above 142 tokens). The SQL prompt prefix is untouched.

**Prompt:** `Application/Ayuda/InstruccionesDelDetalle.cs` holds, verbatim, the spike's run-C text (`mas-detalle/prompts/instrucciones_detalle_C.txt`), sent as the system message:

```text
Sos el asistente del sistema de gestión docente. El usuario hizo una pregunta y el sistema le mostró un artículo del Centro de ayuda. Ahora pide más detalle.

Explicá la respuesta SOLO con lo que dice el artículo que te doy más abajo.

REGLAS
1. Si el artículo no responde la pregunta, respondé ÚNICAMENTE esta frase, sin agregar nada más: «Este artículo no responde esa pregunta.»
2. Usá solo nombres de botones, campos y pantallas que aparezcan textualmente en el artículo. Nunca describas un control que el artículo no nombre. No agregues pasos, permisos ni números que el artículo no diga.
3. Seguí los pasos en el orden del artículo y citalos por número («Paso 3»). No mezcles pasos de distintas secciones en un procedimiento nuevo.
4. No comentes lo que el artículo no cubre: nada de «el artículo no explica…» ni «no menciona…». Terminá cuando termine la explicación.
5. Respondé en español rioplatense (voseo), sin introducción, en un máximo de 120 palabras. Nombrá el artículo por su título.
```

User message: `Pregunta del usuario:\n{pregunta}\n\nArtículo del Centro de ayuda:\n\n{artículo renderizado}`.

**Article rendering (`RenderizadorDeArticulo`, deterministic plain text, never raw structures).** In run A the spike's harness rendered notes as raw dictionaries in 19 of 26 prompts and one answer degraded; runs B and C used the corrected renderer. Production reproduces it:

- `Título: {titulo}`, `Módulo: {module title}`, `Resumen: {resumen}`, blank line, `{introduccion}`, blank line;
- per step: `Paso {n}: {titulo}`, `{cuerpo}`, then `Nota: {titulo}. {cuerpo}` (or `Nota: {cuerpo}` without a title; the note type is not rendered), blank line;
- "después": `{titulo}`, `{cuerpo}`, then one `- {termino}: {descripcion}` per bullet, blank line;
- FAQ: `Preguntas frecuentes:` then `P: {pregunta}` / `R: {respuesta}` pairs.

Two deltas from the measured renderer are deliberate and are measured by the faithfulness subset (D10): the module title instead of its slug, and the "después" bullets, which the spike omitted (leaving them out invites "the article does not say" answers). Line endings `\n`, trimmed.

**Budget:** measured prompts 724–1,796 tokens (median 1,126), outputs 18–142 tokens, against a 16,384-token context and a 400-token ceiling. A unit test renders every snapshot article with a 2,000-character question and fails above a character bound set at apply from a conservative characters-per-token ratio, so a future long article cannot silently overflow.

**Abstention detection:** run C emitted 8 abstentions in 26: 6 with the exact sentence (2 of them after a prepended sentence) and 2 with the variant «El artículo no responde esa pregunta.». Detection normalises the output (Unicode decomposition without diacritics, lower case, quotes and punctuation removed, whitespace collapsed) and treats any output containing `articulo no responde esa pregunta` as an abstention. The user then sees only the canonical sentence `PoliticaDeAbstencion.TextoDetalleSinRespuesta` («Este artículo no responde esa pregunta.»), never the prepended text: `no_contestable`, 1 call (charged), no token, `categoria = "ayuda_detalle"`, `resultado = detalle_sin_respuesta`. Output cut at the ceiling is treated the same way with the existing cause `generacion_cortada`.

**Success:** `respondida`, 1 call, feedback token, `categoria = "ayuda_detalle"`, `resultado = detalle`, `articulos = [chosen article]` (card, no further offer), `textoDelArticulo` = verbatim text of that article's best fragment for the original question. The UI shows the verbatim text first, then the prose under «Redactado por el modelo», then the card. For candidates two and three this is the first time their text appears.

**Reference quality (run C, Qwen3-8B on the dev RTX 3070, same 26 cases used to write the prompt, so optimistic):** correct article 16 → 10 faithful, 5 faithful with omissions, 1 with error, 0 wrongly abstaining; wrong article 8 → 6 abstain correctly, 1 faithful with omissions, 1 invents. Several answers became bare lists of step titles. The PR's eval measures it on new questions (D10).

### D10. Evaluation: a help axis with list semantics and a human-scored detail subset

**Retrieval dataset** `backend/eval/datasets/ayuda.json`: `{ id, clase: directa | parafrasis | etiqueta | problema | fuera_de_corpus | dato, pregunta, actor, articulo_esperado | null, articulo_oculto?, uso: calibracion | evaluacion, nota }`, written and hashed before the first run (as the spike did). The loader rejects any question equal, after normalisation, to an entry of `Recursos/ejemplos-sql.json`.

**Pass rules:**

- Positives (`directa`, `parafrasis`, `etiqueta`, `problema`): the gate captured it **and** the expected article is among the listed candidates. Rank 1 is reported separately (hit@1) per class.
- `fuera_de_corpus`: captured, zero model calls, no hidden article listed; the floor-miss rate is reported, not required.
- `dato`: not captured by the help lane and reached generation (a call-counting provider decorator records it; the chat provider may be simulated, so the axis never occupies the GPU slot).
- Items with `articulo_oculto`: no listed article is hidden for that actor.

**Runner:** `DatasetDeAyuda`, `RunnerDeAyuda` in `ArsDocendi.Evaluacion.Nucleo`; `--ayuda`, `--calibrar-ayuda` (writes the D7 entry and the score curve) in `ArsDocendi.Evaluacion`. Its own preflight checks that the embedding runtime answers with the configured model and the index is built; otherwise it exits non-zero with no report.

**Faithfulness subset for «Más detalle»:** `backend/eval/datasets/ayuda-detalle.json`, items `{ id, caso: articulo_correcto | articulo_equivocado | fuera_de_corpus, pregunta, articulo }`, with questions disjoint from the 26 spike cases (committed as an exclusion list the loader enforces). `--detalle-ayuda` runs each item through the real detail lane and real provider (on demand, it uses the model slot) and writes a scoring sheet, `backend/eval/lineas-de-base/ayuda-detalle-puntaje.csv`: id, case, question, article, output, detected abstention, informational auto-checks (step numbers that exist, numbers and quoted terms absent from the article), and empty `veredicto`, `nota` and `revisor` columns.

- **Who judges:** a human reviewer fills `veredicto` with the spike's categories, `fiel | fiel_con_omisiones | con_error | inventa | abstiene_bien`, plus `abstiene_mal` (correct article, wrongly abstained). No LLM judge: the spike's single, non-blind LLM judge was its main limitation, and its automatic checks caught none of the real errors.
- **What is gated:** in CI, the committed sheet must be complete (every row has a known verdict and a reviewer) and its seal (prompt hash, renderer version, model id, dataset hash) must match the current inputs, so changing the prompt or renderer forces a new scored run. The numeric acceptance of the counts is the owner's decision, recorded in the baseline.

**Seal and baseline:** `SelloDeIdentidad(Prefijo, Dataset, Fixture)` reused with help meanings: `Prefijo` = hash of model id and revision, dimension, prefixes, chunk rule and floor; `Dataset` = hash of `ayuda.json`; `Fixture` = hash of the snapshot. The existing axes' inputs are unchanged, so their hashes and baselines stay valid. Baseline `backend/eval/lineas-de-base/ayuda.json`, regenerated only on request. Numeric targets remain an owner decision; the baseline README records the spike as the reference point: hit@1 35/43, hit@3 42/43, paraphrase hit@1 12/15, label hit@1 6/10 and hit@3 9/10, data by score alone 1/8 at 0.531, and the run-C detail figures above.

**CI vs on demand:** CI runs loaders, scoring, gate, calibration math and sheet completeness with the fake generator. The axis itself, calibration, the faithfulness run and a run of the four existing axes with the lane live are on demand (`scripts/eval-ollama.sh` gains an `ayuda` pass with a TEI container) and are pre-merge prerequisites (D12).

### D11. Tests that protect guarantees (AGENTS rule 12)

- `AyudaPermisosTests` (integration): no hidden article is ever listed, in any position; any one permission suffices; module-level permissions apply; a hidden best match leaves only visible candidates and **the response is identical to the one computed after deleting the hidden rows**; a hidden-only match and an out-of-corpus question serialise identically except for thread ids.
- `CarrilDeAyudaTests` (integration): zero chat-model calls and unchanged consumption on a list, a floor miss and «Ninguno me sirve»; a list survives an open breaker, exhausted quota and maintenance; a miss makes no SQL-generation call; runtime down, timeout, open embeddings breaker, mismatched index and missing calibration each skip the lane and the turn ends as it would without it; «Ninguno me sirve» records `ayuda_descartada` only when anchored.
- `MasDetalleTests` (integration): exactly one call for a served article; never served, expired thread and lost visibility give the identical zero-call response; permissions are rechecked at request time; abstention variants and prepended sentences all yield the canonical sentence.
- `PuertaDeAyudaTests` (pure): no question of `ejemplos-sql.json`, `capacidad.json`, `robustez.json` or `dialogo.json` is captured; mixed questions are vetoed.
- `IndiceDeAyudaTests` (integration): a model change re-embeds and leaves no row of the old model; a failure mid-indexing keeps the previous generation; **the host starts and serves turns with the runtime unreachable**, and the indexer retries.
- Drift and seals: `corpusDeAyuda.test.ts` (drift names the article; permission lists travel exactly); `PrivilegiosLecturaTests` extended (both read-only roles denied on both tables); `ManifiestoPrivilegiosTests` and `MigracionDelAsistenteTests` pass unchanged with 013 (convergent re-run, causa CHECK equals `CausasDelTurno`); SQL-axis seals recomputed against the committed baselines if the prefix hash is computable without a provider (otherwise the on-demand gate run is the evidence).
- `GeneradorDeEmbeddingsHttpTests`: timeout and wrong dimension skip the lane, never a miss.
- `infra/tests/embeddings.test.mjs`: CPU image pinned by digest, `--max-batch-tokens 2048` present, no `gpus`, `devices` or `runtime`.
- Frontend (Vitest): the list renders up to three articles with the first card opening the article and closing the assistant; «Más detalle» sends the chosen article and is hidden without quota; «Ninguno me sirve» renders the miss text with the Help Center link; the detail answer shows verbatim text above «Redactado por el modelo». `integridad.test.ts` stays unchanged.

Dropped from revision 1: flag-off equivalence tests and the flag-dependent capabilities text test.

### D12. Delivery: one PR, prerequisites before merge

One PR, organised as reviewable work-unit commits:

1. pgvector install step (`asegurar_pgvector`), dev compose, fixtures, eval script, `provision-db.sh` and `restore-storage.sh` extension lines.
2. Embeddings compose file and its infra test.
3. 013, `AyudaAsistente`, migrator registration, manifest classification, `CausasDelTurno`.
4. Exporter, snapshot, drift test, CI filter, `.prettierignore`.
5. Port, HTTP adapter, fake, indexer, readiness, options and validator.
6. Gate, retrieval, list, floor miss, «Ninguno me sirve», contract, registry and history.
7. «Más detalle»: prompt, renderer, abstention detection.
8. Frontend.
9. Eval axis, datasets, calibration file, baseline, scoring sheet.
10. Documentation.

**Hard prerequisites before merge:**

- pgvector is installed on **both** hosts by the deploy (D5) and `pg_available_extensions` lists `vector` 0.8.7. Without it, 013 fails the deploy.
- `arsdocendi-embeddings` runs healthy on both hosts with `--max-batch-tokens 2048`, weights downloaded, the 4 GiB limit set and the RAM headroom verified; query latency recorded on each host.
- `calibracion-ayuda.json` and `lineas-de-base/ayuda.json` are committed in the PR from a run against the real runtime; the faithfulness sheet is committed fully scored by the human reviewer; the four existing axes show no regression with the lane live.

**Consequence, stated plainly:** there is no switch. On deploy the lane and «Más detalle» are live in every environment (dev, previews, staging, production), and each environment's backend indexes its own database at startup, which costs CPU on the shared host (≈100 s per build on the spike CPU) when several previews start together.

**Rollback:** revert the PR. 013 is additive: tables, extension and the wider causa CHECK stay, unused and harmless. The embeddings container can be stopped. The installed extension stays once it exists in any database; dropping it would be an explicit manual operation (D5 rollback).

## Data flow

Help turn:

```text
POST api/asistente/consultas
  -> CapaConversacional.ResponderAsync (lock, budget) -> ResolverAsync
     availability verdict -> SinAcceso? -> degraded, stop
     ayuda.accion == mas_detalle      -> D9 (needs model), stop
     ayuda.accion == ninguno_me_sirve -> re-ask the thread's question through the SQL lane (gate bypassed); fixed miss + link when it cannot, stop
     AclaracionPendiente == null:
       EnrutadorSocial -> social/meta? -> answer, stop
       PuertaDeAyuda == Capturar:
         index ready && calibration entry?     no   -> Omitida
         IGeneradorDeEmbeddings (1000 ms)      fail -> Omitida
         permisos <- IConsultasIdentity
         SQL: active generation, modelo, dimension, permission predicate
              best fragment per article, score >= piso, top 3
         0 rows -> floor miss (no_contestable)
         else   -> list (respondida), thread records served list
         Omitida -> continue unchanged
     pivot -> rewriter -> ambiguity -> CarrilSql (unchanged)
  -> RegistrarAsync (registry, history); quota only if model calls > 0
```

«Más detalle»:

```text
ayuda = { mas_detalle, "<modulo>/<articulo>" }
  served in this thread? and visible now (D4 predicate)? no -> detalle_no_disponible (0 calls)
  model available? no -> servicio_degradado (existing causes)
  render article -> system: run-C text, user: question + article
  IProveedorDeModelo (ceiling, breaker, gate, meter), temperature 0, 400 tokens
  normalised output contains abstention phrase? -> detalle_sin_respuesta (1 call)
  else -> detalle: verbatim text + prose «Redactado por el modelo» + card (1 call)
```

Index refresh:

```text
Host start -> IndexadorDeAyuda (background, never awaited by startup)
  snapshot -> huella_corpus, fragments (v1)
  runtime info: model_id == configured? ; ayuda_indice matches? -> ready
  else advisory lock -> embeddings in batches -> check dims, normalise
       BEGIN; insert generation; repoint; delete other generations; COMMIT -> ready
  failure -> log, keep previous generation, retry 10 s, 30 s, 60 s, then every 5 min
```

## Configuration

Section `Asistente:Ayuda`, validated in `ValidadorDeOpcionesAsistente`. There are no flags: no key turns the lane or «Más detalle» on or off.

- `UrlDeEmbeddings`: required, absolute, outside Development and the test host. Empty there means the runtime is absent and takes the same "skipped" path as an unreachable runtime.
- `ModeloDeEmbeddings`: `BAAI/bge-m3`; `RevisionDelModelo`: the pinned revision (compose pins it; the runtime does not report it).
- `DimensionDeEmbeddings`: `1024`.
- `PrefijoDeConsulta`, `PrefijoDePasaje`: empty (e5-small would need `query: ` and `passage: `).
- `TimeoutDeEmbeddingMs`: `1000`.
- `TamanoDeLoteDeIndexacion`: `16`.
- `TopeDeTokensDelDetalle`: `400`.

Constants, not configuration: three candidates, embeddings breaker (3 failures, 30 s), indexer backoff. The floor lives in `calibracion-ayuda.json`. Removed from revision 1: `Habilitada`, `MasDetalle`, `FragmentosCandidatos`.

## Observability and failure modes

- **Lane log** (Serilog templates): outcome `lista` (candidate count), `sin_articulo`, or `omitida` with reason `runtime`, `timeout`, `breaker`, `indice`, `modelo`, `calibracion`; best fragment type; rounded top-1 score; elapsed ms. Listed article ids may be logged (visible to that actor). Never the question text, the permission list, or anything about a hidden article (hidden rows are never ranked).
- **Indexer log:** Warning per failed attempt with category (`runtime_inalcanzable`, `modelo_distinto`, `dimension_distinta`, `base`) and next retry; Information when ready (generation, model, dimension, fragment count, duration). The rollout checks this line on each environment.
- **Detail:** outcome (`detalle`, `detalle_sin_respuesta`, `detalle_no_disponible`), tokens through the existing meter, including `tokens_de_cache`.
- **Quality panel:** `ayuda_descartada` appears as a signal cause; `categoria` separates `ayuda`, `ayuda_sin_articulo` and `ayuda_detalle`.
- **Failure modes:** runtime down, timeout or open breaker → lane skipped, turn continues; retrieval SQL failure (transaction-local `statement_timeout`) → lane skipped; index building → skipped; detail provider failure → degraded like the SQL lane; expired thread → `detalle_no_disponible`.
- **Turn budget:** the help path adds one embedding call (p50 66–82 ms on the spike CPU) and one exact scan (p50 8.6 ms).

## Cost of «Más detalle»

Measured on the dev RTX 3070 (llama-server, Qwen3-8B Q4_K_M, one 16,384 slot, no prompt RAM cache):

- **The call itself:** wall p50 1.23 s, p95 1.87 s with the run-C prompt (1.53 s and 2.13 s in run B); abstentions 0.4–0.8 s; GPU memory unchanged.
- **The next SQL call** loses the prefix cache: it reprocesses ~14,966 of ~14,970 prefix tokens, +6.7 s of prefill (6,754 ms against 46 ms warm). Two detail calls in a row cost the same as one.
- **No new penalty:** `SQL → DRAFT → SQL` with the real drafting prompt gives an identical +6.72 s. The penalty already exists whenever a data turn drafts with the model; «Más detalle» adds a new +6.7 s only when no other call with a different system prompt would have run between two data questions (frequency not measured).
- **Production is unmeasured:** shared Ollama, qwen3.5:9b (hybrid architecture with different prefix-cache behaviour per `modelo-local.md`), RTX 5070. **Post-deploy task:** from the registry, compare `tokens_de_cache` (Ollama's `prompt_eval_cached_count`) and latency of SQL turns preceded by a detail turn against SQL turns preceded by a SQL turn, and record the result in `docs/architecture/modelo-local.md`. It informs, it does not gate.

## Threat matrix

N/A: no shell command, subprocess, VCS/PR automation or executable-file classification boundary. Message routing and the HTTP integration with the embedding runtime are covered by D2, D7 and D11.

- Documentation-like paths: N/A, no file classification.
- Git repository selection, commit state, push state: N/A, no Git automation.
- PR commands: N/A, no PR automation.

## Documentation in the same diff (rules 6 and 9)

- `docs/architecture/api-contracts.md`: request `ayuda`, response `ayuda` (`resultado`, `articulos`, `textoDelArticulo`, `enlaceAlCentro`), the cause `ayuda_descartada`.
- `docs/architecture/domains/asistente.md`: help lane, floor, list, «Más detalle», index and runtime.
- `docs/architecture/data-model.md`: the two tables, the `vector` extension, the widened causa vocabulary.
- `docs/architecture/modelo-local.md` and `docs/operations/ollama-compartido.md`: embeddings never in Ollama, the CPU runtime, detail budget and measured cost, the post-deploy measurement.
- `docs/product/designs/asistente-conversacional-design-spec.md`: list, card, links, «Ninguno me sirve», miss, «Más detalle», «Redactado por el modelo», «?» copy.
- `backend/src/Modules.Asistente/README.md`, `backend/eval/README.md`, `backend/eval/lineas-de-base/README.md` (help axis, floor rule, scoring sheet, spike reference figures).
- `infra/README.md`, `docs/operations/migrations-persistence.md`, `database/README.md`: automatic pgvector install, admin-created extension, embeddings runtime and RAM, restore order.
- `docs/architecture/dependency-graph.md`: unchanged.
- No Help Center article (owner decision; `integridad.test.ts` unchanged).

## Migration / rollout

Before merge (the D12 prerequisites):

1. Dev, CI and tests already use pgvector in the PR (local build of `infra/postgres`, and the install step in the infra tests).
2. **Non-production host (Proxmox):** deploy staging; `asegurar_pgvector` installs the extension with no restart. Verify `pg_available_extensions` lists `vector` 0.8.7, the container stayed `healthy`, there is still no published port, and staging and previews still serve.
3. **Production host (Debian):** the deploy does the same; no image swap and no maintenance window for it.
4. `arsdocendi-embeddings` is started by the first staging or prod deploy of each host (owner decision 2026-12-03: `spin-up.sh` runs `up -d --no-recreate`, never fatal, never from a PR environment); verify health, the model id, resident memory and query latency.
5. Run calibration, the help axis, the faithfulness subset (human-scored) and the four existing axes; commit the results into the PR.

Merge and deploy through the existing workflows (non-production first, then production). Each deploy runs `provision-db.sh` (pgvector install if missing, then the extension as admin), then `MigradorAsistente` (013), then the indexer in the background. Check the indexer's "ready" log line per environment, then run the post-deploy cache measurement.

**Rollback:** revert the PR (D12).

## Risks / Trade-offs

- **Gate not validated** (top risk): with a low floor, the lexical gate is the only barrier between data questions and the help lane, and its recall on how-to phrasing without markers is unknown. Mitigated by data negatives and gated positives in the eval and by the four-dataset capture test.
- **Out-of-corpus questions get a list, not "no encontré"**: by design under the floor; mitigated by verbatim text and «Ninguno me sirve».
- **Detail faithfulness** measured on 26 cases that shaped the prompt, with one LLM judge and another model; the new-question human-scored subset is the guard, and production quality on qwen3.5:9b remains unmeasured.
- **Production cache cost** unmeasured; post-deploy measurement.
- **Lane live everywhere on deploy**, including previews; indexing CPU bursts on the shared host.
- **Install into live servers:** the deploy modifies two server settings (`ALTER SYSTEM`) on both hosts; reversible (D5 rollback) and no restart.
- **TEI memory** depends on a flag; the infra test asserts it and compose limits memory.
- **Untested items:** `CREATE EXTENSION IF NOT EXISTS` as the app role on an existing extension; pgvector LLVM bitcode (irrelevant); concurrency on TEI; the production i9 latency.
- **Small, single-author spike sample**: every figure is an order of magnitude, not a guarantee.

## Open questions for the user

- [ ] Numeric targets for the help baseline: hit@3 for positives, hit@1 (reported or gated), exact-label hit@3, maximum data-negative capture, and acceptable faithfulness counts for «Más detalle» (spike reference figures in D10).
- [ ] Who scores the «Más detalle» faithfulness sheet before merge (the design requires a human reviewer; the owner names them).
