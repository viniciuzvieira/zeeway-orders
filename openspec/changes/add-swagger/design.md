## Context
A API tem testes pelo Postman e precisa de uma interface interativa.

## Decisions
Usar Swashbuckle e disponibilizar a interface no Compose, inclusive no ambiente padrão Production. O segredo de assinatura é fornecido pelo operador.

## Risks / Trade-offs
O webhook exige uma assinatura previamente calculada sobre o corpo exato.
