## ADDED Requirements

### Requirement: Interactive API documentation
The API SHALL expose Swagger UI and an OpenAPI document with payment confirmation bodies and required headers.

#### Scenario: Explore the running API
- **WHEN** an operator opens /swagger
- **THEN** the interface loads the order endpoints and payment webhook with the Idempotency-Key and X-Payment-Signature headers.
