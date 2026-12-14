-- Schema do OrderFlow. Roda uma vez, na primeira subida do container do MySQL.
USE orderflow;

CREATE TABLE IF NOT EXISTS orders (
    id                BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    public_id         CHAR(36)        NOT NULL,
    -- ascii_bin: chaves de idempotência são comparadas byte a byte ("abc" <> "ABC").
    client_id         VARCHAR(36)     CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    idempotency_key   VARCHAR(64)     CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    request_hash      CHAR(64)        NOT NULL,
    ticker            VARCHAR(10)     NOT NULL,
    quantity          DECIMAL(18,6)   NOT NULL,
    status            VARCHAR(12)     NOT NULL,
    rejection_reason  VARCHAR(40)     NULL,
    price_usd         DECIMAL(18,6)   NULL,
    usd_brl           DECIMAL(18,6)   NULL,
    total_brl         DECIMAL(18,2)   NULL,
    quote_at          DATETIME(6)     NULL,
    quote_source      VARCHAR(20)     NULL,
    version           INT             NOT NULL DEFAULT 0,
    created_at        DATETIME(6)     NOT NULL,
    updated_at        DATETIME(6)     NOT NULL,
    PRIMARY KEY (id),
    UNIQUE KEY ux_orders_public_id (public_id),
    UNIQUE KEY ux_orders_client_idempotency (client_id, idempotency_key),
    KEY ix_orders_client_created (client_id, created_at),
    KEY ix_orders_status_created (status, created_at),
    CONSTRAINT ck_orders_status CHECK (status IN ('PENDING', 'EXECUTED', 'REJECTED')),
    CONSTRAINT ck_orders_rejection_reason CHECK (
        rejection_reason IS NULL OR rejection_reason IN ('QUOTE_UNAVAILABLE', 'UNKNOWN_TICKER', 'LIMIT_EXCEEDED'))
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;

-- Outbox transacional: gravado na mesma transação da ordem e publicado pelo relay do worker.
CREATE TABLE IF NOT EXISTS outbox (
    id              BIGINT        NOT NULL AUTO_INCREMENT,
    message_id      CHAR(36)      NOT NULL,
    type            VARCHAR(50)   NOT NULL,
    routing_key     VARCHAR(50)   NOT NULL,
    payload         JSON          NOT NULL,
    correlation_id  VARCHAR(64)   NOT NULL,
    -- Contexto W3C (traceparent) de quem gravou a linha: o relay publica dentro do mesmo trace.
    trace_parent    VARCHAR(55)   NULL,
    created_at      DATETIME(6)   NOT NULL,
    published_at    DATETIME(6)   NULL,
    attempts        INT           NOT NULL DEFAULT 0,
    PRIMARY KEY (id),
    UNIQUE KEY ux_outbox_message_id (message_id),
    KEY ix_outbox_published (published_at, id)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;

-- Inbox: uma linha por mensagem que um consumidor processou por completo.
CREATE TABLE IF NOT EXISTS processed_messages (
    message_id    CHAR(36)     NOT NULL,
    consumer      VARCHAR(50)  NOT NULL,
    processed_at  DATETIME(6)  NOT NULL,
    PRIMARY KEY (message_id, consumer)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;
