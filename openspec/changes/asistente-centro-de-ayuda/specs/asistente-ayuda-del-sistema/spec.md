# asistente-ayuda-del-sistema Specification

## Purpose

Let assistant users ask "how do I..." questions about the system and get the answer from the Help Center articles they are allowed to read, deterministically and at zero model cost, without degrading data questions and without revealing articles the actor cannot see. A user who needs more than the article text can ask for model-written prose grounded on one chosen article.

## ADDED Requirements

### Requirement: The help lane runs after the social lane and before the SQL lane

The system SHALL offer a question to the help lane only after the social lane declined it and before the SQL lane, and only to actors holding `asistente.consultar`. A question that asks for data, or that mixes data and how-to, MUST NOT be captured by the help lane and SHALL be resolved by the SQL lane as today.

#### Scenario: A greeting stays in the social lane

- **GIVEN** an actor with `asistente.consultar`
- **WHEN** the actor says "hola"
- **THEN** the social lane answers and the help lane is not consulted

#### Scenario: A mixed question goes to the SQL lane

- **GIVEN** an actor with `asistente.consultar`
- **WHEN** the actor asks "¿cuántos pedidos hay abiertos y cómo los reviso?"
- **THEN** the SQL lane resolves the turn and the response lists no article

#### Scenario: A data question led by «cómo» or «dónde» goes to the SQL lane

- **GIVEN** an actor with `asistente.consultar`
- **WHEN** the actor asks "¿Dónde se dictan las materias de primer año?", "¿Cómo viene la ocupación de las aulas?", "como quedo la ocupacion de las aulas" or "donde tengo clases mañana"
- **THEN** the SQL lane resolves the turn and the response lists no article, because «cómo» and «dónde» count as a how-to marker only when followed by a verb of a closed set of operations on the system (matched without accents, in the first person, the infinitive or after «se»); a verb outside the set, the state of records and the user's own records («tengo», «dicto», «vengo») never count

#### Scenario: A how-to question led by «cómo» or «dónde» is captured

- **GIVEN** an actor with `asistente.consultar`
- **WHEN** the actor asks "¿Cómo se carga un CV?" or "¿Dónde se configura el período de designación?"
- **THEN** the help lane takes the turn

#### Scenario: An actor without the permission gets nothing from the lane

- **GIVEN** an actor without `asistente.consultar`
- **WHEN** the actor sends a how-to question
- **THEN** the request is refused as for any assistant turn and no article text is returned

### Requirement: A help answer lists up to three candidate articles, deterministically and at no cost

The system SHALL answer a matched help question with a ranked list of up to three distinct articles the actor may see. The first carries its own verbatim text (step titles or the matched fragment) and a deep link; the others are shown as article links with title, module and deep link. The answer MUST NOT contain model-written text, MUST make zero chat-model calls and MUST NOT consume quota.

#### Scenario: A matched question lists the first article's text and its alternatives

- **GIVEN** a question that matches several visible articles
- **WHEN** the turn ends
- **THEN** the text is taken verbatim from the top-ranked article and the other candidates appear only as links, at most three articles in total, none repeated

#### Scenario: A single visible match lists one article

- **GIVEN** a question for which only one visible article reaches the floor
- **WHEN** the turn ends
- **THEN** exactly that article is listed and no filler candidate is added

#### Scenario: Zero model calls and zero quota

- **GIVEN** an actor with a known recorded consumption
- **WHEN** a help question is answered with the candidate list
- **THEN** the chat-model provider receives no call and the recorded consumption is unchanged

#### Scenario: The answer survives an unreachable chat model

- **GIVEN** the chat-model provider unreachable and the actor's quota exhausted
- **WHEN** a help question matching a visible article is asked
- **THEN** the candidate list is still returned

### Requirement: Articles are filtered by the actor's permissions on the server

The system SHALL exclude, before ranking, every article whose own permission list, or whose module permission list, the actor's effective permissions do not satisfy, using the same any-of rule as the Help Center (an empty list means every authenticated user). The filter MUST NOT depend on anything the client sends, and a hidden article MUST NOT be listed or hinted in any position.

#### Scenario: A hidden article is never returned

- **GIVEN** an actor without `roles.ver` and an article that requires it
- **WHEN** the actor asks a question that matches only that article
- **THEN** the response contains neither its text nor its link, in any position of the list

#### Scenario: Any one permission is enough

- **GIVEN** an article requiring `designaciones.revisar` or `periodos.administrar` and an actor holding only the second
- **WHEN** the actor asks a question that matches it
- **THEN** the article is listed

#### Scenario: A hidden best match does not hide a visible answer

- **GIVEN** a hidden article that matches best and a visible article that reaches the floor
- **WHEN** the actor asks the question
- **THEN** the visible article is listed and the hidden one is not mentioned

### Requirement: Candidates below a per-model floor are never listed, and a miss answers a fixed text

The system SHALL keep, with the index calibration, one abstention floor per embedding model, and MUST list only visible articles whose score reaches it. When none does, the answer MUST be exactly «No encontré un artículo de ayuda sobre eso» and the turn MUST NOT fall through to the SQL lane. The floor is a low cut for clearly unrelated questions, not a separator between answerable and unanswerable ones.

#### Scenario: A weak match abstains

- **GIVEN** a question whose best visible match is below the floor
- **WHEN** the turn ends
- **THEN** the answer is the miss text and no article is shown

#### Scenario: A candidate below the floor is not padded into the list

- **GIVEN** a question with one visible article above the floor and others below it
- **WHEN** the turn ends
- **THEN** only the article above the floor is listed

#### Scenario: A miss does not call the SQL generator

- **GIVEN** a question the help lane captured and resolved as a miss
- **WHEN** the turn ends
- **THEN** no SQL generation call was made

#### Scenario: A model without a floor is unavailable

- **GIVEN** a deployment whose index calibration holds no floor for the configured embedding model
- **WHEN** a help question arrives
- **THEN** the lane is skipped as unavailable and the turn continues to the later lanes

### Requirement: A miss and a hidden article are indistinguishable

When no visible article reaches the floor, including when the only matches are hidden, the system SHALL answer exactly «No encontré un artículo de ayuda sobre eso». The response MUST NOT differ in any user-visible field between the two cases.

#### Scenario: Hidden and out-of-corpus questions get the same response

- **GIVEN** one question matching only a hidden article and one with no match in the corpus
- **WHEN** both are asked by the same actor
- **THEN** both answers have the same text and the same fields, and neither lists an article

### Requirement: «Ninguno me sirve» re-asks the original question as a data question

The system SHALL offer «Ninguno me sirve» on every answer that lists articles, and the same action («Buscar en los datos») on a help miss. Selecting it SHALL take the original question from the conversation thread, never from the client, and answer it through the ordinary SQL lane, bypassing the help gate for that turn, with the actor's ordinary permissions, charged and rate-limited like any data question. The dismissal SHALL still be recorded. When the actor has no quota, the chat model is unavailable, or the thread no longer holds the question, the SQL lane does not run and the system SHALL answer with the fixed text «No encontré un artículo de ayuda sobre eso» plus a link to the Help Center, charging nothing. When the SQL lane runs, its own result SHALL be returned unchanged, whether it answered, abstained or failed, and recorded as an ordinary SQL turn. The thread holds the question only until a turn that is not a help answer: any such turn, a data turn included, clears it, so a later action finds nothing held. A detail answer keeps the list, since the client still shows that list's other buttons. The request is accepted only when the most recent help answer of the thread was a list or a miss.

#### Scenario: Selecting it answers the question as data

- **GIVEN** a data question that the gate captured and answered with a list of articles
- **WHEN** the user selects «Ninguno me sirve»
- **THEN** the SQL lane answers the original question, the response carries no help part, the actor's consumption rises by the model calls the turn made, and the dismissal is recorded

#### Scenario: A miss offers the same way out

- **GIVEN** a captured question that ended in the fixed miss text
- **WHEN** the user selects «Buscar en los datos»
- **THEN** the SQL lane answers the original question, and the miss response is identical for a hidden article and for a non-existent one

#### Scenario: Without quota or model the fixed answer stands

- **GIVEN** an open breaker or an actor without quota
- **WHEN** the user selects «Ninguno me sirve»
- **THEN** the answer is the fixed miss text with a link to the Help Center, the chat-model provider receives no call and consumption is unchanged

#### Scenario: A SQL lane that does not answer returns its own result

- **GIVEN** a held question that the SQL lane abstains from or cannot answer
- **WHEN** the user selects «Ninguno me sirve»
- **THEN** the answer is the SQL lane's own result (its text, category and rejection reason), the registry files it as an ordinary SQL turn next to one dismissal row, and the quota rule of the SQL lane for the calls it made applies

#### Scenario: A data turn clears the held question

- **GIVEN** a help list, followed by an unrelated data turn in the same thread
- **WHEN** a client sends «Ninguno me sirve» or «Más detalle» for the earlier list
- **THEN** the fixed answer is returned, the chat-model provider receives no call and consumption is unchanged

### Requirement: More detail acts on the article the user chose

The system SHALL offer «Más detalle» for each listed article and apply a request to the article the user chose, never implicitly to the first. It MUST serve the request only for an article carried by the most recent list of that conversation (a later list replaces the earlier one), and MUST re-check the actor's permissions on that article.

#### Scenario: The chosen article is the one detailed

- **GIVEN** a list of three articles
- **WHEN** the user asks for more detail on the second
- **THEN** the prose is grounded on the second article and not on the first

#### Scenario: An article not served in the conversation is refused

- **GIVEN** a request for more detail on an article that is not in the most recent list of the conversation, whether it was never listed or only in an earlier list
- **WHEN** the request is processed
- **THEN** the answer is the miss text and no model call is made

#### Scenario: Lost visibility blocks the request

- **GIVEN** a listed article the actor can no longer see
- **WHEN** the actor asks for more detail on it
- **THEN** the answer is the miss text and no model call is made

### Requirement: More detail writes labelled prose from one article beside its verbatim text

The system SHALL make one chat-model call grounded only on the chosen article, and the turn SHALL consume quota under the existing rule. The article's verbatim text MUST remain visible, and the model-written prose MUST be labelled «Redactado por el modelo».

#### Scenario: One call grounded on that article

- **GIVEN** a listed article and an actor with quota
- **WHEN** the actor asks for more detail
- **THEN** exactly one chat-model call is made, its grounding contains that article and no other, and the actor's consumption rises by one

#### Scenario: Verbatim text and labelled prose are shown together

- **GIVEN** a more-detail answer
- **WHEN** the user views it
- **THEN** the article's verbatim text is still visible and the prose carries the label «Redactado por el modelo»

#### Scenario: Without quota the list stays

- **GIVEN** an actor whose quota is exhausted
- **WHEN** they ask for more detail
- **THEN** the turn resolves as degraded service and the earlier list remains

### Requirement: An article that does not answer the question yields a fixed sentence

When the chosen article does not answer the question, the system SHALL answer with the fixed sentence «Este artículo no responde esa pregunta.» and no other prose. The system MUST treat small wording variants of that refusal from the model as the same outcome, without depending on exact string matching. The same fixed sentence, with the article's verbatim text and no model prose, SHALL also answer when the model output was cut at the token ceiling or came back empty: half an explanation is never shown.

#### Scenario: The wrong article gets the fixed sentence

- **GIVEN** a question whose listed article does not contain its answer
- **WHEN** the actor asks for more detail on that article
- **THEN** the answer is «Este artículo no responde esa pregunta.» with no additional prose

#### Scenario: Truncated or empty model output shows the fixed sentence

- **GIVEN** a more-detail call whose output was cut at the token ceiling or was empty
- **WHEN** the reply is processed
- **THEN** the user sees the fixed sentence, the article's verbatim text and none of the model's partial prose, and the call is still counted against quota

#### Scenario: A reworded refusal is normalised

- **GIVEN** a model reply that refuses with different wording or adds an explanatory sentence
- **WHEN** the reply is processed
- **THEN** the user sees the fixed sentence and none of the reworded text

### Requirement: More-detail prose names only what the article names, as an eval-measured guarantee

The system SHALL instruct the model to name only controls, fields and screens that appear literally in the chosen article. Compliance is a guarantee measured by the help axis, not an absolute: the system MUST NOT claim zero invented controls and the axis SHALL report errors and inventions.

#### Scenario: An invented control counts against the axis

- **GIVEN** a faithfulness item whose prose names a control absent from the article
- **WHEN** the axis scores it
- **THEN** the item is reported as an invention and counts as incorrect

#### Scenario: The instruction restricts naming to the article

- **GIVEN** a more-detail request
- **WHEN** the model input is inspected
- **THEN** it instructs the model to use only control, field and screen names that appear literally in the article
