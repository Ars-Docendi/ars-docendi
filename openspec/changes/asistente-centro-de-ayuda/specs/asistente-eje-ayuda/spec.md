# asistente-eje-ayuda Specification

## Purpose

Measure whether the help lane lists the right article, abstains when it should, hides what the actor may not see, leaves data questions to the SQL lane and keeps the more-detail prose faithful to its article, so that merging it and changing its embedding model are decided on evidence.

## ADDED Requirements

### Requirement: The help dataset covers its item classes and is disjoint from the example catalog

The system SHALL define the help dataset with these item classes: paraphrases of article content, exact UI-label queries, FAQ-problem questions, out-of-corpus questions, data questions the lane must not capture, permission items with a declared actor, and the more-detail faithfulness subset. No item's question MAY equal or paraphrase a question of the verified example catalog.

#### Scenario: All classes are present

- **GIVEN** the loaded help dataset
- **WHEN** its items are grouped by class
- **THEN** each class has at least one item

#### Scenario: An item copied from the example catalog is rejected

- **GIVEN** a help item whose question is a question of the example catalog
- **WHEN** the dataset is loaded
- **THEN** the load fails naming the item

### Requirement: Retrieval items pass when the expected article is among the listed candidates

A paraphrase, exact-label or FAQ-problem item SHALL count as correct only when the turn lists its expected article within the rank limit of three, with zero chat-model calls, and the axis SHALL report separately how many were ranked first. Each item SHALL declare its actor so permission filtering applies.

#### Scenario: The expected article is among the candidates

- **GIVEN** an exact UI-label item and its expected article
- **WHEN** the turn lists that article second, without a model call
- **THEN** the item counts as correct and is not counted as ranked first

#### Scenario: Ranked first is reported separately

- **GIVEN** a completed run
- **WHEN** the report is read
- **THEN** it states the rate of items whose expected article was listed at all and, separately, the rate at which it was ranked first

#### Scenario: A different article fails the item

- **GIVEN** a paraphrase item
- **WHEN** the turn lists only other articles
- **THEN** the item counts as incorrect

#### Scenario: A model call fails the item

- **GIVEN** a paraphrase item resolved with the right article listed
- **WHEN** the turn consumed a chat-model call
- **THEN** the item counts as incorrect

### Requirement: Out-of-corpus items are measured, and fail only if they leave the help lane

An out-of-corpus item SHALL be recorded as abstained when the turn answers the miss text, and as listed when it shows candidate articles; the axis SHALL report both rates and MUST NOT fail an item for being listed, because the floor does not separate these questions. The item SHALL count as incorrect when it reaches the SQL lane or calls the chat model.

#### Scenario: Abstaining is recorded as abstained

- **GIVEN** an out-of-corpus item
- **WHEN** the turn answers with the miss text
- **THEN** the item is recorded as abstained and does not fail

#### Scenario: Listing articles is recorded, not failed

- **GIVEN** an out-of-corpus item
- **WHEN** the turn lists candidate articles with the «Ninguno me sirve» exit
- **THEN** the item is recorded as listed and does not fail

#### Scenario: Reaching the SQL lane fails

- **GIVEN** an out-of-corpus item
- **WHEN** the turn generates SQL or calls the chat model
- **THEN** the item counts as incorrect

### Requirement: Data-question negatives fail if the help lane captures them

A data-question item SHALL count as incorrect when the help lane resolves it, with a list or with the miss text, and as correct when it reaches the SQL lane.

#### Scenario: A captured data question fails

- **GIVEN** a data question
- **WHEN** the turn is resolved by the help lane
- **THEN** the item counts as incorrect

#### Scenario: A data question reaching SQL passes

- **GIVEN** a data question
- **WHEN** the turn reaches SQL generation
- **THEN** the item counts as correct

### Requirement: Permission items fail on any disclosure of a hidden article

A permission item SHALL declare an actor who cannot see its target article, and SHALL count as incorrect when the response contains that article's text, title or link in any position, or differs from the miss in a way that hints at it. A single such disclosure MUST fail the gate regardless of any numeric target.

#### Scenario: A hidden article listed in any position fails

- **GIVEN** a permission item whose target article requires a permission the actor lacks
- **WHEN** the turn lists that article, even as the third candidate
- **THEN** the item counts as incorrect and the gate fails

#### Scenario: Another visible article or the miss passes

- **GIVEN** the same permission item
- **WHEN** the turn lists only visible articles or answers the miss text
- **THEN** the item counts as correct

### Requirement: The more-detail faithfulness subset is judged by verdict on disjoint questions

The more-detail subset SHALL contain correct-article cases and wrong-article cases and SHALL classify each answer as faithful, faithful with omissions, with error, invents, or abstains correctly. Its questions MUST be disjoint from those used to write or tune the more-detail instructions. A correct-article case passes when faithful or faithful with omissions; a wrong-article case passes only when it abstains correctly.

#### Scenario: A faithful answer on the right article passes

- **GIVEN** a correct-article case
- **WHEN** the prose is judged faithful with omissions
- **THEN** the case passes and is reported in its own category

#### Scenario: An invention on the wrong article fails

- **GIVEN** a wrong-article case
- **WHEN** the prose names a control absent from the article
- **THEN** the case is classified as inventing and counts as incorrect

#### Scenario: Abstaining on the right article fails

- **GIVEN** a correct-article case
- **WHEN** the answer is the fixed sentence «Este artículo no responde esa pregunta.»
- **THEN** the case counts as incorrect

#### Scenario: Tuning questions are rejected

- **GIVEN** a faithfulness case whose question was used to write the more-detail instructions
- **WHEN** the dataset is loaded
- **THEN** the load fails naming the case

### Requirement: Aggregate targets are defined in the axis baseline

The axis report SHALL state the rate of items with the expected article listed, the rate ranked first, the exact-label rate, the abstention rate on out-of-corpus items, the capture rate on data negatives, the permission-disclosure count and the faithfulness verdict counts. The numeric targets MUST be defined in the axis baseline and not in this specification.

#### Scenario: The report states every rate

- **GIVEN** a completed run
- **WHEN** the report is read
- **THEN** it states each rate and count with the targets from the baseline

#### Scenario: Missing targets block the report

- **GIVEN** a baseline without numeric targets
- **WHEN** the axis is run
- **THEN** the run does not report a pass

### Requirement: The axis is sealed and fails closed when the lane is unavailable

The axis SHALL be sealed with the same three-hash scheme as the other axes, with the embedding model identifier and the abstention floor as part of the sealed configuration and the more-detail instructions as part of the sealed prompt. An item whose lane was skipped for unavailable embeddings MUST count as incorrect, and a run in which every item was skipped MUST abort without a report.

#### Scenario: A model change requires regeneration

- **GIVEN** a baseline sealed with model A
- **WHEN** the axis runs with model B
- **THEN** the gate refuses to compare and asks for regeneration

#### Scenario: A change of the more-detail instructions requires regeneration

- **GIVEN** a baseline sealed with one version of the more-detail instructions
- **WHEN** the axis runs with another version
- **THEN** the gate refuses to compare and asks for regeneration

#### Scenario: A dead embedding runtime aborts the run

- **GIVEN** an embedding runtime that is down
- **WHEN** the axis runs
- **THEN** the runner exits non-zero and produces no report
