# Delta for asistente-gate-de-regresion

## ADDED Requirements

### Requirement: The help axis has its own baseline and per-item gate

The system SHALL keep for the help axis a baseline with each item's outcome and the three seal hashes, and the gate SHALL fail when an item that passed now fails, as for the other axes.

#### Scenario: A broken help item fails the gate

- **GIVEN** a help-axis baseline and a run with a paraphrase item that passed and now fails
- **WHEN** the gate runs
- **THEN** it fails naming that item

#### Scenario: Running the axis does not rewrite its baseline

- **GIVEN** an existing help-axis baseline
- **WHEN** the axis runs without a regeneration request
- **THEN** the baseline file is unchanged

### Requirement: Adding the help axis leaves the SQL-axis seals and baselines valid

Adding the help lane and its axis MUST NOT change the prompt, dataset or configuration hashes of any existing axis, and MUST NOT require regenerating any existing baseline. With the help lane in place, every SQL-axis item that passed in its baseline SHALL still pass.

#### Scenario: Existing seals are unchanged

- **GIVEN** the committed baselines of the existing axes
- **WHEN** their seals are recomputed after this change
- **THEN** the hashes equal the committed ones

#### Scenario: The help lane breaks no SQL-axis item

- **GIVEN** the help lane in place
- **WHEN** the existing axes run against their baselines
- **THEN** the per-item gate passes
