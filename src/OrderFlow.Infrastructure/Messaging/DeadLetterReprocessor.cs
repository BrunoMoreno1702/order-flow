using Microsoft.Extensions.Logging;
using OrderFlow.Contracts;
using RabbitMQ.Client;

namespace OrderFlow.Infrastructure.Messaging;

/// <summary>
/// Devolve as mensagens da orders.processing.dlq para a orders.processing (depois de corrigida a causa).
///
/// Cada mensagem é republicada com confirm do broker e só então recebe ack na DLQ. Se o processo cair entre
/// os dois passos, a mensagem fica nas duas filas, e o consumidor idempotente absorve a duplicata.
/// O message_id e o traceparent são preservados; x-attempt volta a 1 e os headers x-death são descartados.
/// </summary>
public sealed class DeadLetterReprocessor(RabbitMqConnection connection, ILogger<DeadLetterReprocessor> logger)
{
    public const int MaxMessagesPerCall = 1000;

    public async Task<int> ReprocessAsync(CancellationToken ct)
    {
        var conn = await connection.GetConnectionAsync(ct);
        await using var channel = await conn.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            ct);
        await RabbitMqTopology.DeclareAsync(channel, ct);

        // Só move o que já estava na DLQ quando a chamada começou: uma mensagem que voltar a falhar
        // (ainda venenosa) não entra em loop dentro da mesma chamada.
        var waiting = (int)Math.Min(await channel.MessageCountAsync(Topology.DeadLetterQueue, ct), MaxMessagesPerCall);
        var moved = 0;

        for (var i = 0; i < waiting; i++)
        {
            var result = await channel.BasicGetAsync(Topology.DeadLetterQueue, autoAck: false, ct);
            if (result is null)
            {
                break;
            }

            var properties = new BasicProperties(result.BasicProperties)
            {
                Headers = CleanHeaders(result.BasicProperties.Headers),
            };

            await channel.BasicPublishAsync(
                exchange: string.Empty,
                routingKey: Topology.ProcessingQueue,
                mandatory: true,
                properties,
                result.Body,
                ct);
            await channel.BasicAckAsync(result.DeliveryTag, multiple: false, ct);
            moved++;
        }

        logger.LogInformation(
            "Moved {moved} messages from {deadLetterQueue} back to {queue}", moved, Topology.DeadLetterQueue, Topology.ProcessingQueue);
        return moved;
    }

    private static Dictionary<string, object?> CleanHeaders(IDictionary<string, object?>? original)
    {
        var headers = new Dictionary<string, object?>();
        if (original is not null)
        {
            foreach (var (key, value) in original)
            {
                if (!key.StartsWith("x-death", StringComparison.Ordinal)
                    && !key.StartsWith("x-first-death", StringComparison.Ordinal)
                    && !key.StartsWith("x-last-death", StringComparison.Ordinal))
                {
                    headers[key] = value;
                }
            }
        }

        headers[MessageHeaders.Attempt] = 1;
        return headers;
    }
}
