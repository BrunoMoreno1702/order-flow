using System.Text.Json;
using System.Text.RegularExpressions;
using OrderFlow.Contracts;
using OrderFlow.Domain.Orders;
using OrderFlow.Infrastructure.Observability;
using OrderFlow.Infrastructure.Persistence;

namespace OrderFlow.Api.Orders;

/// <summary>
/// Aceita uma ordem: valida, grava orders + outbox em uma transação e responde 202.
/// A idempotência se apoia no UNIQUE(client_id, idempotency_key): o insert falha com 1062,
/// e o request_hash gravado distingue replay (mesmo payload) de conflito (payload diferente).
/// </summary>
public sealed partial class PlaceOrderHandler(OrderRepository orders, TimeProvider clock, ILogger<PlaceOrderHandler> logger)
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string ClientIdHeader = "X-Client-Id";
    public const string ReplayedHeader = "Idempotent-Replayed";
    public const string ClientIdError = "Header is required: 1 to 36 characters among letters, digits, '-' and '_'.";

    public static bool IsValidClientId(string? clientId) =>
        !string.IsNullOrEmpty(clientId) && ClientIdPattern().IsMatch(clientId);

    public async Task<IResult> HandleAsync(
        string? idempotencyKey,
        string? clientId,
        CreateOrderRequest? request,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrEmpty(idempotencyKey) || !IdempotencyKeyPattern().IsMatch(idempotencyKey))
        {
            errors[IdempotencyKeyHeader] = ["Header is required: 1 to 64 visible ASCII characters."];
        }

        if (!IsValidClientId(clientId))
        {
            errors[ClientIdHeader] = [ClientIdError];
        }

        foreach (var (field, messages) in OrderRules.Validate(request?.Ticker, request?.Quantity))
        {
            errors[field] = messages;
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var ticker = OrderRules.NormalizeTicker(request!.Ticker!);
        var quantity = OrderRules.Normalize(request.Quantity!.Value);
        var requestHash = IdempotencyHash.Compute(ticker, quantity);
        var correlationId = CorrelationIdMiddleware.Get(httpContext);
        // O contexto do trace vai junto do evento: o relay publica depois, fora desta requisição.
        var traceParent = OrderFlowTelemetry.CurrentTraceParent();
        var now = clock.GetUtcNow().UtcDateTime;

        var order = Order.CreateNew(Guid.NewGuid(), clientId!, idempotencyKey!, requestHash, ticker, quantity, now);
        var envelope = new MessageEnvelope<OrderCreatedPayload>(
            Guid.NewGuid(),
            MessageTypes.OrderCreated,
            now,
            correlationId,
            new OrderCreatedPayload(order.PublicId, order.ClientId, ticker, quantity));
        var outboxMessage = new OutboxMessage(
            envelope.MessageId,
            envelope.Type,
            Topology.OrderCreatedRoutingKey,
            JsonSerializer.Serialize(envelope, ContractJson.Options),
            correlationId,
            now,
            traceParent);

        var result = await orders.InsertWithOutboxAsync(order, outboxMessage, ct);
        if (result == InsertOrderResult.Created)
        {
            logger.LogInformation(
                "Order {orderId} accepted: {ticker} x {quantity}, outbox message {messageId}",
                order.PublicId, ticker, quantity, envelope.MessageId);
            return Accepted(order.PublicId);
        }

        var existing = await orders.GetByIdempotencyKeyAsync(clientId!, idempotencyKey!, ct)
                       ?? throw new InvalidOperationException("Duplicate idempotency key reported, but no order was found.");

        if (existing.RequestHash == requestHash)
        {
            logger.LogInformation("Idempotent replay for order {orderId}", existing.PublicId);
            httpContext.Response.Headers[ReplayedHeader] = "true";
            return Accepted(existing.PublicId);
        }

        logger.LogWarning("Idempotency key reused with a different payload; existing order {orderId}", existing.PublicId);
        return Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Idempotency-Key already used with a different payload",
            detail: $"This key already identifies order {existing.PublicId}. Use a new key for a new order.");
    }

    // O replay devolve exatamente o corpo 202 original; o status atual fica em GET /orders/{id}.
    private static IResult Accepted(Guid orderId) =>
        Results.Accepted($"/orders/{orderId}", new CreateOrderResponse(orderId, OrderStatus.Pending.ToCode()));

    [GeneratedRegex("^[\\x21-\\x7E]{1,64}$")]
    private static partial Regex IdempotencyKeyPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,36}$")]
    private static partial Regex ClientIdPattern();
}
