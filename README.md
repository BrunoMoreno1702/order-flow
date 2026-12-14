# OrderFlow

Projeto pessoal de estudo sobre processamento de ordens de compra com mensageria. A pergunta que guiou tudo: como garantir que uma ordem aceita pela API nunca se perca nem seja executada duas vezes, mesmo quando o RabbitMQ cai, a cotação falha ou o worker morre no meio do caminho?

As ordens e a cotação são simuladas. Nada aqui fala com uma corretora de verdade.

## Como funciona

A API recebe a ordem, grava no MySQL junto com o evento (outbox) e responde `202` na hora. Um worker publica esse evento no RabbitMQ, busca a cotação, executa ou rejeita a ordem e atualiza a carteira do cliente no MongoDB.

```text
POST /orders ─► API ─► MySQL (ordem + outbox)
                             │
                 OutboxRelay ┘ publica no RabbitMQ
                             ▼
                OrderProcessor ─► cotação ─► ordem EXECUTED ou REJECTED
                             ▼
             PortfolioProjector ─► carteira no MongoDB
```

Feito com .NET 8, MySQL, RabbitMQ, MongoDB, Polly, Serilog e OpenTelemetry.

## Rodando

Só precisa de Docker:

```bash
docker compose up -d --build
```

Criando uma ordem e acompanhando:

```bash
curl -i -X POST localhost:8080/orders -H "Content-Type: application/json" \
  -H "Idempotency-Key: pedido-001" -H "X-Client-Id: cliente-1" \
  -d '{"ticker":"AAPL","quantity":2.5}'

curl localhost:8080/orders/<id>
curl localhost:8080/portfolio -H "X-Client-Id: cliente-1"
```

Os traces ficam em http://localhost:18888 e o RabbitMQ em http://localhost:15672 (usuário e senha `orderflow`).

Testes:

```bash
docker compose run --rm unit-tests
docker compose run --rm integration-tests
```

## Quando algo dá errado

Essa é a parte interessante do projeto. Cada falha abaixo pode ser reproduzida localmente:

| Situação | O que acontece |
|---|---|
| Mesmo pedido enviado duas vezes | só uma ordem é criada |
| Mesma chave com outro pedido | `409` |
| RabbitMQ fora | a API continua aceitando; o evento é publicado quando o broker volta |
| Mensagem duplicada | a ordem é executada uma vez só |
| Cotação instável (429, timeout) | tenta de novo; se não conseguir em 4 tentativas, rejeita a ordem |
| Cotação com mais de 60 s | nunca é usada |
| Mensagem inválida | vai para a DLQ e pode ser reprocessada depois da correção (`POST /ops/dlq/reprocess`) |
| Worker morre no meio | a mensagem volta e é processada uma vez |
| MySQL fora | a API responde `503` |
| Carteira atrasada | a ordem já aparece executada; a carteira se atualiza quando o worker volta |

As falhas da cotação são simuladas por variáveis de ambiente do worker, por exemplo:

```bash
QUOTE_FAILURE_MODE=429_first_3 docker compose up -d worker
```

Os testes de integração rodam contra MySQL, RabbitMQ e MongoDB reais (Testcontainers) e cobrem a maior parte desses casos.

## Observabilidade

Cada requisição ganha um `correlationId` que aparece nos logs da API e do worker. O trace também atravessa a fila, então dá para ver o caminho inteiro de uma ordem no Aspire Dashboard:

![Trace de uma ordem no Aspire Dashboard](docs/images/trace-aspire.png)

Se uma ordem ficar presa, o [runbook](docs/runbook.md) explica como investigar.

## Decisões

As principais escolhas estão explicadas em [docs/adr](docs/adr): por que usar outbox, por que nunca usar cotação velha e por que a carteira fica no MongoDB.
