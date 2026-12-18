## Context

O pagamento cruza uma fronteira de rede. Uma transação local não cobre a chamada ao provedor.

## Goals / Non-Goals

Garantir uma identidade de cobrança por pedido e preservar o primeiro resultado terminal. Captura parcial, estorno e autenticação de clientes ficam fora do domínio deste exercício.

## Decisions

- Usar chave única e impressão digital da solicitação normalizada. Reutilizar uma chave com outro conteúdo produz conflito.
- Persistir a intenção antes da chamada HTTP. Enviar sempre o ID do pedido como chave no provedor, inclusive após reinício.
- Usar inbox com ID único, índice de versão do evento e token de concorrência no pedido. Gravar a mensagem OrderPaid junto à transição.
- Publicar no PostgreSQL via NOTIFY e manter o conteúdo durável na tabela outbox para consultas por ID.
- Testar com PostgreSQL real. Em CI, promover develop para staging e staging para main somente após validar o Compose.

- Vincular a promoção para main a um deployment obrigatório do SHA no ambiente staging. O job de homologação exercita uma reinicialização entre a gravação de uma tentativa e a recuperação do provedor.

## Risks / Trade-offs

O contrato de idempotência do provedor é indispensável. O primeiro evento terminal aceito vence em caso de contradição. Uma notificação perdida exige releitura do histórico durável.
