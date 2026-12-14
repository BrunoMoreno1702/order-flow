using System.Text.Json;
using MongoDB.Driver;
using OrderFlow.Contracts;
using OrderFlow.Domain.Processing;
using OrderFlow.Infrastructure.Messaging;
using OrderFlow.Infrastructure.Observability;
using OrderFlow.Infrastructure.Portfolio;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Serilog.Context;

namespace OrderFlow.Worker;

/// <summary>
/// Consome order.executed e atualiza a carteira (read model) no Mongo.
/// A atualização é idempotente pelo id do evento, então reentregas e republicações não dobram a posição.
/// Mensagem inválida vai para portfolio.projection.dlq; Mongo fora devolve a mensagem para a fila.
/// </summary>
public sealed class PortfolioProjector(
    RabbitMqConnection rabbit,
    PortfolioStore portfolios,
    ILogger<PortfolioProjector> logger) : QueueConsumer(rabbit, logger)
{
    protected override string QueueName => Topology.PortfolioProjectionQueue;

    protected override async Task HandleDeliveryAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        var headers = delivery.BasicProperties.Headers;
        var correlationId = MessageHeaderReader.GetString(headers, MessageHeaders.CorrelationId)
                            ?? delivery.BasicProperties.CorrelationId
                            ?? Guid.NewGuid().ToString("N");

        using var activity = OrderFlowTelemetry.StartProcess(QueueName, headers);
        using var correlationScope = LogContext.PushProperty(SerilogSetup.CorrelationIdProperty, correlationId);

        try
        {
            var envelope = ParseEnvelope(delivery.Body.ToArray());
            var eventId = ResolveMessageId(delivery.BasicProperties, envelope.MessageId)
                          ?? throw new PoisonMessageException("Message has no usable message id.");
            var payload = envelope.Payload;

            activity?.SetTag("messaging.message.id", eventId.ToString());
            activity?.SetTag("orderflow.order_id", payload.OrderId.ToString());
            using var orderScope = LogContext.PushProperty("orderId", payload.OrderId);
            using var messageScope = LogContext.PushProperty("messageId", eventId);

            var result = await portfolios.ApplyAsync(
                new PositionDelta(eventId.ToString(), payload.ClientId, payload.Ticker, payload.Quantity, payload.TotalBrl),
                stoppingToken);
            var outcome = result == ApplyResult.Applied ? "projected" : "duplicate_event";
            activity?.SetTag("orderflow.outcome", outcome);

            logger.LogInformation(
                "Portfolio of {clientId} updated from order {orderId} with outcome {outcome}", payload.ClientId, payload.OrderId, outcome);
            await TryAckAsync(channel, delivery.DeliveryTag);
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Desligando: sem ack. O broker reentrega a mensagem quando o canal fecha.
        }
        catch (PoisonMessageException ex)
        {
            activity.RecordFailure(ex);
            logger.LogError(ex, "Invalid order.executed sent to {deadLetterQueue}", Topology.PortfolioProjectionDeadLetterQueue);
            await TryNackAsync(channel, delivery.DeliveryTag, requeue: false);
        }
        catch (Exception ex) when (ex is MongoException or TimeoutException or InvalidOperationException)
        {
            activity.RecordFailure(ex);
            logger.LogWarning(
                "Portfolio projection failed, message requeued in {requeueInSeconds}s: {error}", RequeueDelay.TotalSeconds, ex.Message);
            await DelayIgnoringCancellation(RequeueDelay, stoppingToken);
            await TryNackAsync(channel, delivery.DeliveryTag, requeue: true);
        }
        catch (Exception ex)
        {
            activity.RecordFailure(ex);
            logger.LogError(ex, "Unexpected projection error, message sent to {deadLetterQueue}", Topology.PortfolioProjectionDeadLetterQueue);
            await TryNackAsync(channel, delivery.DeliveryTag, requeue: false);
        }
    }

    private static MessageEnvelope<OrderExecutedPayload> ParseEnvelope(byte[] body)
    {
        MessageEnvelope<OrderExecutedPayload>? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<MessageEnvelope<OrderExecutedPayload>>(body, ContractJson.Options);
        }
        catch (JsonException ex)
        {
            throw new PoisonMessageException("Message body is not a valid order.executed envelope.", ex);
        }

        if (envelope?.Payload is null || string.IsNullOrEmpty(envelope.Payload.ClientId) || string.IsNullOrEmpty(envelope.Payload.Ticker))
        {
            throw new PoisonMessageException("order.executed envelope has no payload, clientId or ticker.");
        }

        return envelope;
    }
}
