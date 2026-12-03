# Delta for asistente-superficie-frontend

## ADDED Requirements

### Requirement: A help answer shows its candidate articles and each one opens its article

The system SHALL render a help answer as the first article's verbatim text with its title, module and an action that opens it in the Help Center, followed by the other candidates as article links showing title and module. Following any of them SHALL behave like following any answer link: the assistant closes, the app navigates and the conversation is kept. The list MUST NOT be styled or announced as suggestion chips.

#### Scenario: Opening an article from the list

- **GIVEN** a help answer listing three articles
- **WHEN** the user activates the link of the third
- **THEN** the assistant closes and the Help Center shows that article

#### Scenario: Returning to the conversation

- **GIVEN** a user who opened an article from the list
- **WHEN** they reach the article page
- **THEN** «Volver a la conversación» is offered and reopens the same thread

#### Scenario: The list is not a suggestion

- **GIVEN** a help answer
- **WHEN** the user views the turn
- **THEN** no suggestion chip or follow-up question list is shown

### Requirement: «Ninguno me sirve» is offered with the list and re-asks it as data

The system SHALL show «Ninguno me sirve» on a help answer whose `ayuda.resultado` is `articulos`. Choosing it SHALL render the answer that comes back like any data answer; when the backend answers with the fixed text instead, the turn shows that text with a link to the Help Center and nothing else. After it, no button of the earlier list remains.

#### Scenario: Choosing the exit

- **GIVEN** a help answer with the exit offered
- **WHEN** the user chooses «Ninguno me sirve» and the backend returns a data answer
- **THEN** the turn shows the data answer and the earlier list offers no action

#### Scenario: Choosing the exit and getting the fixed text

- **GIVEN** a help answer with the exit offered
- **WHEN** the user chooses «Ninguno me sirve» and the backend returns the fixed answer
- **THEN** the turn shows «No encontré un artículo de ayuda sobre eso» and a link to the Help Center, with no article and no more-detail action

### Requirement: A help miss shows its text and a Help Center link

The system SHALL render a help miss as its fixed text plus a link to the Help Center home, without any article and without the more-detail action, and SHALL offer «Buscar en los datos» only when the assistant is not blocked and the actor has quota. The link SHALL be the same for every miss and MUST NOT point to an article, a module or a search for the question.

#### Scenario: A miss shows only its text and the Help Center link

- **GIVEN** a turn resolved with «No encontré un artículo de ayuda sobre eso» by a floor miss
- **WHEN** the user views it
- **THEN** the text, a link to the Help Center home and «Buscar en los datos» are shown, and choosing the button answers the original question as data

### Requirement: «Más detalle» is offered per article and labels the model's prose

The system SHALL show «Más detalle» beside each article of the most recent help list when `ayuda.resultado` is `articulos`, and sending it SHALL be an explicit user action on that article that is a new turn for quota. The result SHALL show the article's verbatim text and, below it, the prose labelled «Redactado por el modelo». The action MUST NOT appear on other turns, nor when the assistant is blocked or has no quota.

#### Scenario: Each article has its own action

- **GIVEN** a help answer listing three articles
- **WHEN** the user views it
- **THEN** each article shows its own «Más detalle» and activating one sends only that article

#### Scenario: The prose is labelled

- **GIVEN** a user who asked for more detail on an article
- **WHEN** the answer arrives
- **THEN** the verbatim text stays visible and the prose is shown under the label «Redactado por el modelo»

#### Scenario: An article that does not answer shows the fixed sentence

- **GIVEN** a more-detail request on an article that does not answer the question
- **WHEN** the answer arrives
- **THEN** the user sees «Este artículo no responde esa pregunta.» without the model label or prose

#### Scenario: Not offered without quota

- **GIVEN** an actor who reached their query limit
- **WHEN** they view a help answer
- **THEN** «Más detalle» is not offered

### Requirement: The assistant explains help questions in its own help control

The system SHALL describe in the assistant's «?» help control that how-to questions are answered with help articles. This explanation lives only in the chat; the Help Center MUST NOT document the assistant.

#### Scenario: The help control mentions how-to questions

- **GIVEN** the assistant open
- **WHEN** the user opens the «?» control
- **THEN** it explains that how-to questions are answered with help articles

#### Scenario: The Help Center stays silent about the assistant

- **GIVEN** the Help Center content
- **WHEN** the content integrity suite runs
- **THEN** it still passes asserting that no article covers the assistant
