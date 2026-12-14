using Microsoft.Extensions.Logging;
using OrderFlow.Contracts;
using OrderFlow.Domain.Processing;
using OrderFlow.Infrastructure.Observability;
using RabbitMQ.Client;

namespace OrderFlow.Infrastructure.Messaging;

public sealed record OutgoingMessage(Guid MessageId, string CorrelationId, string Type, int Attempt);

public sealed class MessagingUnavailableException(string message, Exception? innerException = null)
    : TransientFailureException(message, innerException);

/// <summary>
/// Publica mensagens persistentes em um canal com publisher confirms. Cada publicação espera o confirm do
/// broker, então, quando a chamada retorna, o broker já tem a mensagem (mandatory=true também faz falhar mensagens sem rota).
/// O contexto do trace atual vai no header traceparent.
/// </summary>
public sealed class RabbitMqPublisher(RabbitMqConnection connection, ILogger<RabbitMqPublisher> logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IChannel? _channel;

    public async Task PublishAsync(
        string exchange,
        string routingKey,
        ReadOnlyMemory<byte> body,
        OutgoingMessage message,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var channel = await GetChannelAsync(ct);
            var headers = new Dictionary<string, object?>
            {
                [MessageHeaders.MessageId] = message.MessageId.ToString(),
                [MessageHeaders.CorrelationId] = message.CorrelationId,
                [MessageHeaders.Attempt] = message.Attempt,
            };
            OrderFlowTelemetry.Inject(headers);

            var properties = new BasicProperties
            {
                Persistent = true,
                ContentType = "application/json",
                MessageId = message.MessageId.ToString(),
                CorrelationId = message.CorrelationId,
                Type = message.Type,
                Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                Headers = headers,
            };

            await channel.BasicPublishAsync(exchange, routingKey, mandatory: true, properties, body, ct);
        }
        catch (Exception ex) when (ex is not MessagingUnavailableException
                                   && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            throw new MessagingUnavailableException($"Could not publish to '{exchange}' with key '{routingKey}': {ex.Message}", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken ct)
    {
        if (_channel is { IsOpen: true })
        {
            return _channel;
        }

        var conn = await connection.GetConnectionAsync(ct);
        if (!conn.IsOpen)
        {
            // A conexão está se recuperando; o canal existente se recupera junto com ela.
            throw new MessagingUnavailableException("RabbitMQ connection is not open.");
        }

        if (_channel is not null)
        {
            // A conexão está ok, mas o canal foi fechado (por exemplo, por um erro de canal): substitui.
            await _channel.DisposeAsync();
            _channel = null;
        }

        var channel = await conn.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            ct);
        await RabbitMqTopology.DeclareAsync(channel, ct);
        logger.LogInformation("Publisher channel opened with publisher confirms");
        _channel = channel;
        return channel;
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null)
        {
            await _channel.DisposeAsync();
        }

        _gate.Dispose();
    }
}
