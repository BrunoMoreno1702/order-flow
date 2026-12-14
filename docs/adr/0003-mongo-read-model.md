# ADR 0003: Carteira como read model no Mongo

**Status:** aceita

## Contexto

`GET /portfolio` agrega todas as ordens executadas de um cliente. Calcular isso no MySQL a cada leitura disputa recursos com o caminho de escrita, e o formato de leitura (um documento por cliente, com as posições) é diferente do formato de escrita (uma linha por ordem).

## Decisão

- CQRS: o MySQL continua sendo a fonte da verdade. O worker publica `order.executed` (via outbox) e o `PortfolioProjector` mantém a collection `portfolios` no Mongo:

  ```json
  { "_id": "<clientId>", "positions": [{ "ticker", "quantity", "totalCostBrl" }], "appliedEvents": ["<últimos 100 ids>"], "updatedAt": "..." }
  ```

- Atualização idempotente em um único `updateOne` atômico: o filtro `appliedEvents: {$ne: eventId}` só casa se o evento ainda não foi aplicado; `$inc` soma na posição e `$push` com `$slice: -100` registra o evento. Uma posição nova usa um segundo `updateOne` com upsert. Um conflito (erro 11000) é resolvido conferindo se o evento já está em `appliedEvents`.
- Valores monetários em `Decimal128`, nunca `double`.

## Consequências

- A carteira tem consistência eventual: `updatedAt` mostra até quando ela reflete as ordens. Com o projector parado, as ordens continuam sendo executadas, e a carteira alcança quando ele volta.
- A janela de 100 eventos protege contra reentregas recentes, não contra o replay de um evento muito antigo. Para isso, a carteira deve ser reconstruída.
- Reconstrução: agregar as ordens `EXECUTED` do cliente no MySQL e regravar o documento. Hoje isso é manual (ver o runbook). Um endpoint de rebuild seria o próximo passo.
