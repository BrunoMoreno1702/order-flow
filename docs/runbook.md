# Runbook: ordens presas em PENDING

## Sintoma

- `GET /ops/stuck-orders` lista ordens `PENDING` há mais de 2 minutos.
- O worker registra, a cada minuto: `N orders have been PENDING for more than 2 minutes`.
- O cliente vê a ordem parada em `PENDING` em `GET /orders/{id}`.

Em operação normal uma ordem sai de `PENDING` em menos de 1 segundo. Com cotação instável, no máximo em cerca de 40 segundos (4 tentativas espaçadas por 10 segundos). Uma ordem parada por mais tempo que isso sempre tem uma causa abaixo.

## Diagnóstico

Primeiro, a saúde das dependências:

```bash
curl -s localhost:8080/health/ready
```

Depois, o histórico da ordem nos logs, pelo `orderId` ou pelo `correlationId` devolvido no `X-Correlation-Id` do POST:

```bash
docker compose logs api worker | grep '<orderId ou correlationId>'
```

| O que o log mostra | Causa provável | Ação |
|---|---|---|
| Só o `accepted` da API, nada no worker; `Outbox relay cycle failed` | RabbitMQ fora ou inacessível. O evento está seguro no outbox | Restabelecer o broker. O relay publica sozinho em até 5 s. Conferir: `SELECT COUNT(*) FROM outbox WHERE published_at IS NULL` |
| `published` no relay, nada no consumidor | Worker parado ou consumidor desconectado | `docker compose ps worker`; reiniciar o worker. A mensagem está na fila `orders.processing` e não se perde |
| `Transient failure on attempt N, retry … scheduled` | Provedor de cotação instável | Aguardar: a ordem é executada ou rejeitada com `QUOTE_UNAVAILABLE` em até 4 tentativas |
| `Infrastructure failure while processing, message requeued` | MySQL fora durante o processamento | Restabelecer o MySQL. A mensagem volta para a fila a cada 2 s até dar certo |
| `Poison message sent to orders.processing.dlq` | Mensagem inválida ou bug (exceção inesperada). Não adianta tentar de novo sem correção | Ler a exceção no log, corrigir e publicar a correção, depois `POST /ops/dlq/reprocess` |

Para ver as filas, use a UI do RabbitMQ em http://localhost:15672 (Queues: `orders.processing`, `orders.processing.retry` e `orders.processing.dlq`) ou a API de management:

```bash
curl -s -u orderflow:orderflow localhost:15672/api/queues/%2F/orders.processing.dlq | grep -o '"messages":[0-9]*'
```

O trace no Aspire Dashboard (http://localhost:18888) mostra em qual etapa a ordem parou: `POST /orders`, depois `publish orders`, depois `process orders.processing`.

## Reprocessar a DLQ

Só depois de corrigida a causa:

```bash
curl -s -X POST localhost:8080/ops/dlq/reprocess
# 202 {"moved":N}
```

- O reprocessamento é seguro: o `message_id` é preservado, e a inbox (`processed_messages`) e a versão da ordem garantem um único efeito.
- Uma mensagem que ainda é venenosa volta para a DLQ. Ela não entra em loop, porque cada chamada move só o que já estava na fila quando começou.

## Carteira desatualizada

`GET /portfolio` é um read model (Mongo) com consistência eventual. Se uma ordem `EXECUTED` não aparece na carteira:

1. Veja o `updatedAt` da carteira e a fila `portfolio.projection`: mensagens acumuladas significam que o projector está parado ou que o Mongo está fora (`/health/ready` mostra o `mongo`).
2. Mensagens em `portfolio.projection.dlq` são eventos inválidos. Investigue antes de republicá-los.
3. Reconstrução: o MySQL é a fonte da verdade (`SELECT ticker, SUM(quantity), SUM(total_brl) FROM orders WHERE client_id = ? AND status = 'EXECUTED' GROUP BY ticker`). Veja [ADR 0003](adr/0003-mongo-read-model.md).
