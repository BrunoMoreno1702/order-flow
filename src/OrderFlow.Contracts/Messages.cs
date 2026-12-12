using System.Text.Json;

namespace OrderFlow.Contracts;

public sealed record MessageEnvelope<TPayload>(
    Guid MessageId,
    string Type,
    DateTime OccurredAt,
    string CorrelationId,
    TPayload Payload);

public sealed record OrderCreatedPayload(
    Guid OrderId,
    string ClientId,
    string Ticker,
    decimal Quantity);

public static class ContractJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
