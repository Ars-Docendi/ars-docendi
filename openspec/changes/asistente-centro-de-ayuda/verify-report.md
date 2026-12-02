```yaml
schema: gentle-ai.verify-result/v1
evidence_revision: sha256:2eb881f62fcbf28497e098260c55d33016b44f31d2d559f53f027eebc86e0364
verdict: fail
blockers: 0
critical_findings: 0
requirements: 33/42
scenarios: 100/111
test_command: dotnet test --solution backend/ArsDocendi.slnx
test_exit_code: 2
test_output_hash: sha256:7288e3b4a48d3b8ad60e041a33f7a719867acf796957283886018f228d46818f
build_command: dotnet build backend/ArsDocendi.slnx -c Release
build_exit_code: 0
build_output_hash: sha256:57685465aea860f256ab872a5a87867a2754080662893aa41e6125e42946633a
```

## Verification Report

**Change**: `asistente-centro-de-ayuda`
**Mode**: Standard (Strict TDD not active)
**Branch**: `feature/asistente-centro-de-ayuda` at commit `a8ca7d30`, compared with `develop`

### Verdict

PASS WITH WARNINGS on the implementation; the native envelope reads `fail` and the change is not archive-ready.

No security, data or migration defect was found: the permission filter, the «Más detalle» path, the HTTP contract, the registry rows and the three architecture exceptions all hold. The warnings are a lexical gate that captures plausible data questions, two stale-wording divergences, small non-disclosure and byte-for-byte nits, and tasks that stay open by design (owner and operator work that blocks merge, task 11.7).

Why the envelope says `fail`: `gentle-ai sdd-verify-validate` refuses a passing verdict when a test command exits non-zero (here the one accepted environment-dependent failure, exit 2) or when scenarios are not all covered by a passing test (100 of 111; the rest are implemented but untested, implemented differently, or operator-only). The counts and exit code are real and were not adjusted. There are 0 CRITICAL findings and 0 blockers in the code; the route forward is the owner and operator tasks, not `sdd-apply`.

### Findings

#### CRITICAL

None found.

#### WARNING

**W1. The help gate captures plausible data questions that are not in any dataset.**

- Where: `backend/src/Modules.Asistente/Application/Ayuda/PuertaDeAyuda.cs:158-159` (any non-participial «cómo» and any «dónde» is a marker), consumed at `backend/src/Modules.Asistente/Application/Turno/CapaConversacional.cs:637-650` (a captured question that misses answers the fixed text and never reaches the SQL lane).
- Evidence: a throwaway test (deleted afterwards) called `PuertaDeAyuda.Evaluar` on 12 Spanish questions I wrote, none with a digit, a data word, a mention or a catalog entity. All 12 returned `Capturar`. At least nine are plainly data questions: «¿Dónde se dictan las materias de primer año?», «¿Cómo está distribuida la carga horaria de los docentes?», «¿Cómo se distribuyen las designaciones entre departamentos?», «¿Dónde están las aulas disponibles mañana?», «¿Cómo viene la ocupación de las aulas?», «No encuentro los docentes con designaciones vencidas», «¿Cómo fue el desempeño de los docentes del área de sistemas?», «¿Cómo están las comisiones del turno noche?», «¿Dónde dicta clase el docente que ingresó el mes pasado?». The existing test `PuertaDeAyudaTests.No_captura_ninguna_pregunta_de_datos_de_los_catalogos_ni_de_los_datasets` passes only because the markers were tuned against those same 187 questions (the design and `docs/architecture/domains/asistente.md` say so honestly).
- Why it matters: spec requirement «The help lane runs after the social lane and before the SQL lane» says a data question MUST NOT be captured, and the constraint is not to degrade the chatbot. A captured data question gets an unrelated article list or the fixed «No encontré un artículo de ayuda sobre eso», and the data answer is lost. Production exposure is currently nil because the lane is inactive until a calibration entry is committed (tasks 1.8 and 10.15), but the evaluation that will decide the targets cannot see this class.
- Fix direction: before the owner sets the data-negative capture target (task 10.1), add held-out data negatives led by «cómo» and «dónde» without data words to `backend/eval/datasets/ayuda.json` (the data-class items), or close the hole in the gate (for example require a procedural object after «cómo» and «dónde»: verb of action plus a system noun, or the interface vocabulary). Record the measured data-negative capture rate on that held-out class in the baseline. The documentation should name this class as a known blind spot.

**W2. «Más detalle» serves only the most recent list of the conversation (known divergence, confirmed).**

- Where: `backend/src/Modules.Asistente/Application/Conversacion/HiloConversacional.cs:79-86` (`UltimaListaDeAyuda` is replaced by every list) and `backend/src/Modules.Asistente/Application/Ayuda/CarrilDeDetalle.cs:77-83`.
- Evidence: read of both files. The spec says an article listed anywhere in the same conversation may be detailed; an article from an earlier list gets `detalle_no_disponible`. The frontend already hides buttons on older lists (`RespuestasDeAyuda.test.tsx`, «Una lista que ya no es la del hilo»), so the user cannot hit it from the UI; it is a contract narrowing only.
- Fix direction: keep the wording of the delta specs and `docs/architecture/api-contracts.md` in line with the code («listed by the last list of the thread»), or store every served article id per thread.

**W3. Offers are derived from `ayuda.resultado`, truncated or empty detail output shows the fixed sentence (known divergences, confirmed).**

- Where: `backend/src/Modules.Asistente/Api/ModelosAsistente.cs:51-85` (no offer fields), `backend/src/Modules.Asistente/Application/Ayuda/CarrilDeDetalle.cs:150-170`.
- Evidence: read. Both are documented in `docs/architecture/api-contracts.md`. The spec text for «Offers are present only when they can be served» and «An article that does not answer the question yields a fixed sentence» still describes marks and does not mention truncation or empty output.
- Fix direction: amend the delta specs before archive so the archived specs match the code.

**W4. The detail lane logs a distinct reason for a hidden article.**

- Where: `backend/src/Modules.Asistente/Application/Ayuda/CarrilDeDetalle.cs:115` logs `sin_visibilidad` at Information, while a never-served article logs `no_listado`.
- Evidence: read. The design (Observability section) says nothing about a hidden article is ever logged. No article id, actor or text is in the line, and the HTTP response is identical for both causes (verified by `MasDetalleTests.Never_served_expired_and_unknown_articles_give_the_identical_zero_call_answer` and `Permissions_are_rechecked_when_the_detail_is_requested`), so the requester learns nothing; only an operator reading logs can tell. No test pins the log content.
- Fix direction: log one reason for all three not-served causes (`no_servido`), keep the specific reason only in a debug-free counter or drop it.

**W5. Deploy ordering hazard of the new `provision-db.sh` step.**

- Where: `infra/scripts/provision-db.sh` (new `CREATE EXTENSION IF NOT EXISTS vector` under `psql -v ON_ERROR_STOP=1`) and `infra/scripts/restore-storage.sh`.
- Evidence: read. On a host that still runs the plain `postgres:18-alpine` image the statement fails and aborts provisioning, so any deploy or preview created after merge and before the image swap (tasks 1.1, 1.2, 1.4) fails. `infra/README.md` section 2a documents the swap and the order. The restore script change (filtered `pg_restore --use-list`) is covered only by `infra/tests/storage-recovery.integration.mjs`, which I did not run.
- Fix direction: make the swap of the non-production image a stated precondition of merging (task 11.7 already blocks), and run the integration scripts once on a disposable host.

**W6. Tests that claim more than they assert.**

- `backend/tests/ArsDocendi.IntegrationTests/Asistente/AyudaContratoHttpTests.cs:85-105`: the title says «before anything is charged or written» but the body asserts only the 400 and zero embedding calls. A regression that charged quota or wrote history before returning 400 would pass.
- `backend/tests/ArsDocendi.IntegrationTests/Asistente/AyudaContratoHttpTests.cs:111`: the name `A_valid_more_detail_request_is_not_served_yet…` is stale; the test now pins the never-listed path.
- Fix direction: assert the remaining quota and the absence of a history row in the 400 theory; rename the second test.

#### SUGGESTION

- S1. With the lane unavailable, a captured question still reads the entity catalog before the lane notices (`CapaConversacional.cs:637` runs before `CarrilDeAyuda.ResolverAsync` checks `indice.Disponible`). When no chat model is available the SQL lane would not have read it, so for that case the turn is not strictly what it was; a catalog read failure would now fail the turn instead of degrading it. Check `estado.Actual.Disponible` before `NombraUnaEntidad`.
- S2. `AccionDeAyudaDto.IdDeArticuloValido` uses `$` in the regex, which also matches a trailing newline (`ModelosAsistente.cs:51-53`). Harmless (the id is then compared ordinally with the served list and refused), but `\z` is stricter.
- S3. `013_asistente_ayuda.sql` drops and re-adds the `causa` CHECK on every run, which validates the whole `registro_analitico` table under a lock. Acceptable at current size and ratified in `ArquitecturaAsistenteTests`, worth noting for a large registry.
- S4. No test for an actor with an empty permission list (only `asistente.consultar` was tested as the minimum). The SQL handles an empty array, but it is not pinned (`AyudaPermisosTests`).
- S5. The eval CLI flag `--ayuda` changed meaning (it was the usage text); the comment in `Program.cs` and `backend/eval/README.md` say so, but any external script that used it as usage now starts the help axis.

### Security and non-disclosure review (highest priority)

Result: no path found where an article the actor may not see is listed, hinted, linked or distinguishable from an absent one.

- Retrieval SQL (`backend/src/Modules.Asistente/Infrastructure/ConsultasDeAyuda.cs`): the permission predicate is in the same `WHERE` as the model and dimension filters, before `DISTINCT ON`, the floor and the `LIMIT`, on the module and the article lists, so a hidden article never competes for a position. `cardinality(...) = 0` means everyone; zero permissions matches only fully public articles; both lists must pass (same as the frontend `visibilidad.ts`). Every value is a parameter (`consulta`, `modelo`, `dimension`, `permisos`, `piso`, `tope`); the only interpolated text is compile-time constants. A statement timeout of 2000 ms is transaction-local; failures raise `FalloDeBusquedaDeAyudaException`, the lane is skipped (search) or fails closed (visibility).
- Tests that would fail: `AyudaPermisosTests` (hidden best match never listed, any-one-permission, module permissions, hidden-only serialises identically to an out-of-corpus question, response equals the one computed after deleting the hidden rows).
- Lane logs (`CarrilDeAyuda.cs`): outcome, count, fragment type, rounded top score, milliseconds, reason; no question, no article text. See W4 for the one detail-lane reason.
- «Más detalle»: the article must be in the thread's last served list (an arbitrary `articulo` id of an existing hidden article is `no_listado`, the same path as a nonexistent one, before any identity or database call); permissions are re-read from identity at request time; a lookup failure fails closed; the response is the same `detalle_no_disponible` with zero calls for never-served, expired and lost-visibility. A different thread of another actor is refused by the existing thread ownership check. Timing differs between never-served (no round trip) and lost-visibility (identity plus one query), but only the actor who was served the article can reach the second path.
- HTTP contract: the 400 rules (`MotivoDeRechazo`) depend only on the shape of the request, never on the article table; `ninguno_me_sirve` and `mas_detalle` cannot be combined with `reemplaza` or `referencias`.
- Registry: a miss, a hidden-only match and «Más detalle» not served write the same fixed text; `ayuda_descartada` is recorded only when the thread holds the list.
- Frontend: links are built only from ids the server sent (`rutaDeArticuloDeAyuda` rejects any id not shaped `modulo/articulo`); the home link comes from `enlaceAlCentro`; the Help Center itself re-applies permissions on open.
- Architecture exceptions (`ArquitecturaAsistenteTests.cs`): `AyudaAsistente.cs` runs only the 013 DDL and two `to_regtype`/`to_regclass` checks; `IndexadorDeAyuda.cs` touches only `asistente.ayuda_indice` and `asistente.ayuda_fragmento` (INSERT, upsert, DELETE of other generations, one advisory lock, counts); `ConsultasDeAyuda.cs` reads only those two tables. None reads another schema or a person-keyed row, so the justification comments are accurate. `manifiesto-privilegios.json` is not in the diff; `PrivilegiosLecturaTests` gained four rows proving both read-only roles are denied `ayuda_indice` and `ayuda_fragmento`.

### "Do not degrade the chatbot" review

- Prompt prefix: no file that feeds the SQL lane prompt (instructions, schema provider, examples, glossary, fixture generator) is in the diff; `SellosDeLosEjesExistentesTests` recomputes the dataset and fixture hashes of the four baselines and proves the schema block never names the help tables. The prefix hash in the four committed baselines was already stale before this change (known) and is not recomputed here.
- SQL lane: the only changes to `CapaConversacional.cs` are the wiring before step 2 and the action branch; `Agregar` is not called for help turns, so the SQL segment is untouched. With the lane unavailable (no runtime, no extension, no calibration, building, breaker open) `CarrilDeAyuda.ResolverAsync` returns `Omitida` and the code continues unchanged (`CarrilDeAyudaTests.When_the_lane_cannot_run_the_turn_ends_as_it_would_without_it`); see S1 for the catalog read.
- Data questions: see W1 (real exposure, currently gated by the missing calibration).
- Startup: `IndexadorDeAyuda` yields first, catches every exception and retries with the backoff 10 s, 30 s, 60 s, then 5 min; `The_host_starts_and_serves_turns_with_the_runtime_unreachable_and_the_indexer_retries` passes. A malformed embedded snapshot would throw in `ValidarRecursos`, which is a build artefact guarded by the drift test; a malformed URL option fails validation on purpose.
- Modified pre-existing tests (all reviewed in the diff): `CausasDelTurnoTests` (the Senal-family assertion widened to the one new cause, no looser), `ArquitecturaAsistenteTests` (three exception entries added with justifications), `PrivilegiosLecturaTests` (four rows added), `ValidacionDeOpcionesTests` (one test added), `CapacidadesTests` (one test added), fixtures (`PostgresFixture`, `MigracionesRuntimeTests` now use the pgvector image; `BancoDelAsistente` gets the two lanes). No assertion was weakened.

### Design conformance (D1 to D12)

| Item                                           | Result                                                                                                                                                                |
| ---------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Timeout of a query embedding 1000 ms           | Followed (`OpcionesDeAyuda.TimeoutDeEmbeddingMs`)                                                                                                                     |
| Breaker 3 failures, 30 s                       | Followed (`GeneradorDeEmbeddingsHttp.FallosParaAbrirElBreaker`, `EsperaDelBreaker`)                                                                                   |
| Indexer backoff 10 s, 30 s, 60 s, 5 min        | Followed (`IndexadorDeAyuda.Esperas`)                                                                                                                                 |
| Floor margin 0.03                              | Followed (`CalibradorDeAyuda.Margen`)                                                                                                                                 |
| Top three                                      | Followed (`CarrilDeAyuda.MaximoDeArticulos`)                                                                                                                          |
| Detail token ceiling 400                       | Followed (`TopeDeTokensDelDetalle`, validated positive)                                                                                                               |
| `--max-batch-tokens=2048`, 4 GiB limit, no GPU | Followed (`infra/compose/compose.embeddings.yml`, `infra/tests/embeddings.test.mjs` checks the absence of gpus)                                                       |
| Pinned image digest and model revision         | Followed; revision `5617a9f6...` equal in compose and in the options default                                                                                          |
| No feature flag                                | Followed; `OpcionesDeAyuda` has no boolean; no switch for the lane or «Más detalle» found                                                                             |
| Single-implementation interfaces               | `IGeneradorDeEmbeddings` (HTTP boundary, test fake) and `IConsultasDeAyuda` (database boundary) have a real external boundary; no speculative abstraction found       |
| Dead UI                                        | None: «Más detalle» is hidden without quota or while blocked, buttons disabled in flight, the exit always available                                                   |
| Deviations reported by the applier             | Confirmed: W2, W3 and the stale prefix hash; the real log lines differ from the design text («Índice del Centro de ayuda construido» and «al día» instead of «ready») |
| Deviations not reported                        | W4 (distinct detail log reason), S1 (catalog read before the availability check)                                                                                      |

### Migrations and data safety

`database/asistente/013_asistente_ayuda.sql` is additive and convergent (`CREATE TABLE IF NOT EXISTS`, guarded by `to_regtype('public.vector')`), creates nothing that needs the extension when it is missing, and replaces only the `causa` CHECK. `MigradorAsistente` puts the presence of the type in the registered fingerprint, so a run without the extension is never final; `AyudaSinExtensionTests` proves convergence once an administrator installs it. No published SQL or migration file was edited; `database/migraciones-protegidas.json` gains one entry; `node scripts/migrations/validate.mjs` passes. Nothing drops, purges or reseeds business data (the indexer only deletes superseded generations of derived data). The restore path creates the extension as administrator first (see W5).

### Documentation

`docs/architecture/api-contracts.md` matches the DTOs: field names (`resultado`, `articulos`, `textoDelArticulo`, `enlaceAlCentro`), the six `resultado` values, the 400 rules and the examples. `docs/architecture/data-model.md` matches 013 (table and column names, the 23-code `causa` vocabulary). The Asistente help copy (`RedaccionDeCapacidades.FraseDeAyuda` and `AyudaDelAsistente.tsx`) mentions help questions. The Help Center does not document the Asistente and `frontend/src/features/ayuda/contenido/` is unchanged (`git diff develop...HEAD --stat` over that directory is empty; the existing integrity test keeps it that way). No doc claims a measurement that was not made: the figures quoted from the spike are labelled as such, production is marked not measured and the post-deploy table is empty.

### Scenario coverage summary

Method: security-critical capabilities (permissions, «Más detalle», contract, index) were checked by reading the test bodies; the rest by matching test titles to scenarios and reading where the title was ambiguous. Counts are therefore approximate to within a couple of scenarios.

| Capability                        | Scenarios | Verified by test | Implemented, untested | Implemented differently | Not implemented |
| --------------------------------- | --------- | ---------------- | --------------------- | ----------------------- | --------------- |
| `asistente-ayuda-del-sistema`     | 27        | 22               | 2                     | 3                       | 0               |
| `asistente-indice-de-ayuda`       | 18        | 15               | 3                     | 0                       | 0               |
| `asistente-eje-ayuda`             | 22        | 22               | 0                     | 0                       | 0               |
| `asistente-superficie-frontend`   | 11        | 11               | 0                     | 0                       | 0               |
| `asistente-contrato-de-respuesta` | 7         | 6                | 0                     | 1                       | 0               |
| `asistente-degradacion`           | 8         | 8                | 0                     | 0                       | 0               |
| `asistente-cuota`                 | 6         | 6                | 0                     | 0                       | 0               |
| `asistente-abstencion`            | 5         | 5                | 0                     | 0                       | 0               |
| `asistente-capacidades`           | 3         | 3                | 0                     | 0                       | 0               |
| `asistente-gate-de-regresion`     | 4         | 2                | 2                     | 0                       | 0               |
| Total                             | 111       | 100              | 7                     | 4                       | 0               |

Scenarios not verified by a passing test:

- `asistente-ayuda-del-sistema` «An actor without the permission gets nothing from the lane»: refused by the existing endpoint authorization (covered for the assistant in general), no help-specific test.
- `asistente-ayuda-del-sistema` «A candidate below the floor is not padded into the list»: the floor is applied in SQL (`puntaje >= @piso`), but no test mixes a candidate above and one below the floor.
- `asistente-indice-de-ayuda` «The application role cannot install the extension»: no test; it is the reason for `provision-db.sh`.
- `asistente-indice-de-ayuda` «The embedding runtime holds no GPU memory» and «Help traffic leaves the chat model loaded»: configuration test for the absence of GPU only; the measurements are operator tasks 1.5 and 12.2.
- `asistente-gate-de-regresion` «Running the axis does not rewrite its baseline»: implemented (the write happens only under `--congelar`, `EjeDeAyuda.cs:227`), no test.
- `asistente-gate-de-regresion` «Adding the help axis leaves the SQL-axis seals and baselines valid»: dataset and fixture hashes and the schema block are tested; the prefix hash is stale before this change and «every SQL-axis item that passed still passes» is operator task 1.10.
- Implemented differently: the three known divergences (W2, W3 twice: offers, truncated or empty output) plus the offers scenario of `asistente-contrato-de-respuesta`.

### Check outputs

| Check                                                                                          | Result                                                                                                                                                                |
| ---------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `dotnet test --solution backend/ArsDocendi.slnx`                                               | exit 2: total 2663, succeeded 2661, skipped 1, failed 1                                                                                                               |
| Failed test                                                                                    | `AdministracionAsistenteControllerTests.Sin_proveedor_local_la_telemetria_dice_que_no_esta_configurado` (known, the developer `.env` configures a local model server) |
| Skipped test                                                                                   | `EjeDeAyudaPurosTests.The_committed_sheet_is_complete_and_matches_the_current_inputs` (known, the scored sheet does not exist yet)                                    |
| `pnpm --filter frontend test:run`                                                              | exit 0: 178 files, 1318 tests passed                                                                                                                                  |
| `pnpm --filter frontend lint`                                                                  | exit 0                                                                                                                                                                |
| `pnpm --filter frontend build`                                                                 | exit 0 (chunk size warning only)                                                                                                                                      |
| `node --test infra/tests/*.test.mjs`                                                           | exit 0: 46 of 46                                                                                                                                                      |
| `node --test scripts/tests/migrations.test.mjs`                                                | exit 0: 39 of 39                                                                                                                                                      |
| `node scripts/migrations/validate.mjs`                                                         | exit 0 (66 migrations, 164 files)                                                                                                                                     |
| `dotnet build backend/ArsDocendi.slnx -c Release`                                              | exit 0, 0 errors                                                                                                                                                      |
| `dotnet run --project backend/src/ArsDocendi.Host --no-build -c Release -- --validar-recursos` | `{"compatible":true,"recursos":"verificados"}`                                                                                                                        |
| `node scripts/docs/check-links.mjs`                                                            | exit 0: relative links OK in 407 files                                                                                                                                |
| `pnpm exec openspec validate --all`                                                            | exit 0: 154 passed, 0 failed (two pre-existing warnings, one about the placeholder Purpose of `visibilidad-ayuda-por-permisos`)                                       |
| `prettier --check` on the 69 files this branch added or modified                               | all use Prettier code style                                                                                                                                           |
| `pnpm format:check` (whole repository)                                                         | fails only on 13 untracked files under `reports/` and `research_notes/` (pre-existing, not part of the branch)                                                        |

### Tasks

Completeness: 107 tasks, 88 checked, 19 open. The `[x]` tasks I could check against the repository (files, tests, docs, generated artefacts) are done; every path named in a checked task exists in the repository, and 11.6 reproduces (see Check outputs). No checked task is hollow.

Open tasks, all correctly open and none skipped:

- Operator: 1.1, 1.2, 1.4, 1.5, 1.8, 1.9, 1.10, 12.1, 12.2, 12.3 (image publication and swap rehearsal, embeddings runtime per host, real calibration and baseline runs, scored sheet run, post-deploy measurements).
- Owner decisions: 1.3 (production swap window), 1.6 (who scores the faithfulness sheet), 1.7 and 10.1 (numeric targets for the help baseline).
- Blocked artefacts: 10.15, 10.16, 10.17 (calibration entry, baseline, scored sheet), which are what activates the lane.
- 9.8 (partial): the browser check against the dev backend was replaced by component tests by instruction; owner decides whether to accept.
- 11.7: confirm every group 1 prerequisite and 10.15 to 10.17 before requesting merge. Merge is blocked until then, by design.

### Not verified

- The real evaluation, calibration, embeddings runtime and the pinned image build were not run (hard boundary: no containers, no model servers). The spike figures quoted in docs (hit rates, latency, 3.1 GiB resident, p50 timings) are not reproduced.
- `infra/tests/*.integration.mjs` (restore, migration candidate) were not run; they need Docker host orchestration beyond the requested commands.
- Timing side channels were reasoned about, not measured.
- Per-scenario test bodies outside the security-critical capabilities were matched by title, not all read line by line.
- The frontend was not exercised in a browser (task 9.8).
