namespace OrderFlow.Contracts;

/// <summary>Nomes de todos os objetos do RabbitMQ usados pelo OrderFlow. Os serviços os declaram ao abrir um canal.</summary>
public static class Topology
{
    public const string Exchange = "orders";
    public const string DeadLetterExchange = "orders.dlx";

    public const string ProcessingQueue = "orders.processing";
    public const string RetryQueue = "orders.processing.retry";
    public const string DeadLetterQueue = "orders.processing.dlq";

    public const string OrderCreatedRoutingKey = "order.created";
    public const string DeadLetterRoutingKey = "orders.processing";

    /// <summary>Evento publicado (via outbox) quando uma ordem é executada; alimenta a projeção da carteira.</summary>
    public const string OrderExecutedRoutingKey = "order.executed";
    public const string PortfolioProjectionQueue = "portfolio.projection";
    public const string PortfolioProjectionDeadLetterQueue = "portfolio.projection.dlq";
    public const string PortfolioDeadLetterRoutingKey = "portfolio.projection";

    public const int RetryDelayMilliseconds = 10_000;
    public const ushort PrefetchCount = 10;
}

public static class MessageHeaders
{
    public const string MessageId = "message_id";
    public const string CorrelationId = "correlation_id";
    public const string Attempt = "x-attempt";

    /// <summary>Contexto W3C Trace Context, para o trace atravessar a fila.</summary>
    public const string TraceParent = "traceparent";
    public const string TraceState = "tracestate";
}

public static class MessageTypes
{
    public const string OrderCreated = "order.created";
    public const string OrderExecuted = "order.executed";
}
