# asistente-indice-de-ayuda Specification

## Purpose

Keep a searchable copy of the Help Center articles for the assistant that can never drift silently from the TypeScript source, rebuilds itself when the source, model or chunk rule changes, and never costs GPU memory on the shared inference service.

## ADDED Requirements

### Requirement: The TypeScript articles are the only source of the backend copy

The system SHALL generate the backend article snapshot from the Help Center TypeScript articles, and MUST NOT accept hand edits as a source of truth. The snapshot SHALL carry, per article, its title, curated keywords, body text, deep link and permission list.

#### Scenario: Editing an article changes the snapshot on regeneration

- **GIVEN** an article whose step text is edited in the TypeScript source
- **WHEN** the snapshot is regenerated
- **THEN** the snapshot contains the edited text and nothing else changed

#### Scenario: Permissions travel with the article

- **GIVEN** an article declaring a permission list
- **WHEN** the snapshot is generated
- **THEN** the snapshot carries that exact list, an empty list staying empty

### Requirement: CI fails when the snapshot is stale

The CI SHALL fail when the committed snapshot differs from what the current TypeScript articles generate.

#### Scenario: A stale snapshot fails the build

- **GIVEN** an article changed without regenerating the snapshot
- **WHEN** the drift check runs
- **THEN** it fails and names the stale article

#### Scenario: A fresh snapshot passes

- **GIVEN** a snapshot regenerated after the last article change
- **WHEN** the drift check runs
- **THEN** it passes

### Requirement: Chunks are embedded from title, keywords and body

The system SHALL store the article chunks and their embeddings in the `asistente` schema, each embedded from the article title, its curated keywords and its body, with the embedding model identifier and vector dimension stored alongside. Retrieval SHALL be an exact scan, not an approximate index.

#### Scenario: Chunk text includes the title and the keywords

- **GIVEN** an article with curated keywords
- **WHEN** its chunks are built
- **THEN** the embedded text includes the title, the keywords and the body

#### Scenario: Model and dimension are recorded

- **GIVEN** an indexed corpus
- **WHEN** the index is inspected
- **THEN** every vector is recorded with the model identifier and dimension that produced it

### Requirement: A change of model or chunk text re-embeds the whole corpus

The system SHALL re-embed the whole corpus when the embedding model or the chunk-text rule changes. A partially embedded index for the active model SHALL be reported unavailable to the help lane.

#### Scenario: A model change forces a full rebuild

- **GIVEN** an index built with model A
- **WHEN** the configured model becomes B
- **THEN** every article is re-embedded and no vector of A remains

#### Scenario: A partially embedded index is never queried

- **GIVEN** an index in which only some articles are embedded for the active model
- **WHEN** a help question arrives
- **THEN** the lane is unavailable and no similarity is computed

### Requirement: Similarity queries only see vectors of the active model

The system MUST restrict every similarity query to the vectors of the active embedding model, so that vectors of another model or dimension never take part in a comparison and never make a query fail.

#### Scenario: Leftover vectors of another model do not interfere

- **GIVEN** an index holding complete vectors of the active model and leftover vectors of another model with a different dimension
- **WHEN** a help question arrives
- **THEN** the lane answers from the active model's vectors only and raises no error

### Requirement: The index is rebuilt at application start, without a flag, when its inputs changed

At application start the system SHALL compare the committed snapshot, the configured model and the chunk-text rule against what the index was built from, and SHALL rebuild the index when any of them differs, without any configuration flag. Starting with nothing changed MUST NOT re-embed the corpus. An embedding runtime that is down at start MUST NOT prevent the application from starting.

#### Scenario: A changed snapshot is re-indexed at start

- **GIVEN** an index built from an older snapshot
- **WHEN** the application starts with a newer snapshot
- **THEN** the index reflects the newer snapshot once the rebuild completes

#### Scenario: An unchanged start does not re-embed

- **GIVEN** an index built from the current snapshot, model and chunk rule
- **WHEN** the application starts
- **THEN** no embedding call is made for the corpus

#### Scenario: A dead embedding runtime does not block startup

- **GIVEN** an embedding runtime that is down and an index needing a rebuild
- **WHEN** the application starts
- **THEN** the application starts and the help lane is unavailable until the index is complete

### Requirement: The vector extension is installed by an administrator, not by the application role

The system MUST NOT require the application database role to create the vector extension. The extension SHALL be installed by an administrator in each environment, and when it is absent the help lane SHALL be unavailable while the rest of the application works.

#### Scenario: The application role cannot install the extension

- **GIVEN** the application database role
- **WHEN** it attempts to create the vector extension
- **THEN** the engine refuses and the application neither depends on it nor fails

#### Scenario: A missing extension leaves the rest working

- **GIVEN** an environment where the administrator has not installed the extension
- **WHEN** the application starts and a data question is asked
- **THEN** the data question is answered as usual and a help question is resolved by the later lanes

### Requirement: The embedding model runs on CPU and is never loaded in the shared Ollama

The system MUST run the embedding model on CPU, and MUST NOT load it in the shared Ollama service. Embedding questions and corpus MUST NOT unload, reload or resize the chat model there.

#### Scenario: Help traffic leaves the chat model loaded

- **GIVEN** the chat model loaded in the shared Ollama
- **WHEN** many help questions are answered
- **THEN** the shared Ollama still lists only the chat model, with the same context size

#### Scenario: The embedding runtime holds no GPU memory

- **GIVEN** the embedding runtime serving requests
- **WHEN** GPU memory attributed to it is inspected
- **THEN** it is zero

### Requirement: Help data stays outside the read-only roles' reach

The help tables SHALL live in the `asistente` schema, and the read-only roles used for generated SQL MUST NOT be able to read or write them.

#### Scenario: Generated SQL cannot read the index

- **GIVEN** the read-only role used by the SQL lane
- **WHEN** it selects from the help tables
- **THEN** the engine refuses with a permission error

#### Scenario: The privilege manifest is unchanged

- **GIVEN** the migration that creates the help tables
- **WHEN** the privilege manifest tests run
- **THEN** they pass without any manifest change
