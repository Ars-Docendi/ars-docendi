# Proposal

## Why

Asistente users ask "how do I…" questions. Today those questions reach the SQL lane, cost a full SQL-generation call and end in a rejection. The Help Center already holds the answers in 32 typed TypeScript articles, but it is frontend-only and the Asistente cannot read it. This change serves those answers in the chat without degrading SQL-lane quality and without loading anything on the shared RTX 5070.

## What Changes

- **Corpus export.** A script exports the Help Center articles (`frontend/src/features/ayuda/contenido/`) into a generated backend snapshot. CI fails when the snapshot drifts from the articles. The TypeScript articles stay the source of truth.
- **Help index.** Article chunks and their embeddings are stored in the `asistente` schema with pgvector, exact scan, no ANN index. Chunk text is the article title, its curated keywords and the body. The model id and vector dimension are stored with the vectors; queries only see vectors of the active model. The index is rebuilt at application start, with no flag, when the snapshot, the model or the chunk rule changed.
- **CPU embedding runtime.** The embedding model runs on CPU and is never loaded in the shared Ollama (`OLLAMA_MAX_LOADED_MODELS=1` would unload the chat model). The vector extension is installed by an administrator, not by the application role.
- **Help lane, part of the product once merged.** It runs in `CapaConversacional.ResolverAsync` after the social lane and before the SQL lane. There is no feature flag; when the embedding runtime or the index is unavailable the lane is skipped and the turn continues to the later lanes as today.
  - Articles the actor may not see are excluded with a SQL `WHERE` built from `IConsultasIdentity.ObtenerCodigosDePermisosAsync`, before ranking.
  - The answer lists up to three distinct visible articles, ranked: the first carries its verbatim text (step titles or the matched fragment) and a deep link, the others are article links with title and module. It makes no chat-model call and costs no quota.
  - A per-model abstention floor, stored with the index calibration, removes clearly unrelated matches. It is a low floor, not a separator: the spike showed out-of-corpus and correct scores overlap. When no visible article reaches it, the answer is exactly "No encontré un artículo de ayuda sobre eso" and the turn does not fall through to SQL.
  - «Ninguno me sirve» answers the same text plus a link to the Help Center, with no model call.
  - A question that mixes data and how-to goes to the SQL lane as today.
- **More detail, enabled.** «Más detalle» is offered per listed article and acts on the article the user chose. It makes one chat-model call grounded only on that article and consumes quota under the existing rule. The verbatim text stays visible and the prose is labelled «Redactado por el modelo». When the article does not answer, the answer is the fixed sentence «Este artículo no responde esa pregunta.». The spike measured its cost equal to the existing drafting call; faithfulness is measured by the eval axis, not assumed.
- **Help eval axis.** A new dataset with paraphrases, exact UI-label queries, FAQ problems, out-of-corpus questions, data questions the lane must not capture, permission items and a more-detail faithfulness subset, disjoint from the example catalog and from the questions used to write the more-detail prompt.

### Out of scope

- PostgreSQL full-text search with rank fusion (the spike halved paraphrase hits with a naive fusion), reranking and ANN indexes.
- Access for the `docente` role and any change to the quota rule.
- Answering the how-to half of a mixed question.
- Help Center UI or search changes, any Help Center article about the Asistente, and any change to the SQL prompt prefix or SQL-axis seals.
- Feature flags for the help lane or for more detail, and phased enablement.

### Open design questions

- Embedding runtime packaging and the exact CPU settings (the spike used TEI with a reduced batch size).
- Chunk granularity.
- Export pipeline shape and where the snapshot lives.
- Response-contract shape for the candidate list and the model-prose part.
- The signal that separates help questions from data questions.
- How the application retries a rebuild after a start with the embedding runtime down.

## Capabilities

### New Capabilities

- `asistente-ayuda-del-sistema`: routing, retrieval, permission filter, floor abstention, the candidate list, the exit and more detail.
- `asistente-indice-de-ayuda`: snapshot export, drift check, embedding store, model-scoped queries, rebuild at start, extension ownership and the CPU-only runtime constraint.
- `asistente-eje-ayuda`: the help eval axis, its dataset and the more-detail faithfulness subset.

### Modified Capabilities

- `asistente-contrato-de-respuesta`: the candidate list, the offers and the separated model prose.
- `asistente-abstencion`: help-specific abstention text.
- `asistente-capacidades`: the meta answer mentions help.
- `asistente-cuota`: embedding calls are not model calls; more detail counts as a turn.
- `asistente-degradacion`: the list works without the chat model; the lane is skipped when embeddings or the index are unavailable.
- `asistente-superficie-frontend`: the candidate list, the exit and the more-detail action.
- `asistente-gate-de-regresion`: the new axis; the SQL-axis seal stays unchanged.

## Impact

### Affected areas

- `backend/src/Modules.Asistente/` (`Application/Turno`, `Configuracion/OpcionesAsistente.cs`): new lane, index startup rebuild and more-detail turn.
- `database/asistente/`: new convergent SQL file applied by `MigradorAsistente`.
- `frontend/src/features/ayuda/contenido/`: export source; `integridad.test.ts`.
- `frontend/src/features/asistente/` (components, `types.ts`, `utils/destinos.ts`): candidate list; reuses `TextoConVinculos` and `BarraDeAcciones`, and adds an article card built with the markup and styles of `FichaDelElemento`.
- `backend/eval/`: new dataset and axis.
- `docker-compose.yml`, `infra/README.md`, `infra/scripts/_comun.sh`, `infra/compose/`, `infra/tests/`, `PostgresFixture.cs`, `MigracionesRuntimeTests.cs`: pgvector image, embedding runtime, backup and restore.
- `docs/architecture/api-contracts.md`, `docs/architecture/domains/asistente.md`, `docs/product/designs/asistente-conversacional-design-spec.md`, and the Asistente's own «?» help and capabilities copy: updated in the same diff (AGENTS rules 6 and 9).

### Prerequisites

1. The OpenSpec change `centro-de-ayuda` is archived, so its specs exist in `openspec/specs/`.
2. pgvector available wherever code runs (dev, CI and Testcontainers build `infra/postgres`; each host's stock `arsdocendi-postgres` gets it from the deploy, design D5, 2026-12-03), installed by an administrator, with backup and restore verified.
3. AGENTS rule 11 is not triggered: the help tables live in the `asistente` schema, outside the read-only roles' grants, so the privilege manifest does not change.

### Risks

- **Deploy-time pgvector install on live servers** (`ALTER SYSTEM` of two settings, no restart, files in the data volume; design D5, 2026-12-03). Low. Reversible by `ALTER SYSTEM RESET`; guarded by `infra/tests/pgvector-install.integration.mjs`.
- **The help lane captures data questions.** Medium. Data-wins routing and eval negatives.
- **Dense retrieval misses exact UI labels** (spike: bge-m3 ranks the label first in 6 of 10 and within three in 9). Medium. The three-candidate list; the eval reports rank-1 separately.
- **The floor cannot separate answerable from out-of-corpus questions.** Medium. Low floor only, «Ninguno me sirve», and the eval reports out-of-corpus abstention.
- **Permission leak.** Low. SQL `WHERE` before ranking, a permission eval subset and an integration test.
- **More-detail prose errs or invents** (spike: 1 error in 16 correct-article cases and 1 invention in 8 wrong-article cases, with the prompt tuned on those same cases). Medium. Verbatim text stays visible, the model label, the fixed refusal, and the faithfulness subset on disjoint questions.
- **More detail evicts the SQL prefix cache.** Low. Measured in the spike: the penalty equals the existing drafting call.
- **`integridad.test.ts` asserts that no Help Center content covers the Asistente, while AGENTS rule 9 requires updating the article that documents a UX change.** Open. Decided with the user at the spec phase: the «?» control carries the explanation instead.
- **Size over the review budget, delivered as one PR.** High. Explicit size exception accepted by the owner; see Size.

### Rollback

Revert the PR. The migration is additive and forward-only; the help tables and the extension stay unused. The embedding runtime can be stopped, and the lane is then skipped as unavailable.

### Success criteria

- Help eval targets, set with the user in the axis baseline: expected article listed (rank limit three) and ranked first, exact-label rate, abstention on out-of-corpus questions, capture rate on data negatives, and the more-detail faithfulness verdicts on questions disjoint from the prompt's.
- Zero permission leaks: a hidden article is never listed or hinted.
- SQL-axis baselines and seal hashes unchanged; the per-item gate passes.
- The candidate list and the exit make zero chat-model calls and cost zero quota; a more-detail turn costs one.
- The embedding model is never loaded in the shared Ollama.

### Size

One PR, with an explicit size exception accepted by the owner. About 5,500 authored lines (range 4,500–6,500, per the task forecast), plus a generated snapshot of 3,000–4,500 lines. The task breakdown still orders the work (infra and index, lane and list, eval axis, more detail) so the single review can follow it commit by commit.
