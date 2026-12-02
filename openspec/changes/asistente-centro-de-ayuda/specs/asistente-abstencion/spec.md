# Delta for asistente-abstencion

## ADDED Requirements

### Requirement: The help lane has its own fixed miss text

When the help lane captures a question and finds no visible article reaching the abstention floor, the system SHALL answer with the fixed text «No encontré un artículo de ayuda sobre eso», without suggestions and without model-written text. This outcome is not a per-reason template and does not change the seven abstention cases, and it refers to help articles, never to data. The answer carries a link to the Help Center home; «Ninguno me sirve» yields the same text and link whenever it cannot re-ask the question as data.

#### Scenario: The fixed text is used for a miss

- **GIVEN** a captured help question with no visible article reaching the floor
- **WHEN** the turn ends
- **THEN** the text is exactly «No encontré un artículo de ayuda sobre eso», with a link to the Help Center home and no suggestions

#### Scenario: The exit uses the same text when it cannot answer as data

- **GIVEN** a help answer listing articles and an actor without quota
- **WHEN** the user chooses «Ninguno me sirve»
- **THEN** the text is exactly «No encontré un artículo de ayuda sobre eso» and a link to the Help Center is added

#### Scenario: The per-reason templates are unaffected

- **GIVEN** a model-declared refusal in a turn resolved by the SQL lane
- **WHEN** the refusal is rendered
- **THEN** its text is built from the per-reason templates and never uses the help miss text

### Requirement: The help miss never reveals that an article exists

The help miss text and its fields MUST be identical whether the article is absent from the corpus or hidden from the actor, and the system MUST NOT vary the wording across a conversation or mention what the actor lacks permission for.

#### Scenario: Repeated misses keep one text

- **GIVEN** three consecutive help misses in one conversation, one of them on a hidden article
- **WHEN** their texts are compared
- **THEN** all three are identical

#### Scenario: The miss does not escalate to areas or pointers

- **GIVEN** a conversation with an earlier refusal
- **WHEN** a help question misses
- **THEN** the text is the fixed miss text and names no area, term or permission
