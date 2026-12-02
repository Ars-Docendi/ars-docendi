# Delta for asistente-capacidades

## MODIFIED Requirements

### Requirement: La meta-pregunta se responde con el catálogo real

El sistema SHALL responder la meta-pregunta con el catálogo derivado de los privilegios, y MUST NOT responderla con un texto fijo. The answer SHALL also say that the actor can ask how-to questions about the system and get the matching help articles.
(Previously: the answer only described data areas and examples.)

#### Scenario: «¿qué podés hacer?» devuelve capacidades reales

- **GIVEN** un actor
- **WHEN** pregunta qué puede hacer el asistente
- **THEN** la respuesta menciona áreas y ejemplos derivados de sus privilegios

#### Scenario: La meta-pregunta sigue costando cero tokens

- **WHEN** un actor hace la meta-pregunta
- **THEN** el proveedor del modelo no recibe ninguna llamada

#### Scenario: The answer mentions help questions

- **GIVEN** an actor
- **WHEN** the actor asks what the assistant can do
- **THEN** the answer says that how-to questions about the system are answered with help articles, and still costs zero model calls
