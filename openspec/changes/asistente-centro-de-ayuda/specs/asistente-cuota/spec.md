# Delta for asistente-cuota

## MODIFIED Requirements

### Requirement: La cuota se mide en llamadas al modelo

El sistema SHALL contar el consumo de un actor en llamadas al modelo, y MUST NOT contarlo en requests HTTP recibidos. Embedding calls made by the help lane are not model calls and MUST NOT be counted; a more-detail turn that calls the chat model counts as one call under this rule.
(Previously: only chat-model calls were mentioned, with no rule for embeddings or more detail.)

#### Scenario: Un turno con reescritor suma tres llamadas

- **GIVEN** un turno que usa reescritor, generación y redacción
- **WHEN** termina
- **THEN** el consumo registrado del actor aumentó en tres

#### Scenario: Un turno resuelto sin modelo no consume cupo

- **GIVEN** un actor con cupo disponible
- **WHEN** envía un saludo, que resuelve por el carril sin datos
- **THEN** su consumo registrado no cambia

#### Scenario: Los reintentos de transporte no suman al cupo

- **GIVEN** una llamada al modelo que falla dos veces en el transporte y funciona a la tercera
- **WHEN** el turno termina
- **THEN** el consumo del actor aumentó en una sola llamada

#### Scenario: A help question answered with the candidate list costs no quota

- **GIVEN** an actor with available quota
- **WHEN** a help question is answered with a candidate list, which required an embedding of the question
- **THEN** the actor's recorded consumption does not change

#### Scenario: Choosing the exit is charged like a data question

- **GIVEN** an actor with available quota and a help answer shown
- **WHEN** the actor chooses «Ninguno me sirve» and the SQL lane answers the original question
- **THEN** the actor's recorded consumption rises by one, as for any data question

#### Scenario: Choosing the exit without quota charges nothing

- **GIVEN** an actor with no quota left and a help answer shown
- **WHEN** the actor chooses «Ninguno me sirve»
- **THEN** the fixed answer is returned and the actor's recorded consumption does not change

#### Scenario: A more-detail turn consumes one call

- **GIVEN** a help answer shown
- **WHEN** the actor requests more detail and the model answers
- **THEN** the actor's recorded consumption rises by one
