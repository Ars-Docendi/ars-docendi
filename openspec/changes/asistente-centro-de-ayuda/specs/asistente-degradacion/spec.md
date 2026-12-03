# Delta for asistente-degradacion

## MODIFIED Requirements

### Requirement: Sin modelo, los carriles deterministas siguen resolviendo

El sistema SHALL resolver por los pasos que no necesitan proveedor aunque el modelo no esté disponible, y MUST NOT abortar el turno completo. The help candidate list is such a step and resolves without the chat model, and «Ninguno me sirve» answers with its fixed text when the chat model is unavailable (it re-asks the question as data only when the model can answer); the help lane is skipped, not failed, when the embedding runtime or the help index is unavailable.
(Previously: the help lane did not exist among the deterministic steps.)

#### Scenario: Un saludo sigue costando cero

- **GIVEN** un breaker abierto
- **WHEN** el usuario saluda
- **THEN** recibe la respuesta social sin que se emita ninguna llamada al proveedor

#### Scenario: Una pregunta ambigua sigue devolviendo su menú

- **GIVEN** un breaker abierto
- **WHEN** el usuario nombra una entidad que colisiona
- **THEN** recibe el menú de aclaración con sus opciones

#### Scenario: La respuesta a una aclaración se sigue reconociendo

- **GIVEN** un breaker abierto y un menú de aclaración pendiente
- **WHEN** el usuario elige una opción
- **THEN** el sistema la reconoce y cierra la aclaración

#### Scenario: Solo el paso que necesitaba el modelo se abstiene

- **GIVEN** un breaker abierto
- **WHEN** el usuario hace una pregunta de datos que exige generar una consulta
- **THEN** el turno resuelve como servicio degradado

#### Scenario: The candidate list resolves with the breaker open

- **GIVEN** an open breaker or an actor without quota
- **WHEN** the actor asks a help question matching a visible article
- **THEN** the deterministic candidate list is returned and the turn is not degraded

#### Scenario: Unavailable embeddings skip the lane

- **GIVEN** an embedding runtime that is down
- **WHEN** the actor asks any question
- **THEN** the help lane is skipped and the turn is resolved by the following lanes as it was before this capability

#### Scenario: An unavailable index skips the lane

- **GIVEN** a help index that is incomplete or whose vector extension is absent
- **WHEN** the actor asks any question
- **THEN** the help lane is skipped without an error and the turn is resolved by the following lanes

#### Scenario: More detail degrades while the list remains

- **GIVEN** an open breaker and a help answer already shown
- **WHEN** the actor requests more detail
- **THEN** that turn resolves as degraded service and the earlier list is unaffected
