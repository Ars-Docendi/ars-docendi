# Delta for asistente-contrato-de-respuesta

## ADDED Requirements

### Requirement: A help answer carries up to three candidate articles and no retrieval internals

The system SHALL include in a help answer up to three candidate articles, each naming the article, its Help Center module and a deep link, in rank order, and SHALL include only articles the actor may see. The candidates MUST NOT be carried as options or suggestions, and the response MUST NOT expose scores, vector data, unlisted candidates, the permission list or the generated query.

#### Scenario: A help answer carries its ranked candidates

- **GIVEN** a turn answered by the help lane
- **WHEN** the client reads the response
- **THEN** it carries at most three articles in rank order and no options, no suggestions field and no query

#### Scenario: A help miss carries no article

- **GIVEN** a turn resolved with the help miss text
- **WHEN** the client reads the response
- **THEN** it carries no article, no more-detail offer, no exit offer and no hint of any article

#### Scenario: No retrieval internals leak

- **GIVEN** a turn answered by the help lane
- **WHEN** the response is inspected
- **THEN** it contains no similarity score, no unlisted candidate and no permission code

### Requirement: Offers are present only when they can be served

The system SHALL let a client derive the offers from the response itself, without dedicated boolean fields: «Ninguno me sirve» and one «Más detalle» per article are offered exactly when `ayuda.resultado` is `articulos`, and «Más detalle» is additionally withheld when `cupoRestante` is zero (it costs a model call). The response MUST NOT make either offer on any other turn, except that a help miss (`sin_articulo`) lets the client offer the same action as «Buscar en los datos» when `cupoRestante` is not zero.

#### Scenario: Each listed article carries its own more-detail offer

- **GIVEN** a help answer listing two articles
- **WHEN** the client reads the response
- **THEN** `ayuda.resultado` is `articulos`, so each article offers more detail and the answer offers the exit, and no offer field exists in the response

#### Scenario: Other turns never offer them

- **GIVEN** a turn that ended answered by the SQL lane, not answerable, clarification, degraded, a help miss or an exit
- **WHEN** the client reads the response
- **THEN** its `ayuda.resultado` is not `articulos` (or `ayuda` is absent), so neither the more-detail offer nor the exit offer is derived

### Requirement: A more-detail response separates model prose from article text

The system SHALL return a more-detail response with the article's verbatim text and the model-written prose as separately identified parts, so that a client can label the prose as written by the model. The fixed sentence for an article that does not answer MUST be returned without prose.

#### Scenario: The prose is identified as model-written

- **GIVEN** a more-detail answer
- **WHEN** the client reads the response
- **THEN** the verbatim article text and the model prose are distinguishable parts

#### Scenario: The fixed sentence carries no prose part

- **GIVEN** a more-detail request on an article that does not answer
- **WHEN** the client reads the response
- **THEN** it carries the fixed sentence and no model-prose part
