using OrderFlow.Contracts;
using OrderFlow.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace OrderFlow.Worker;

/// <summary>
/// Base dos consumidores: abre o canal, declara a topologia, consome com ack manual e prefetch fixo,
/// e recria o canal quando ele cai com a conexão saudável. Cada consumidor só implementa o tratamento da entrega.
/// </summary>
public abstract class QueueConsumer(RabbitMqConnection rabbit, ILogger logger) : BackgroundService
{
    private static readonly TimeSpan SetupRetryDelay = TimeSpan.FromSeconds(5);
    protected static readonly TimeSpan RequeueDelay = TimeSpan.FromSeconds(2);

    protected abstract string QueueName { get; }

    protected abstract Task HandleDeliveryAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken stoppingToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            IChannel? channel = null;
            try
            {
                var connection = await rabbit.GetConnectionAsync(stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await RabbitMqTopology.DeclareAsync(channel, stoppingToken);
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: Topology.PrefetchCount, global: false, stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                var consumingChannel = channel;
                consumer.ReceivedAsync += (_, delivery) => HandleDeliveryAsync(consumingChannel, delivery, stoppingToken);
                await channel.BasicConsumeAsync(QueueName, autoAck: false, consumer, stoppingToken);

                logger.LogInformation("Consuming {queue} with prefetch {prefetch}", QueueName, Topology.PrefetchCount);

                // O automatic recovery restaura o consumidor depois de uma queda do broker. Um canal fechado por
                // erro de canal com a conexão saudável não se recupera, então ele é recriado.
                while (!stoppingToken.IsCancellationRequested)
                {
                    await Task.Delay(SetupRetryDelay, stoppingToken);
                    if (channel.IsClosed && connection.IsOpen)
                    {
                        logger.LogWarning("Consumer channel closed ({reason}); recreating it", channel.CloseReason?.ReplyText);
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "RabbitMQ unavailable for the {queue} consumer, retrying in {retryInSeconds}s: {error}",
                    QueueName,
                    SetupRetryDelay.TotalSeconds,
                    ex.Message);
                await DelayIgnoringCancellation(SetupRetryDelay, stoppingToken);
            }
            finally
            {
                if (channel is not null)
                {
                    await SafeDisposeAsync(channel);
                }
            }
        }
    }

    protected async Task TryAckAsync(IChannel channel, ulong deliveryTag)
    {
        try
        {
            await channel.BasicAckAsync(deliveryTag, multiple: false);
        }
        catch (Exception ex)
        {
            // O trabalho já foi confirmado; a reentrega que vier depois é absorvida pela idempotência do consumidor.
            logger.LogWarning("Could not ack delivery {deliveryTag}, it will be redelivered: {error}", deliveryTag, ex.Message);
        }
    }

    protected async Task TryNackAsync(IChannel channel, ulong deliveryTag, bool requeue)
    {
        try
        {
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue);
        }
        catch (Exception ex)
        {
            // O canal caiu; o broker reentrega a mensagem sem ack de qualquer forma.
            logger.LogWarning("Could not nack delivery {deliveryTag}: {error}", deliveryTag, ex.Message);
        }
    }

    protected static async Task DelayIgnoringCancellation(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>message_id das propriedades, depois do header, depois do envelope.</summary>
    protected static Guid? ResolveMessageId(IReadOnlyBasicProperties properties, Guid envelopeMessageId)
    {
        foreach (var candidate in new[] { properties.MessageId, MessageHeaderReader.GetString(properties.Headers, MessageHeaders.MessageId) })
        {
            if (Guid.TryParse(candidate, out var id))
            {
                return id;
            }
        }

        return envelopeMessageId != Guid.Empty ? envelopeMessageId : null;
    }

    private static async Task SafeDisposeAsync(IChannel channel)
    {
        try
        {
            await channel.DisposeAsync();
        }
        catch
        {
            // Melhor esforço no desligamento.
        }
    }
}
