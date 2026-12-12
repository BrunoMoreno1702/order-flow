namespace OrderFlow.Contracts;

/// <summary>Nomes de todos os objetos do RabbitMQ usados pelo OrderFlow. O worker os declara ao iniciar.</summary>
public static class Topology
{
    public const string Exchange = "orders";
    public const string DeadLetterExchange = "orders.dlx";

    public const string ProcessingQueue = "orders.processing";
    public const string RetryQueue = "orders.processing.retry";
    public const string DeadLetterQueue = "orders.processing.dlq";

    public const string OrderCreatedRoutingKey = "order.created";
    public const string DeadLetterRoutingKey = "orders.processing";

    public const int RetryDelayMilliseconds = 10_000;
    public const ushort PrefetchCount = 10;
}

public static class MessageHeaders
{
    public const string MessageId = "message_id";
    public const string CorrelationId = "correlation_id";
    public const string Attempt = "x-attempt";
}

public static class MessageTypes
{
    public const string OrderCreated = "order.created";
}
