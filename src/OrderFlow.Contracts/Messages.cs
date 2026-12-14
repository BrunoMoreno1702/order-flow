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

/// <param name="TotalBrl">Custo total da execução em BRL, já arredondado.</param>
public sealed record OrderExecutedPayload(
    Guid OrderId,
    string ClientId,
    string Ticker,
    decimal Quantity,
    decimal TotalBrl,
    DateTime ExecutedAt);

public static class ContractJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
