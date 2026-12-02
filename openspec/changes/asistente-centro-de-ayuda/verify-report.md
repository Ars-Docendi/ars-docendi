```yaml
schema: gentle-ai.verify-result/v1
evidence_revision: sha256:00341fd04033c30e79f03a58625c1f90dc249fd3db99f5d1b9523232a116379a
verdict: fail
blockers: 0
critical_findings: 0
requirements: 42/42
scenarios: 108/118
test_command: dotnet test --solution backend/ArsDocendi.slnx
test_exit_code: 2
test_output_hash: sha256:617a1a5c947c6ef75689488c7ee38ebe82c152257d9a8bbfa082f3d9ae3d6260
build_command: dotnet build backend/ArsDocendi.slnx -c Release
build_exit_code: 0
build_output_hash: sha256:108dd559b864e2345405a7f9e64dd4bb58bf893a09b67c6b536e5d62b6b09413
```

## Verification Report

**Change**: `asistente-centro-de-ayuda`
**Mode**: Standard (Strict TDD not active)
**Branch**: `feature/asistente-centro-de-ayuda` at `7459ef02` (re-verification after `025fcbdd` and `7459ef02`)

### Verdict

PASS WITH WARNINGS on the implementation; the native envelope reads `fail` because `gentle-ai sdd-verify-validate` refuses a passing verdict when the test command exits non-zero (the one accepted environment-dependent failure) or when scenarios are not all covered by a passing test (108 of 118). The counts and exit code are real and were not adjusted. 0 CRITICAL, 3 WARNING, 5 SUGGESTION. The change is not archive-ready because the owner and operator tasks stay open (19 of 117, same set as before) and because the one accepted environment-dependent test failure keeps the suite exit code at 2.

The new risk surface (the «Ninguno me sirve» / «Buscar en los datos» escape hatch) holds on every security and correctness axis I probed: the re-run question comes from server-side thread state, a hidden article and a non-existent one stay indistinguishable after pressing the action, the quota is charged exactly once, and a repeated click costs nothing. The weaknesses are test coverage (several of these properties are not pinned by any committed test), a misleading fixed text when the data lane does not answer, and a residual 7% clear misroute rate of the rewritten gate on my own questions.

### Findings

#### CRITICAL

None found.

#### WARNING

**W1. The rewritten gate still captures some plain data questions (residual, bounded by the escape hatch).**

- Where: `backend/src/Modules.Asistente/Application/Ayuda/PuertaDeAyuda.cs:161` (`UbicacionesImpersonales`: «ver», «encontrar», «ubicar», «consultar» after «dónde» + «se»), `:335-361` (`SigueUnaOperacion`: «puedo» + infinitive «encontrar», first-person «veo» accepted with no qualifier check), `:115` (`Calificador` applied only in the «se» branch).
- Evidence: a throwaway test (deleted, `git status` clean of it) ran `PuertaDeAyuda.Evaluar` on 42 NEW data questions and 20 NEW help questions I wrote (Spanish, with and without accents, casual register, led by cómo, dónde, por qué, qué pasos), none taken from any dataset. Data questions captured: 6 of 42 (14%). Of those, 3 are plainly data: «¿Dónde se encuentran los docentes con licencia?», «¿Dónde se ubican las aulas con proyector?», «¿Dónde puedo encontrar a los docentes de Sistemas?». Three are genuinely ambiguous (a how-to reading is defensible): «como veo las aulas disponibles hoy», «¿Dónde se registran las inasistencias de los docentes de planta?», «¿Por qué aparecen docentes duplicados en las designaciones?». So the clear-misroute rate is 3 of 42 (7%) and the strict-plus-ambiguous rate 6 of 42 (14%), against 9 of 12 in the previous round. Help questions captured: 19 of 20; the one missed is «no sé cómo exportar el listado de aulas» (the data word «listado» vetoes), which only costs a SQL-lane answer.
- The other 36 data questions were routed correctly, including every «cómo está/viene/quedó/se reparten», «dónde se dictan/están/tengo clase» form, comparatives and time anchors.
- Residual risk given the escape hatch: bounded and recoverable. A captured data question shows an article list with «Ninguno me sirve» (or the fixed miss with «Buscar en los datos»), and one click re-asks the original question through the SQL lane, charged like a data question. The cost is one extra click and a possibly confusing intermediate answer, never a lost answer, and only while the lane is active (it is inert until a calibration entry ships). The button label «Ninguno me sirve» does not say it will search the data (the miss variant does).
- Fix direction: add «encontrar», «ubicar» (and «ver») to the qualifier-sensitive group, or require a noun of the interface after them; apply `Calificador` in the first-person branch. Add these three questions to the held-out data items.

**W2. When the SQL lane runs after the exit and does not answer, the user gets an unrelated help-miss text and the SQL lane's own outcome is overwritten.**

- Where: `backend/src/Modules.Asistente/Application/Turno/CapaConversacional.cs:586-624` (`ResolverNingunoMeSirveAsync`, final `return AyudaDescartada(...) with { LlamadasAlModelo = contador.Llamadas }`).
- Evidence: throwaway test with a scripted provider that generates a refused statement. Result: `NoContestable`, `resultado = descartada`, text «No encontré un artículo de ayuda sobre eso», 1 model call charged (quota 5 to 4), and the registry row is `carril = Sql`, `categoria = ayuda`, `causa = ayuda_descartada`, 1 call, 100/50 tokens. The SQL lane's own refusal text, category and rejection reason are lost, and the user who pressed «Buscar en los datos» is told no help article was found. The failed SQL question was already appended to the thread segment by the nested run (`conversacion.Agregar`), while the response is the fixed text.
- This is the behaviour the delta spec describes («A SQL lane that does not answer ends in the fixed text»), so it is a design smell rather than a spec violation. It hides data-lane failures from the quality panel (they appear as help dismissals).
- Fix direction: return the SQL lane's own result when it ran and did not answer (keep the dismissal row), or at least keep its category and rejection reason on the row.

**W3. The escape hatch's security and cost properties are not pinned by committed tests (the apply agent wrote Part A before its tests, with no red run, and the gaps confirm it).**

- Where: `backend/tests/ArsDocendi.IntegrationTests/Asistente/CarrilDeAyudaTests.cs:140-225` (only four exit tests: cause + stored question, re-ask charges once, no quota, miss offers the same exit), `AyudaPermisosTests.cs:99-115` (hidden-only vs out-of-corpus, before the action only).
- Not covered by any committed test: (a) hidden-only vs out-of-corpus serialisation, registry rows, model calls and quota AFTER pressing the action; (b) a second click (double charge); (c) the exit with the model unavailable (breaker, maintenance, provider failure) — only the no-quota case is tested; (d) the SQL lane not answering (scenario «A SQL lane that does not answer ends in the fixed text»); (e) a stale list (a data turn between the list and the click); (f) another actor or thread (covered only by the existing thread ownership tests, not for this action).
- I verified (a), (b), (d), (e) with a throwaway test (deleted): (a) hidden-only and out-of-corpus give byte-identical list responses, action responses and registry rows (including `causa = ayuda_descartada` on both) and the same 2 calls and quota 5 to 4; (b) first click Respondida with 2 calls and quota 5 to 4, second click fixed `descartada`, 0 calls, quota stays 4, provider total 2; (d) see W2; (e) see S1. (c) and (f) were established by reading the code (below).
- Fix direction: commit tests for (a), (b), (c) and (d); they are cheap with the existing `PrepararAsync` helpers.

#### SUGGESTION

- **S1. A stale list can still be re-asked.** `UltimaListaDeAyuda` is replaced only by another help answer or consumed by the exit (`HiloConversacional.cs:79-89`); a data turn in between does not clear it. A raw client (the UI hides the buttons of older lists) can send `ninguno_me_sirve` after an unrelated data turn and re-ask the earlier help question: probe showed 4 provider calls, quota 9 to 7, all in the actor's own thread and quota, no cross-actor effect. The spec sentence «accepted only when the most recent help answer of the thread was a list or a miss» is satisfiable literally. Consider clearing the held list on any SQL turn. An interaction with a pending clarification menu (the re-asked text would be read as the menu answer) is untested.
- **S2. The Respondida path writes two analytic rows** (a 0-call dismissal row plus the data row, both under the same question), so the quality panel turn count rises by one per exit. Documented in the code comment; confirm the panel is meant to count the dismissal as a turn.
- **S3.** The gate's regression tests (`PuertaDeAyudaTests.cs:89-140`) pin exactly the questions of the previous round plus the apply agent's own blind set; my independent probe shows the closed-verb approach generalises well except for the «ubicar/encontrar/ver» family (W1). The held-out data items should keep growing from independent authors.
- **S4.** No test pins the single log reason of the detail lane (`CarrilDeDetalle.cs:206-213`) or the S1 behaviour «catalog not read when the lane cannot run» (`CapaConversacional.cs:686`); both verified by reading only.
- **S5.** Previous S3 (CHECK re-validation lock), S4 (empty permission list) and S5 (`--ayuda` flag meaning) are unchanged and accepted.

### Escape hatch review (the new risk surface)

| Question                                                           | Result                                                                                                                                                                                                                                                                                                                                                             |
| ------------------------------------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Where does the re-run question come from?                          | `conversacion.ConsumirListaDeAyuda()` (`CapaConversacional.cs:596`), the in-memory thread object; the request carries only the action (`AccionDeAyudaDto` allows no article for `ninguno_me_sirve`, 400 otherwise) and the button label as `mensaje`, which is never used for the SQL run. Client text cannot reach the SQL lane through this path.                |
| Replaying someone else's question or crossing conversations/actors | `hilos.Resolver(hilo, actor)` throws `HiloAjeno` (HTTP 404) for another actor's thread; the held list lives on that thread object; a null or unknown thread starts a new one with no list, so the fixed answer comes back. No path found.                                                                                                                          |
| Permissions and RLS                                                | The nested run is the ordinary `ResolverAsync` (same `disponibilidad` check, same `carril.ResponderAsync`, same read roles and RLS); no mentions or references are carried (the gate vetoes mentions, and the endpoint rejects `ayuda` combined with `reemplaza` or `referencias`). Identical to an ordinary data turn.                                            |
| Quota                                                              | `motivo != Ninguno` (quota exhausted, maintenance, breaker, provider down) returns the fixed answer before any call (tested for quota only; code shared for the rest). When the lane runs, the single `finally` charges once if `contador.Llamadas > 0` (probe: 5 to 4). The fallback returns `LlamadasAlModelo = contador.Llamadas`, so registry and quota agree. |
| Idempotency, repeated clicks, retries                              | List consumed on the first click (second click: fixed answer, 0 calls, quota unchanged: probe). Same `Idempotency-Key` replays the stored result before the turn runs (`idempotencia.Recordar`). Concurrent clicks are serialised by the per-actor turn lock.                                                                                                      |
| `sin_articulo` indistinguishable after the action                  | Yes: response, registry rows, calls and quota byte-identical for hidden-only and out-of-corpus (probe a). Both store `ListaDeAyudaServida(mensaje, [])`. Logs: the list-stage lines are identical (`sin artículo`), and the detail lane now logs one reason.                                                                                                       |
| What is stored                                                     | Registry and history store the original question (`PreguntaDelRegistro`), not the label. Storing the user's own raw question in their own in-memory thread leaks nothing; the stored text equals what they typed.                                                                                                                                                  |
| No held question or stale list                                     | No question or another reason: fixed answer, no cause, no charge (tested). Stale: see S1.                                                                                                                                                                                                                                                                          |

### Previous findings and their resolution

| Finding                                                     | Status                                                                                                              |
| ----------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------- |
| W1 gate captures data questions                             | Substantially reduced (9 of 12 to 3 clear of 42), now backed by the escape hatch; residual in new W1                |
| W2 «Más detalle» only most recent list                      | Resolved by amending the specs (`asistente-ayuda-del-sistema`); the «earlier list» half of the scenario has no test |
| W3 offers from `ayuda.resultado`, truncated or empty output | Resolved in the specs; truncated output tested, empty output not tested                                             |
| W4 distinct detail log reason                               | Resolved in code (`NoServido` logs one line); not pinned by a test                                                  |
| W5 `provision-db.sh` ordering                               | Resolved as a clearer fatal message (`bash -n` passes; not executed, no containers)                                 |
| W6 tests claim more than they assert                        | Resolved: the 400 theory asserts zero rows in four tables, the test is renamed                                      |
| S1 catalog read before availability                         | Resolved (`carrilDeAyuda.Disponible &&`)                                                                            |
| S2 `$` in the id regex                                      | Resolved (`\z`)                                                                                                     |
| S3, S4, S5                                                  | Open, accepted                                                                                                      |

### Spec alignment

Delta specs now count 42 requirements and 118 scenarios (`### Requirement:` and `#### Scenario:` headings). The amended requirements match the code: the exit re-asks through the SQL lane, the offers are derived from `ayuda.resultado` and `cupoRestante`, the detail lane follows the most-recent-list rule, the gate scenarios (SQL lane for «cómo/dónde» records, help lane for operations) match `PuertaDeAyudaTests`. Scenarios without a passing covering test (10): the seven reported before (permission-less actor on the lane, below-floor candidate mixed with an above-floor one, application role cannot install the extension, GPU memory, chat model stays loaded, baseline not rewritten, SQL-axis seals with a stale prefix hash), plus three new: «A SQL lane that does not answer ends in the fixed text» (verified only by my throwaway probe), the «earlier list» clause of «Más detalle» and the empty-output clause of the detail abstention. The scenario count is approximate to within a couple of scenarios for the non-security capabilities (matched by title).

### Regression check (non-help turns)

`omitirAyuda` defaults to false and is true only in the nested exit run; `PreguntaDelRegistro` is null on every other turn, so the registry and history fall back to `mensaje`; `carrilDeAyuda.Disponible` guards only the help-captured path; `Conversacion.tsx` only widens the list that replaces an older one. No change to the SQL lane code. Your measured live runs (SQL axes identical item by item against develop; help lane answered 0 of 176 data questions) agree with the static review.

### Check outputs

| Check                                             | Result                                                                                                                            |
| ------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------- |
| `dotnet test --solution backend/ArsDocendi.slnx`  | exit 2: total 2699, succeeded 2697, skipped 1, failed 1                                                                           |
| Failed test                                       | `AdministracionAsistenteControllerTests.Sin_proveedor_local_la_telemetria_dice_que_no_esta_configurado` (known, developer `.env`) |
| Skipped test                                      | `EjeDeAyudaPurosTests.The_committed_sheet_is_complete_and_matches_the_current_inputs` (known)                                     |
| `dotnet build backend/ArsDocendi.slnx -c Release` | exit 0, 0 errors, 250 warnings                                                                                                    |
| `pnpm --filter frontend test:run`                 | exit 0: 178 files, 1321 tests passed                                                                                              |
| `pnpm --filter frontend lint`                     | exit 0                                                                                                                            |
| `pnpm --filter frontend build`                    | exit 0 (chunk size warning only)                                                                                                  |
| `node --test infra/tests/*.test.mjs`              | exit 0: 46 of 46                                                                                                                  |
| `node --test scripts/tests/migrations.test.mjs`   | exit 0: 39 of 39                                                                                                                  |
| `node scripts/migrations/validate.mjs`            | exit 0                                                                                                                            |
| `pnpm exec openspec validate --all`               | exit 0: 154 passed, 0 failed (two pre-existing warnings)                                                                          |
| `node scripts/docs/check-links.mjs`               | exit 0: relative links OK in 408 files                                                                                            |

### Tasks

117 tasks, 98 checked, 19 open (1.1 to 1.10, 9.8, 10.1, 10.15 to 10.17, 11.7, 12.1 to 12.3): operator and owner work, correctly open. Group 13 (verify follow-ups, 13.1 to 13.9) is checked and matches the code.

### Not verified

- GPU-dependent live runs (taken as given from the caller), the embeddings runtime, the pinned image, and `infra/tests/*.integration.mjs`.
- `provision-db.sh` new check was not executed against a server without pgvector (syntax only).
- Timing side channels were reasoned about, not measured; the timing of the action path is the same code for hidden and absent.
- A breaker-open or maintenance exit and a pending-clarification interaction were established by reading only (W3 c, S1).
- The frontend was not exercised in a browser (task 9.8).
