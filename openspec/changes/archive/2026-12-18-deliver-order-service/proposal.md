## Why

Uma resposta HTTP perdida pode esconder uma cobrança aceita. O serviço precisa permitir repetição segura, reconciliar confirmações e tornar seus efeitos observáveis.

## What Changes

- Criar pedidos e registrar a intenção de cobrança na mesma transação.
- Receber confirmações assinadas, publicar OrderPaid e exercitar o caminho completo com um simulador HTTP.
- Validar e promover cada entrega pelo GitHub Actions.

## Capabilities

### New Capabilities
- `order-payments`: ciclo de vida do pedido e contrato de entrega.

## Impact

Nova API .NET 10, PostgreSQL, simulador de pagamentos, Docker Compose e CI.
