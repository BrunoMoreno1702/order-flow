using System.Diagnostics;
using System.Text.Json;
using OrderFlow.Contracts;
using OrderFlow.Domain.Orders;
using OrderFlow.Domain.Processing;
using OrderFlow.Domain.Quotes;
using OrderFlow.Infrastructure.Messaging;
using OrderFlow.Infrastructure.Observability;
using OrderFlow.Infrastructure.Persistence;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Serilog.Context;

namespace OrderFlow.Worker;

/// <summary>
/// Consome order.created com ack manual e executa a ordem com uma cotação recente.
///
/// Política de falha:
/// - negócio (ticker desconhecido, total acima do limite): ordem REJECTED, mensagem com ack;
/// - transitória (timeout, 429, 5xx, cotação velha): o Polly já tentou de novo no processo; a mensagem é republicada
///   na fila de retry com x-attempt + 1, e uma falha na 4ª tentativa rejeita a ordem com QUOTE_UNAVAILABLE;
/// - venenosa (JSON inválido, exceção inesperada): nack sem requeue, a mensagem vai para a DLQ
///   e a ordem continua PENDING;
/// - infraestrutura (MySQL ou broker fora durante o processamento): nack com requeue, nada se perde.
///
/// Duplicatas são barradas duas vezes: pela processed_messages (inbox) e pela checagem otimista de versão da ordem.
/// Uma ordem executada grava o evento order.executed no outbox, na mesma transação, para a projeção da carteira.
/// </summary>
public sealed class OrderProcessor(
    RabbitMqConnection rabbit,
    RabbitMqPublisher publisher,
    OrderRepository orders,
    InboxRepository inbox,
    IServiceScopeFactory scopeFactory,
    QuoteFreshnessPolicy freshness,
    TimeProvider clock,
    ILogger<OrderProcessor> logger) : QueueConsumer(rabbit, logger)
{
    public const string ConsumerName = "order-processor";

    protected override string QueueName => Topology.ProcessingQueue;

    protected override async Task HandleDeliveryAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        var headers = delivery.BasicProperties.Headers;
        var attempt = Math.Max(1, MessageHeaderReader.GetInt(headers, MessageHeaders.Attempt) ?? 1);
        var correlationId = MessageHeaderReader.GetString(headers, MessageHeaders.CorrelationId)
                            ?? delivery.BasicProperties.CorrelationId
                            ?? Guid.NewGuid().ToString("N");
        var body = delivery.Body.ToArray();

        using var activity = OrderFlowTelemetry.StartProcess(QueueName, headers);
        activity?.SetTag("orderflow.attempt", attempt);
        activity?.SetTag("orderflow.correlation_id", correlationId);

        using var correlationScope = LogContext.PushProperty(SerilogSetup.CorrelationIdProperty, correlationId);
        using var attemptScope = LogContext.PushProperty("attempt", attempt);
        using var redeliveredScope = LogContext.PushProperty("redelivered", delivery.Redelivered);

        try
        {
            var envelope = ParseEnvelope(body);
            var messageId = ResolveMessageId(delivery.BasicProperties, envelope.MessageId)
                            ?? throw new PoisonMessageException("Message has no usable message id.");

            activity?.SetTag("messaging.message.id", messageId.ToString());
            activity?.SetTag("orderflow.order_id", envelope.Payload.OrderId.ToString());
            using var orderScope = LogContext.PushProperty("orderId", envelope.Payload.OrderId);
            using var messageScope = LogContext.PushProperty("messageId", messageId);

            var outcome = await ProcessAsync(envelope.Payload, messageId, attempt, correlationId, body, stoppingToken);
            activity?.SetTag("orderflow.outcome", outcome);

            logger.LogInformation(
                "Order {orderId} processed with outcome {outcome}", envelope.Payload.OrderId, outcome);
            await TryAckAsync(channel, delivery.DeliveryTag);
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Desligando: sem ack. O broker reentrega a mensagem quando o canal fecha.
        }
        catch (Exception ex) when (FailureClassifier.Classify(ex) == FailureKind.Poison)
        {
            activity.RecordFailure(ex);
            activity?.SetTag("orderflow.outcome", "dead_lettered");
            logger.LogError(
                ex,
                "Poison message sent to {deadLetterQueue}; outcome {outcome}",
                Topology.DeadLetterQueue,
                "dead_lettered");
            await TryNackAsync(channel, delivery.DeliveryTag, requeue: false);
        }
        catch (Exception ex)
        {
            // O MySQL ou o broker falhou durante o processamento. Nada foi confirmado
            // (ou, se foi, a inbox torna a reentrega inócua), então a mensagem volta para a fila.
            activity.RecordFailure(ex);
            activity?.SetTag("orderflow.outcome", "requeued");
            logger.LogWarning(
                "Infrastructure failure while processing, message requeued in {requeueInSeconds}s; outcome {outcome}: {error}",
                RequeueDelay.TotalSeconds,
                "requeued",
                ex.Message);
            await DelayIgnoringCancellation(RequeueDelay, stoppingToken);
            await TryNackAsync(channel, delivery.DeliveryTag, requeue: true);
        }
    }

    private async Task<string> ProcessAsync(
        OrderCreatedPayload payload,
        Guid messageId,
        int attempt,
        string correlationId,
        byte[] body,
        CancellationToken ct)
    {
        if (await inbox.IsProcessedAsync(messageId, ConsumerName, ct))
        {
            return "duplicate_message";
        }

        var order = await orders.GetByPublicIdAsync(payload.OrderId, ct)
                    ?? throw new PoisonMessageException($"Order {payload.OrderId} does not exist.");

        if (order.Status != OrderStatus.Pending)
        {
            return "already_final";
        }

        var expectedVersion = order.Version;
        var now = clock.GetUtcNow().UtcDateTime;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var quotes = scope.ServiceProvider.GetRequiredService<IQuoteProvider>();

            var quote = await GetQuoteAsync(quotes, order.Ticker, ct);
            now = clock.GetUtcNow().UtcDateTime;
            var age = freshness.AgeOf(quote, now);

            using var sourceScope = LogContext.PushProperty("quoteSource", quote.Source);
            using var ageScope = LogContext.PushProperty("quoteAgeMs", (long)age.TotalMilliseconds);

            if (!freshness.IsFresh(quote, now))
            {
                throw new StaleQuoteException(age, freshness.MaxAge);
            }

            var total = Pricing.CalculateTotalBrl(order.Quantity, quote.PriceUsd, quote.UsdBrl);
            if (Pricing.ExceedsLimit(total))
            {
                order.Reject(RejectionReason.LimitExceeded, now, quote, total);
            }
            else
            {
                order.Execute(quote, total, now);
            }
        }
        catch (BusinessRuleException ex)
        {
            logger.LogInformation("Business rule rejected order {orderId}: {reason}", order.PublicId, ex.Message);
            order.Reject(ex.Reason, now);
        }
        catch (Exception ex) when (FailureClassifier.Classify(ex) == FailureKind.Transient && !ct.IsCancellationRequested)
        {
            var decision = RetryPolicy.Decide(attempt);
            if (!decision.GiveUp)
            {
                await publisher.PublishAsync(
                    exchange: string.Empty,
                    routingKey: Topology.RetryQueue,
                    body,
                    new OutgoingMessage(messageId, correlationId, MessageTypes.OrderCreated, decision.NextAttempt),
                    ct);
                logger.LogWarning(
                    "Transient failure on attempt {attempt}, retry {nextAttempt} scheduled in {retryInSeconds}s: {error}",
                    attempt,
                    decision.NextAttempt,
                    Topology.RetryDelayMilliseconds / 1000,
                    ex.Message);
                return "retry_scheduled";
            }

            logger.LogWarning(
                "Transient failure on attempt {attempt} of {maxAttempts}, giving up: {error}",
                attempt,
                RetryPolicy.MaxAttempts,
                ex.Message);
            order.Reject(RejectionReason.QuoteUnavailable, clock.GetUtcNow().UtcDateTime);
        }

        var processedAt = clock.GetUtcNow().UtcDateTime;
        var result = await orders.SaveOutcomeAsync(
            order, expectedVersion, messageId, ConsumerName, processedAt, BuildExecutedEvent(order, correlationId, processedAt), ct);

        return result switch
        {
            SaveOutcomeResult.Saved => order.Status == OrderStatus.Executed
                ? "executed"
                : $"rejected_{order.RejectionReason!.Value.ToCode().ToLowerInvariant()}",
            SaveOutcomeResult.VersionConflict => "already_processed",
            SaveOutcomeResult.DuplicateMessage => "duplicate_message",
            _ => throw new InvalidOperationException($"Unexpected save result {result}."),
        };
    }

    private static async Task<Quote> GetQuoteAsync(IQuoteProvider quotes, string ticker, CancellationToken ct)
    {
        using var activity = OrderFlowTelemetry.Source.StartActivity("quote get", ActivityKind.Internal);
        activity?.SetTag("orderflow.ticker", ticker);
        try
        {
            var quote = await quotes.GetQuoteAsync(ticker, ct);
            activity?.SetTag("orderflow.quote_source", quote.Source);
            return quote;
        }
        catch (Exception ex)
        {
            activity.RecordFailure(ex);
            throw;
        }
    }

    /// <summary>order.executed para a projeção da carteira; nulo quando a ordem não foi executada.</summary>
    private static OutboxMessage? BuildExecutedEvent(Order order, string correlationId, DateTime now)
    {
        if (order.Status != OrderStatus.Executed)
        {
            return null;
        }

        var envelope = new MessageEnvelope<OrderExecutedPayload>(
            Guid.NewGuid(),
            MessageTypes.OrderExecuted,
            now,
            correlationId,
            new OrderExecutedPayload(order.PublicId, order.ClientId, order.Ticker, order.Quantity, order.TotalBrl!.Value, order.UpdatedAt));

        return new OutboxMessage(
            envelope.MessageId,
            envelope.Type,
            Topology.OrderExecutedRoutingKey,
            JsonSerializer.Serialize(envelope, ContractJson.Options),
            correlationId,
            now,
            OrderFlowTelemetry.CurrentTraceParent());
    }

    private static MessageEnvelope<OrderCreatedPayload> ParseEnvelope(byte[] body)
    {
        MessageEnvelope<OrderCreatedPayload>? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<MessageEnvelope<OrderCreatedPayload>>(body, ContractJson.Options);
        }
        catch (JsonException ex)
        {
            throw new PoisonMessageException("Message body is not a valid order.created envelope.", ex);
        }

        if (envelope?.Payload is null || envelope.Payload.OrderId == Guid.Empty)
        {
            throw new PoisonMessageException("Message envelope has no payload or no orderId.");
        }

        return envelope;
    }
}
