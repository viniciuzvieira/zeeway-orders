# Zeeway Orders

[![Orders CI](https://github.com/viniciuzvieira/zeeway-orders/actions/workflows/verify.yml/badge.svg?branch=main)](https://github.com/viniciuzvieira/zeeway-orders/actions/workflows/verify.yml)

API de pedidos em ASP.NET Core 10 e PostgreSQL 16. O cliente pode repetir uma compra apÃ³s perder a conexÃ£o. O serviÃ§o devolve o mesmo pedido, retoma a cobranÃ§a e registra uma Ãºnica confirmaÃ§Ã£o de pagamento.

## Rodar em um comando

Na raiz do clone, com Docker e o plugin Compose disponÃ­veis, execute:

```sh
docker compose up -d --build
```

A API escuta em `http://localhost:8080`. O Compose gera os segredos no primeiro uso e os preserva em um volume. A API aplica as migrations na inicializaÃ§Ã£o. Consulte `GET /health/ready` para aguardar o banco. `GET /health/live` verifica o processo. Para encerrar preservando os pedidos, execute `docker compose down`.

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

Repita o POST com os mesmos cabeÃ§alhos. A primeira resposta Ã© `201 Created`, com `Location`. Uma repetiÃ§Ã£o retorna `200 OK` com o pedido atual. Alterar o conteÃºdo e manter a chave retorna `409`. Para verificar o ciclo completo automaticamente, execute `python scripts/smoke.py` com Python 3.8+ e o Compose em execuÃ§Ã£o.

## Contrato

| OperaÃ§Ã£o | Comportamento |
| --- | --- |
| `POST /orders` | Exige `Idempotency-Key` de atÃ© 128 caracteres ASCII visÃ­veis. Aceita de 1 a 100 itens com SKUs distintos. Confere e-mail, quantidades, preÃ§os positivos, precisÃ£o de centavos e soma em BRL. |
| `GET /orders/{id}` | Retorna itens, total, e-mail, horÃ¡rio UTC e estado. ID desconhecido retorna `404`. |
| `GET /orders` | Filtro opcional `status=Pending\|Paid\|Failed`. PÃ¡gina a partir de 1, com 20 registros por padrÃ£o e atÃ© 100 por pÃ¡gina. OrdenaÃ§Ã£o por criaÃ§Ã£o decrescente e ID para desempate. |
| `POST /webhooks/payments` | Recebe evento assinado e responde `204` apÃ³s confirmar a transaÃ§Ã£o. Assinatura invÃ¡lida retorna `401`. |
| `/health/live` e `/health/ready` | A primeira sonda independe de serviÃ§os externos. A segunda tenta conectar-se ao PostgreSQL. |

O webhook usa `X-Payment-Signature` com HMAC-SHA256 em hexadecimal sobre os **bytes originais do corpo**, usando `Payments:Secret` em UTF-8. O contrato contÃ©m `eventId` e `orderId` UUID, `type` (`payment.approved` ou `payment.failed`) e `sequence` positiva. O simulador gera e assina esses eventos. Os erros HTTP da API usam ProblemDetails e o identificador de correlaÃ§Ã£o acompanha a resposta.

## Quando a rede falha

1. O POST normaliza itens por SKU e representa os preÃ§os em centavos para calcular a impressÃ£o digital. Uma restriÃ§Ã£o Ãºnica no banco arbitra criaÃ§Ãµes simultÃ¢neas. O pedido `Pending` e sua intenÃ§Ã£o de cobranÃ§a sÃ£o gravados juntos.
2. Um worker reserva a intenÃ§Ã£o por 45 segundos com uma atualizaÃ§Ã£o condicional. Um processo interrompido libera a tarefa pelo vencimento dessa reserva. Cada envio HTTP leva o mesmo ID de pedido como chave no gateway. O simulador guarda essa chave e a cobranÃ§a em PostgreSQL, inclusive apÃ³s reiniciar.
3. O cliente nomeado usa `IHttpClientFactory`, timeout de 2 s por tentativa e 10 s por operaÃ§Ã£o, duas repetiÃ§Ãµes com backoff exponencial e jitter. O circuito observa 20 s, exige ao menos cinco amostras e abre por 10 s quando a taxa de falha atinge o limiar padrÃ£o. Se o envio continuar falhando, o worker agenda outra tentativa, com espera limitada a 5 min.
4. O webhook autentica o corpo, deduplica por evento e atualiza o pedido com token de concorrÃªncia otimista. A premissa Ã© que **o primeiro resultado terminal confirmado vence**. Um evento posterior, atrasado ou contraditÃ³rio fica registrado na inbox. Reutilizar o ID de um evento com outros dados retorna conflito.
5. A transiÃ§Ã£o para `Paid` grava `OrderPaid` na outbox na mesma transaÃ§Ã£o. Outro worker seleciona um lote com `FOR UPDATE SKIP LOCKED`, publica seu ID com PostgreSQL `NOTIFY order_paid` e marca a publicaÃ§Ã£o na mesma transaÃ§Ã£o. Um consumidor pode executar `LISTEN order_paid` e buscar a linha da tabela `"Outbox"` pelo ID. Consumidores desconectados precisam reconciliar as linhas durÃ¡veis e deduplicar pelo ID do evento.

### Reproduzir uma resposta perdida

```powershell
$env:GATEWAY_MODE = 'recover'
docker compose up -d gateway
python scripts/smoke.py
docker compose logs --tail 60 api gateway
```

Em `recover`, o simulador persiste a cobranÃ§a e devolve `503` na primeira tentativa de cada pedido. A repetiÃ§Ã£o encontra a mesma cobranÃ§a e envia a confirmaÃ§Ã£o. `slow` atrasa a primeira resposta por 4 s, `decline` confirma falha e `unavailable` mantÃ©m o provedor em `503`. Para observar a recuperaÃ§Ã£o de uma indisponibilidade contÃ­nua, volte a `approve` e execute `docker compose up -d gateway`. O worker retoma as intenÃ§Ãµes pendentes. O script de smoke espera aprovaÃ§Ã£o.

## Observabilidade

Os logs JSON da API incluem o `CorrelationId`. O mesmo valor acompanha a intenÃ§Ã£o de cobranÃ§a, a chamada ao simulador, o webhook e o evento publicado. A instrumentaÃ§Ã£o OpenTelemetry cobre ASP.NET Core, HttpClient, spans dos workers e os contadores `orders.created`, `charges.dispatch.attempts` e `outbox.published`.

```sh
docker compose -f compose.yaml -f compose.telemetry.yaml up -d --build
python scripts/smoke.py
docker compose -f compose.yaml -f compose.telemetry.yaml logs --tail 150 collector
```

O collector recebe OTLP por gRPC na rede interna e exibe traces e mÃ©tricas. Encerre esse perfil com os mesmos dois argumentos `-f` e `down`.

## Testes e entrega

- Com Docker, `docker compose --profile test run --build --rm tests` executa a suÃ­te completa com o PostgreSQL do Compose. Cada execuÃ§Ã£o isola seus dados em um schema temporÃ¡rio.
- `dotnet test --filter FullyQualifiedName~DomainTests` executa os testes de domÃ­nio com o SDK .NET 10.
- Para a suÃ­te completa, defina `TEST_DATABASE` com a connection string de uma base PostgreSQL de testes e execute `dotnet test`. A fixture cria um schema exclusivo, aplica a migration real e o remove ao terminar.
- O GitHub Actions valida OpenSpec, compila com avisos como erros, verifica divergÃªncia de migrations e executa os testes. Depois sobe o Compose com telemetria e o modo `recover`. O check consulta o banco para conferir uma cobranÃ§a entregue e um `OrderPaid` publicado e verifica a chegada de um trace e de uma mÃ©trica ao collector.
- O desenvolvimento ocorre em `develop`. O fluxo de promoÃ§Ã£o Ã© **develop â†’ PR â†’ staging â†’ PR â†’ main**. O check valida origem e destino da promoÃ§Ã£o. As duas branches de destino exigem PR e o check `verify`. ApÃ³s o merge em staging, um job sobe o ambiente efÃªmero, cria um pedido com o gateway indisponÃ­vel, aguarda a gravaÃ§Ã£o da tentativa, reinicia a API e verifica a recuperaÃ§Ã£o atÃ© Paid. Uma regra no GitHub exige o deployment bem-sucedido desse commit no ambiente `staging` para liberar a main. SÃ³ a branch staging pode usar esse ambiente.
- A evoluÃ§Ã£o da especificaÃ§Ã£o estÃ¡ em `openspec/` e no histÃ³rico Git, desde a proposta atÃ© a validaÃ§Ã£o. Para conferir em uma mÃ¡quina com Node 22.12+ rode `npm ci` e `npx openspec validate --all --strict`.

## DecisÃµes e limites

A resposta ao POST confirma a durabilidade do pedido. A aplicaÃ§Ã£o aceita pedidos durante uma indisponibilidade do gateway. A garantia de uma cobranÃ§a por pedido depende do contrato de idempotÃªncia tambÃ©m no provedor. A chave do cliente vale globalmente nesta API de demonstraÃ§Ã£o. Duas compras intencionais com o mesmo conteÃºdo precisam de chaves diferentes.

O simulador usa um schema prÃ³prio na mesma instÃ¢ncia de PostgreSQL para manter a demonstraÃ§Ã£o pequena. A API sÃ³ conversa com o gateway por HTTP. Uma rejeiÃ§Ã£o comercial vem pelo webhook `payment.failed`. Uma falha de transporte deixa a cobranÃ§a pendente. A polÃ­tica atual tambÃ©m repete rejeiÃ§Ãµes HTTP permanentes no ciclo do worker, com backoff limitado.

A paginaÃ§Ã£o por offset oferece navegaÃ§Ã£o por pÃ¡gina. Sob gravaÃ§Ãµes concorrentes, duas consultas podem observar totais ou limites de pÃ¡gina diferentes. A configuraÃ§Ã£o local vincula somente a porta da API ao loopback. AutenticaÃ§Ã£o de clientes, isolamento por lojista e gestÃ£o externa de segredos seriam necessÃ¡rios para exposiÃ§Ã£o pÃºblica.

Com mais tempo, priorizaria reconciliaÃ§Ã£o de cobranÃ§as pendentes com o provedor, quarentena para erros permanentes, alerta por idade da fila e polÃ­tica de retenÃ§Ã£o da inbox e da outbox. Para mÃºltiplos consumidores independentes, usaria um broker com retenÃ§Ã£o e offsets.

## Uso de IA

O Codex (OpenAI) participou da especificaÃ§Ã£o, implementaÃ§Ã£o, testes, configuraÃ§Ã£o da esteira e documentaÃ§Ã£o. Durante a verificaÃ§Ã£o foi corrigida a incompatibilidade de versÃµes entre o provider Npgsql e o EF Core. Um teste de publicaÃ§Ã£o tambÃ©m revelou que o worker real consumia a outbox antes da asserÃ§Ã£o. A fixture passou a controlar o disparo do publicador, mantendo PostgreSQL e a notificaÃ§Ã£o reais. Essas correÃ§Ãµes foram feitas durante o trabalho assistido. A revisÃ£o pessoal do candidato deve identificar as decisÃµes que ele manteria ou mudaria.
