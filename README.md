# OrderFlow

Uma ordem de compra aceita pela API não pode se perder nem ser executada duas vezes, mesmo com a mensageria fora do ar, a cotação indisponível, mensagens duplicadas ou o worker caindo no meio do processamento. O OrderFlow mostra como garantir isso.

> **Projeto pessoal de estudo.** As ordens são simuladas e a cotação vem de um provedor falso (`FakeQuoteProvider`). Nada aqui envia ordens reais nem consulta preços reais.

O OrderFlow simula ordens de compra de ações americanas pagas em reais. A API aceita a ordem na hora (`202 Accepted`) e um worker a executa de forma assíncrona via RabbitMQ. O foco não é a funcionalidade, e sim o tratamento de falhas.

## Stack

| Tecnologia | Por quê |
|---|---|
| .NET 8 (Minimal API e Worker Service) | API e serviço de background no mesmo repositório |
| MySQL 8, Dapper e MySqlConnector | SQL explícito: erro 1062, `FOR UPDATE SKIP LOCKED` e concorrência otimista ficam visíveis |
| RabbitMQ 3 com RabbitMQ.Client 7 (sem MassTransit) | Topologia, ack manual e publisher confirms escritos à mão |
| Outbox e Inbox em tabelas MySQL | Resolvem a escrita dupla e a entrega pelo menos uma vez |
| Microsoft.Extensions.Http.Resilience (Polly v8) | Timeout e retry na chamada ao provedor de cotação |
| Serilog (JSON), correlation id e HealthChecks | Observabilidade e troubleshooting |
| xUnit | Testes das regras de domínio |
| Docker Compose | Sobe tudo sem configuração nem chave de API |

## Arquitetura

API e Worker são dois processos do mesmo serviço e compartilham o MySQL.

```text
Cliente
  │ POST /orders (Idempotency-Key, X-Client-Id)
  ▼
[API] ──1 transação──► MySQL: orders(PENDING) + outbox(order.created)
  │ 202 Accepted + Location
[Worker: OutboxRelay] ── SELECT … FOR UPDATE SKIP LOCKED ── publish (confirms)
  ▼ exchange "orders" (topic)
  └─ order.created ─► q orders.processing ─► [Worker: OrderProcessor]
                                              ├─ HTTP + resiliência ─► IQuoteProvider (Fake)
                                              ├─ 1 transação ─► orders(EXECUTED|REJECTED, version+1) + processed_messages
                                              ├─ transitória ─► q orders.processing.retry (TTL 10s) ─► volta
                                              └─ venenosa ─► orders.dlx ─► q orders.processing.dlq
GET /orders/{id} ◄── MySQL
```

- **Outbox:** a ordem e o evento `order.created` são gravados na mesma transação. O `OutboxRelay` publica em lotes de 50, espera o confirm do broker e só então marca `published_at`. Se o processo cair entre o confirm e o commit, o evento é publicado de novo, e o consumidor idempotente absorve a duplicata.
- **Idempotência na API:** `UNIQUE(client_id, idempotency_key)`. O insert falha com o erro 1062 e a API compara o `request_hash` gravado: se for igual, é replay; se for diferente, responde 409.
- **Consumidor idempotente:** a tabela `processed_messages` (inbox) e o `UPDATE … WHERE version = @v` garantem um único efeito por ordem.
- **Dinheiro:** só `decimal`. `total_brl = round(quantity × price_usd × usd_brl, 2, ToEven)`.
- **Cotação:** vale por 60 s. Nunca há fallback para uma cotação velha.

## Como rodar

Pré-requisito: Docker. Não é preciso instalar o .NET SDK.

```bash
docker compose up -d --build
```

| Serviço | Endereço |
|---|---|
| API | http://localhost:8080 |
| RabbitMQ Management | http://localhost:15672 (usuário `orderflow`, senha `orderflow`) |

Criar uma ordem:

```bash
curl -i -X POST http://localhost:8080/orders \
  -H "Content-Type: application/json" \
  -H "Idempotency-Key: pedido-001" \
  -H "X-Client-Id: cliente-1" \
  -d '{"ticker":"AAPL","quantity":2.5}'
```

```http
HTTP/1.1 202 Accepted
Location: /orders/9b0c6f0e-6a55-4c1e-9d55-0f6b8a9a1c3e
X-Correlation-Id: 5f1d0c2a8e7b4d3f9a6c1b2e3d4f5a6b

{"id":"9b0c6f0e-6a55-4c1e-9d55-0f6b8a9a1c3e","status":"PENDING"}
```

Consultar a ordem, um ou dois segundos depois:

```bash
curl -s http://localhost:8080/orders/<id>
```

```json
{
  "id": "9b0c6f0e-6a55-4c1e-9d55-0f6b8a9a1c3e",
  "ticker": "AAPL",
  "quantity": 2.5,
  "status": "EXECUTED",
  "priceUsd": 189.25,
  "usdBrl": 5.45,
  "totalBrl": 2578.53,
  "quoteAt": "2026-12-11T15:00:01.123456Z",
  "quoteSource": "fake",
  "rejectionReason": null,
  "createdAt": "2026-12-11T15:00:00.987654Z",
  "updatedAt": "2026-12-11T15:00:01.234567Z"
}
```

Tickers conhecidos pelo Fake: `AAPL`, `MSFT`, `NVDA`, `GOOGL`, `AMZN`, `META`, `TSLA`, `BRK.B`. Qualquer outro gera `REJECTED` com `UNKNOWN_TICKER`.

Logs dos dois processos (JSON, com o mesmo `correlationId`):

```bash
docker compose logs -f api worker
```

Testes unitários:

```bash
docker compose run --rm unit-tests
```

## Endpoints

| Rota | Resposta |
|---|---|
| `POST /orders` | `202` com `Location` e `{"id","status":"PENDING"}` · mesma key e mesmo payload: `202` com a mesma resposta e `Idempotent-Replayed: true` · mesma key e payload diferente: `409` · inválido: `400` (ProblemDetails) · MySQL fora: `503` |
| `GET /orders/{id}` | `200` com a ordem completa · `404` |
| `GET /health/live` | `200` se o processo responde |
| `GET /health/ready` | `200` ou `503`, conforme MySQL e RabbitMQ |
| `GET /ops/stuck-orders` | `200` com as ordens `PENDING` há mais de 2 minutos |

## Política de falha no worker

| Tipo | Exemplos | O que acontece |
|---|---|---|
| Negócio | ticker desconhecido, total acima de R$ 50 mil | `REJECTED` (`UNKNOWN_TICKER` ou `LIMIT_EXCEEDED`) e ack |
| Transitória | timeout, 429, 5xx, cotação velha | o Polly tenta mais 2 vezes no processo; depois a mensagem vai para a fila de retry (TTL 10 s) com `x-attempt + 1`; se a 4ª tentativa falhar, `REJECTED` com `QUOTE_UNAVAILABLE` |
| Venenosa | JSON inválido, exceção inesperada | `nack requeue=false`, a mensagem vai para a DLQ e a ordem continua `PENDING` |
| Infraestrutura | MySQL ou broker caem durante o processamento | `nack requeue=true`; nada é confirmado pela metade |

O Fake simula falhas pelas variáveis de ambiente do worker:

| Variável | Valores |
|---|---|
| `QUOTE_FAILURE_MODE` | `none` (padrão), `429_first_3`, `timeout`, `always_fail` (falha de conexão), `500` |
| `FAKE_LATENCY_MS` | latência de cada chamada, em ms (padrão `0`) |

Para trocar o modo, recrie só o worker:

```bash
QUOTE_FAILURE_MODE=429_first_3 docker compose up -d worker
```

No PowerShell: `$env:QUOTE_FAILURE_MODE="429_first_3"; docker compose up -d worker` (depois, `Remove-Item Env:QUOTE_FAILURE_MODE`).

## Cenários de falha

Os comandos abaixo usam bash (no Windows, Git Bash ou WSL) e `curl`. As funções evitam repetir comandos longos:

```bash
order() { # uso: order <idempotency-key> <ticker> <quantity>
  curl -s -i -X POST http://localhost:8080/orders -H "Content-Type: application/json" \
    -H "Idempotency-Key: $1" -H "X-Client-Id: cliente-1" \
    -d "{\"ticker\":\"$2\",\"quantity\":$3}"
}
mq_publish() { # uso: mq_publish <routing-key> <payload> [message-id]
  local body
  body=$(printf '%s' "$2" | sed 's/\\/\\\\/g; s/"/\\"/g')
  curl -s -u orderflow:orderflow -H "Content-Type: application/json" \
    -X POST http://localhost:15672/api/exchanges/%2F/orders/publish \
    -d "{\"routing_key\":\"$1\",\"payload\":\"$body\",\"payload_encoding\":\"string\",\"properties\":{\"delivery_mode\":2,\"message_id\":\"${3:-}\"}}"
}
sql() { docker compose exec -T mysql mysql -uorderflow -porderflow orderflow -N -e "$1" 2>/dev/null; }
```

| # | Cenário | Comportamento esperado | Como reproduzir |
|---|---|---|---|
| 1 | POST duplicado | uma ordem só; o segundo POST devolve o mesmo `id` com `Idempotent-Replayed: true` | `order k1 AAPL 2.5` duas vezes |
| 2 | Mesma key, payload diferente | `409` | `order k1 MSFT 2.5` |
| 3 | RabbitMQ fora | o POST responde `202` e `/health/ready` responde `503`; o relay tenta a cada 5 s e publica quando o broker volta | `docker compose stop rabbitmq`, `order k3 AAPL 1`, `docker compose start rabbitmq` |
| 4 | Mensagem duplicada | um único efeito; as entregas repetidas registram `outcome=duplicate_message` | republicar o evento original de uma ordem duas vezes (ver abaixo) |
| 5 | 429 transitório | o Polly falha 3 vezes, a mensagem passa pela fila de retry e a 2ª tentativa resulta em `EXECUTED` | `QUOTE_FAILURE_MODE=429_first_3 docker compose up -d worker`, `order k5 AAPL 1` |
| 6 | Cotação fora do ar o tempo todo | 4 tentativas (cerca de 30 s) e `REJECTED` com `QUOTE_UNAVAILABLE` | `QUOTE_FAILURE_MODE=always_fail docker compose up -d worker`, `order k6 AAPL 1` |
| 7 | Cotação velha | rejeitada pela regra de 60 s, nunca usada | teste unitário [`QuoteFreshnessPolicyTests`](tests/OrderFlow.UnitTests/QuoteFreshnessPolicyTests.cs) |
| 8 | Mensagem venenosa | vai para `orders.processing.dlq`; a ordem fica `PENDING` e aparece em `/ops/stuck-orders` após 2 min | `order k8 BROKEN 1` (o Fake devolve um corpo inválido) ou `mq_publish order.created 'lixo'` |
| 9 | Worker morre no meio | a mensagem sem ack é reentregue e processada uma vez só | `FAKE_LATENCY_MS=5000 docker compose up -d worker`, `order k9 AAPL 1`, `docker compose kill worker` em menos de 5 s, `docker compose start worker` |
| 10 | MySQL fora | `/health/ready` e `POST /orders` respondem `503` | `docker compose stop mysql`, `curl -i localhost:8080/health/ready`, `order k10 AAPL 1`, `docker compose start mysql` |

Volte ao normal com `docker compose up -d worker` (sem variáveis) depois dos cenários 5, 6 e 9.

**Cenário 4 em detalhe:** depois que uma ordem for executada, publique o mesmo evento duas vezes com o mesmo `message_id`:

```bash
order k4 AAPL 1
sleep 2
row=$(sql "SELECT message_id, payload FROM outbox ORDER BY id DESC LIMIT 1")
mid=$(echo "$row" | cut -f1); payload=$(echo "$row" | cut -f2)
mq_publish order.created "$payload" "$mid"
mq_publish order.created "$payload" "$mid"
docker compose logs worker | grep "$mid"
```

**Cenário 9 em detalhe:** o log do worker reiniciado mostra a mesma ordem com `"redelivered":true` e `outcome=executed`, e a tabela `processed_messages` tem uma linha só para o `message_id`.

## Observabilidade

- **Logs:** Serilog em JSON no stdout. O middleware lê `X-Correlation-Id` (ou gera um) e o devolve na resposta. O id vai para o `LogContext`, é gravado no outbox, segue no header `correlation_id` da mensagem e é reaplicado no worker.
- **Campos estruturados:** `correlationId`, `orderId`, `messageId`, `attempt`, `quoteSource`, `quoteAgeMs`, `outcome`.
- **Health checks:** `/health/live` (processo) e `/health/ready` (MySQL e RabbitMQ).
- **StuckOrderMonitor:** a cada minuto, registra um warning com a contagem de ordens `PENDING` há mais de 2 minutos.

## Estrutura

```text
src/
  OrderFlow.Api/             Minimal API, idempotência, correlation id, health checks
  OrderFlow.Worker/          OutboxRelay, OrderProcessor, StuckOrderMonitor
  OrderFlow.Domain/          Order, transições, Pricing, QuoteFreshnessPolicy, classificação de falhas, retry
  OrderFlow.Infrastructure/  MySQL (Dapper), Outbox/Inbox, RabbitMQ, FakeQuoteProvider, Serilog
  OrderFlow.Contracts/       envelope da mensagem e nomes da topologia
tests/OrderFlow.UnitTests/   xUnit
db/init/                     schema MySQL
docker-compose.yml
```

## Testes

Os testes unitários cobrem as regras de domínio:

- cálculo e arredondamento;
- transições de status, válidas e inválidas;
- regra de idade máxima da cotação;
- classificação de erro (negócio, transitório, venenoso);
- decisão de retry por tentativa;
- hash de idempotência.

Não há testes contra API externa real, Polly ou framework, nem meta de cobertura. Os testes de integração com Testcontainers estão planejados para a próxima etapa.
