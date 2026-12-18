# Zeeway Orders

[![Orders CI](https://github.com/viniciuzvieira/zeeway-orders/actions/workflows/verify.yml/badge.svg?branch=main)](https://github.com/viniciuzvieira/zeeway-orders/actions/workflows/verify.yml)

API de pedidos em ASP.NET Core 10 e PostgreSQL 16. O cliente pode repetir uma compra após perder a conexão. O serviço devolve o mesmo pedido, retoma a cobrança e registra uma única confirmação de pagamento.

## Rodar em um comando

Na raiz do clone, com Docker e o plugin Compose disponíveis, execute:

```sh
docker compose up -d --build
```

A API escuta em `http://localhost:8080`. O Compose gera os segredos no primeiro uso e os preserva em um volume. A API aplica as migrations na inicialização. Consulte `GET /health/ready` para aguardar o banco. `GET /health/live` verifica o processo. Para encerrar preservando os pedidos, execute `docker compose down`.

Abra o Swagger em http://localhost:8080/swagger para explorar os contratos e executar requisições. O documento OpenAPI está em /swagger/v1/swagger.json e pode ser importado no Postman. Informe Idempotency-Key ao criar pedidos. Para testar webhooks, calcule a assinatura sobre o corpo exato enviado.

### Experimentar no PowerShell

```powershell
$api = 'http://localhost:8080'
$headers = @{ 'Idempotency-Key' = [guid]::NewGuid().ToString(); 'X-Correlation-ID' = 'demo-01' }
$body = @{
    customerEmail = 'demo@example.test'
    total = 39.80
    items = @(@{ sku = 'COFFEE'; quantity = 2; unitPrice = 19.90 })
} | ConvertTo-Json -Depth 4
$order = Invoke-RestMethod "$api/orders" -Method Post -ContentType application/json -Headers $headers -Body $body
Invoke-RestMethod "$api/orders/$($order.id)"
Invoke-RestMethod "$api/orders?status=Paid&page=1&pageSize=20"
```

Repita o POST com os mesmos cabeçalhos. A primeira resposta é `201 Created`, com `Location`. Uma repetição retorna `200 OK` com o pedido atual. Alterar o conteúdo e manter a chave retorna `409`. Para verificar o ciclo completo automaticamente, execute `python scripts/smoke.py` com Python 3.8+ e o Compose em execução.

## Contrato

| Operação | Comportamento |
| --- | --- |
| `POST /orders` | Exige `Idempotency-Key` de até 128 caracteres ASCII visíveis. Aceita de 1 a 100 itens com SKUs distintos. Confere e-mail, quantidades, preços positivos, precisão de centavos e soma em BRL. |
| `GET /orders/{id}` | Retorna itens, total, e-mail, horário UTC e estado. ID desconhecido retorna `404`. |
| `GET /orders` | Filtro opcional `status=Pending\|Paid\|Failed`. Página a partir de 1, com 20 registros por padrão e até 100 por página. Ordenação por criação decrescente e ID para desempate. |
| `POST /webhooks/payments` | Recebe evento assinado e responde `204` após confirmar a transação. Assinatura inválida retorna `401`. |
| `/health/live` e `/health/ready` | A primeira sonda independe de serviços externos. A segunda tenta conectar-se ao PostgreSQL. |

O webhook usa `X-Payment-Signature` com HMAC-SHA256 em hexadecimal sobre os **bytes originais do corpo**, usando `Payments:Secret` em UTF-8. O contrato contém `eventId` e `orderId` UUID, `type` (`payment.approved` ou `payment.failed`) e `sequence` positiva. O simulador gera e assina esses eventos. Os erros HTTP da API usam ProblemDetails e o identificador de correlação acompanha a resposta.

## Quando a rede falha

1. O POST normaliza itens por SKU e representa os preços em centavos para calcular a impressão digital. Uma restrição única no banco arbitra criações simultâneas. O pedido `Pending` e sua intenção de cobrança são gravados juntos.
2. Um worker reserva a intenção por 45 segundos com uma atualização condicional. Um processo interrompido libera a tarefa pelo vencimento dessa reserva. Cada envio HTTP leva o mesmo ID de pedido como chave no gateway. O simulador guarda essa chave e a cobrança em PostgreSQL, inclusive após reiniciar.
3. O cliente nomeado usa `IHttpClientFactory`, timeout de 2 s por tentativa e 10 s por operação, duas repetições com backoff exponencial e jitter. O circuito observa 20 s, exige ao menos cinco amostras e abre por 10 s quando a taxa de falha atinge o limiar padrão. Se o envio continuar falhando, o worker agenda outra tentativa, com espera limitada a 5 min.
4. O webhook autentica o corpo, deduplica por evento e atualiza o pedido com token de concorrência otimista. A premissa é que **o primeiro resultado terminal confirmado vence**. Um evento posterior, atrasado ou contraditório fica registrado na inbox. Reutilizar o ID de um evento com outros dados retorna conflito.
5. A transição para `Paid` grava `OrderPaid` na outbox na mesma transação. Outro worker seleciona um lote com `FOR UPDATE SKIP LOCKED`, publica seu ID com PostgreSQL `NOTIFY order_paid` e marca a publicação na mesma transação. Um consumidor pode executar `LISTEN order_paid` e buscar a linha da tabela `"Outbox"` pelo ID. Consumidores desconectados precisam reconciliar as linhas duráveis e deduplicar pelo ID do evento.

### Reproduzir uma resposta perdida

```powershell
$env:GATEWAY_MODE = 'recover'
docker compose up -d gateway
python scripts/smoke.py
docker compose logs --tail 60 api gateway
```

Em `recover`, o simulador persiste a cobrança e devolve `503` na primeira tentativa de cada pedido. A repetição encontra a mesma cobrança e envia a confirmação. `slow` atrasa a primeira resposta por 4 s, `decline` confirma falha e `unavailable` mantém o provedor em `503`. Para observar a recuperação de uma indisponibilidade contínua, volte a `approve` e execute `docker compose up -d gateway`. O worker retoma as intenções pendentes. O script de smoke espera aprovação.

## Observabilidade

Os logs JSON da API incluem o `CorrelationId`. O mesmo valor acompanha a intenção de cobrança, a chamada ao simulador, o webhook e o evento publicado. A instrumentação OpenTelemetry cobre ASP.NET Core, HttpClient, spans dos workers e os contadores `orders.created`, `charges.dispatch.attempts` e `outbox.published`.

```sh
docker compose -f compose.yaml -f compose.telemetry.yaml up -d --build
python scripts/smoke.py
docker compose -f compose.yaml -f compose.telemetry.yaml logs --tail 150 collector
```

O collector recebe OTLP por gRPC na rede interna e exibe traces e métricas. Encerre esse perfil com os mesmos dois argumentos `-f` e `down`.

## Testes e entrega

- Com Docker, `docker compose --profile test run --build --rm tests` executa a suíte completa com o PostgreSQL do Compose. Cada execução isola seus dados em um schema temporário.
- `dotnet test --filter FullyQualifiedName~DomainTests` executa os testes de domínio com o SDK .NET 10.
- Para a suíte completa, defina `TEST_DATABASE` com a connection string de uma base PostgreSQL de testes e execute `dotnet test`. A fixture cria um schema exclusivo, aplica a migration real e o remove ao terminar.
- O GitHub Actions valida OpenSpec, compila com avisos como erros, verifica divergência de migrations e executa os testes. Depois sobe o Compose com telemetria e o modo `recover`. O check consulta o banco para conferir uma cobrança entregue e um `OrderPaid` publicado e verifica a chegada de um trace e de uma métrica ao collector.
- O desenvolvimento ocorre em `develop`. O fluxo de promoção é **develop → PR → staging → PR → main**. O check valida origem e destino da promoção. As duas branches de destino exigem PR e o check `verify`. Após o merge em staging, um job sobe o ambiente efêmero, cria um pedido com o gateway indisponível, aguarda a gravação da tentativa, reinicia a API e verifica a recuperação até Paid. Uma regra no GitHub exige o deployment bem-sucedido desse commit no ambiente `staging` para liberar a main. Só a branch staging pode usar esse ambiente.
- A evolução da especificação está em `openspec/` e no histórico Git, desde a proposta até a validação. Para conferir em uma máquina com Node 22.12+ rode `npm ci` e `npx openspec validate --all --strict`.

## Decisões e limites

A resposta ao POST confirma a durabilidade do pedido. A aplicação aceita pedidos durante uma indisponibilidade do gateway. A garantia de uma cobrança por pedido depende do contrato de idempotência também no provedor. A chave do cliente vale globalmente nesta API de demonstração. Duas compras intencionais com o mesmo conteúdo precisam de chaves diferentes.

O simulador usa um schema próprio na mesma instância de PostgreSQL para manter a demonstração pequena. A API só conversa com o gateway por HTTP. Uma rejeição comercial vem pelo webhook `payment.failed`. Uma falha de transporte deixa a cobrança pendente. A política atual também repete rejeições HTTP permanentes no ciclo do worker, com backoff limitado.

A paginação por offset oferece navegação por página. Sob gravações concorrentes, duas consultas podem observar totais ou limites de página diferentes. A configuração local vincula somente a porta da API ao loopback. Autenticação de clientes, isolamento por lojista e gestão externa de segredos seriam necessários para exposição pública.

Com mais tempo, priorizaria reconciliação de cobranças pendentes com o provedor, quarentena para erros permanentes, alerta por idade da fila e política de retenção da inbox e da outbox. Para múltiplos consumidores independentes, usaria um broker com retenção e offsets.

## Uso de IA

O Codex (OpenAI) participou da especificação, implementação, testes, configuração da esteira e documentação. Durante a verificação foi corrigida a incompatibilidade de versões entre o provider Npgsql e o EF Core. Um teste de publicação também revelou que o worker real consumia a outbox antes da asserção. A fixture passou a controlar o disparo do publicador, mantendo PostgreSQL e a notificação reais. Essas correções foram feitas durante o trabalho assistido. A revisão pessoal do candidato deve identificar as decisões que ele manteria ou mudaria.
