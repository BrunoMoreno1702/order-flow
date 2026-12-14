# ADR 0001: Outbox transacional em vez de publicar direto da API

**Status:** aceita

## Contexto

Aceitar uma ordem exige duas escritas: a linha em `orders` (MySQL) e o evento `order.created` (RabbitMQ). Não existe transação que cubra os dois. Publicar depois do commit perde o evento se o processo cair entre um e outro. Publicar antes do commit cria um evento de uma ordem que pode não existir.

## Decisão

A API grava a ordem e o evento na tabela `outbox` na mesma transação. O `OutboxRelay` (no worker) lê lotes de 50 com `FOR UPDATE SKIP LOCKED`, publica com publisher confirms e só então marca `published_at`. O mesmo padrão vale para o `order.executed`, gravado junto com o resultado da ordem.

A linha do outbox também guarda o `traceparent` da requisição, para o trace continuar quando o relay publicar depois.

## Consequências

- A API responde `202` mesmo com o RabbitMQ fora. O evento espera no outbox.
- A entrega é pelo menos uma vez: se o processo cair entre o confirm e o commit, o evento é publicado de novo. Por isso todo consumidor é idempotente (inbox e versão da ordem; `appliedEvents` na carteira).
- O polling a cada 1 s adiciona latência e carga no banco. Em produção, CDC (Debezium lendo o binlog) substituiria o polling.
