using OrderFlow.Contracts;
using RabbitMQ.Client;

namespace OrderFlow.Infrastructure.Messaging;

/// <summary>
/// orders (topic) --order.created--> orders.processing --(nack, requeue=false)--> orders.dlx --> orders.processing.dlq
/// orders.processing.retry tem TTL de 10s e devolve a mensagem (dead-letter) para orders/order.created.
/// orders (topic) --order.executed--> portfolio.projection --(nack, requeue=false)--> orders.dlx --> portfolio.projection.dlq
/// As declarações são idempotentes, então todo canal que precisa da topologia a declara.
/// </summary>
public static class RabbitMqTopology
{
    public static async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(
            Topology.Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(
            Topology.DeadLetterExchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: ct);

        await channel.QueueDeclareAsync(
            Topology.ProcessingQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-dead-letter-exchange"] = Topology.DeadLetterExchange,
                ["x-dead-letter-routing-key"] = Topology.DeadLetterRoutingKey,
            },
            cancellationToken: ct);
        await channel.QueueBindAsync(
            Topology.ProcessingQueue, Topology.Exchange, Topology.OrderCreatedRoutingKey, cancellationToken: ct);

        await channel.QueueDeclareAsync(
            Topology.RetryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-message-ttl"] = Topology.RetryDelayMilliseconds,
                ["x-dead-letter-exchange"] = Topology.Exchange,
                ["x-dead-letter-routing-key"] = Topology.OrderCreatedRoutingKey,
            },
            cancellationToken: ct);

        await channel.QueueDeclareAsync(
            Topology.DeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueBindAsync(
            Topology.DeadLetterQueue, Topology.DeadLetterExchange, Topology.DeadLetterRoutingKey, cancellationToken: ct);

        await channel.QueueDeclareAsync(
            Topology.PortfolioProjectionQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-dead-letter-exchange"] = Topology.DeadLetterExchange,
                ["x-dead-letter-routing-key"] = Topology.PortfolioDeadLetterRoutingKey,
            },
            cancellationToken: ct);
        await channel.QueueBindAsync(
            Topology.PortfolioProjectionQueue, Topology.Exchange, Topology.OrderExecutedRoutingKey, cancellationToken: ct);

        await channel.QueueDeclareAsync(
            Topology.PortfolioProjectionDeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueBindAsync(
            Topology.PortfolioProjectionDeadLetterQueue,
            Topology.DeadLetterExchange,
            Topology.PortfolioDeadLetterRoutingKey,
            cancellationToken: ct);
    }
}
