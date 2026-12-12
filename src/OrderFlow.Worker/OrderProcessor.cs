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
/// </summary>
public sealed class OrderProcessor(
    RabbitMqConnection rabbit,
    RabbitMqPublisher publisher,
    OrderRepository orders,
    InboxRepository inbox,
    IServiceScopeFactory scopeFactory,
    QuoteFreshnessPolicy freshness,
    TimeProvider clock,
    ILogger<OrderProcessor> logger) : BackgroundService
{
    public const string ConsumerName = "order-processor";

    private static readonly TimeSpan SetupRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RequeueDelay = TimeSpan.FromSeconds(2);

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
                await channel.BasicConsumeAsync(Topology.ProcessingQueue, autoAck: false, consumer, stoppingToken);

                logger.LogInformation(
                    "Consuming {queue} with prefetch {prefetch}", Topology.ProcessingQueue, Topology.PrefetchCount);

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
                    "RabbitMQ unavailable for the consumer, retrying in {retryInSeconds}s: {error}",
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

    private async Task HandleDeliveryAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        var headers = delivery.BasicProperties.Headers;
        var attempt = Math.Max(1, MessageHeaderReader.GetInt(headers, MessageHeaders.Attempt) ?? 1);
        var correlationId = MessageHeaderReader.GetString(headers, MessageHeaders.CorrelationId)
                            ?? delivery.BasicProperties.CorrelationId
                            ?? Guid.NewGuid().ToString("N");
        var body = delivery.Body.ToArray();

        using var correlationScope = LogContext.PushProperty(SerilogSetup.CorrelationIdProperty, correlationId);
        using var attemptScope = LogContext.PushProperty("attempt", attempt);
        using var redeliveredScope = LogContext.PushProperty("redelivered", delivery.Redelivered);

        try
        {
            var envelope = ParseEnvelope(body);
            var messageId = ResolveMessageId(delivery.BasicProperties, headers, envelope);

            using var orderScope = LogContext.PushProperty("orderId", envelope.Payload.OrderId);
            using var messageScope = LogContext.PushProperty("messageId", messageId);

            var outcome = await ProcessAsync(envelope.Payload, messageId, attempt, correlationId, body, stoppingToken);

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

            var quote = await quotes.GetQuoteAsync(order.Ticker, ct);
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

        var result = await orders.SaveOutcomeAsync(
            order, expectedVersion, messageId, ConsumerName, clock.GetUtcNow().UtcDateTime, ct);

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

    private static Guid ResolveMessageId(
        IReadOnlyBasicProperties properties,
        IDictionary<string, object?>? headers,
        MessageEnvelope<OrderCreatedPayload> envelope)
    {
        foreach (var candidate in new[] { properties.MessageId, MessageHeaderReader.GetString(headers, MessageHeaders.MessageId) })
        {
            if (Guid.TryParse(candidate, out var id))
            {
                return id;
            }
        }

        return envelope.MessageId != Guid.Empty
            ? envelope.MessageId
            : throw new PoisonMessageException("Message has no usable message id.");
    }

    private async Task TryAckAsync(IChannel channel, ulong deliveryTag)
    {
        try
        {
            await channel.BasicAckAsync(deliveryTag, multiple: false);
        }
        catch (Exception ex)
        {
            // O trabalho já foi confirmado; a reentrega que vier depois é absorvida pela inbox.
            logger.LogWarning("Could not ack delivery {deliveryTag}, it will be redelivered: {error}", deliveryTag, ex.Message);
        }
    }

    private async Task TryNackAsync(IChannel channel, ulong deliveryTag, bool requeue)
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

    private static async Task DelayIgnoringCancellation(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
        }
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
