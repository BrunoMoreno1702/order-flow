using OrderFlow.Domain.Orders;

namespace OrderFlow.Infrastructure.Persistence;

/// <summary>Formato da linha da tabela orders, mapeado pelo Dapper.</summary>
internal sealed class OrderRow
{
    public ulong Id { get; set; }
    public Guid PublicId { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string RequestHash { get; set; } = string.Empty;
    public string Ticker { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? RejectionReason { get; set; }
    public decimal? PriceUsd { get; set; }
    public decimal? UsdBrl { get; set; }
    public decimal? TotalBrl { get; set; }
    public DateTime? QuoteAt { get; set; }
    public string? QuoteSource { get; set; }
    public int Version { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public Order ToDomain() => Order.Rehydrate(
        id: checked((long)Id),
        publicId: PublicId,
        clientId: ClientId,
        idempotencyKey: IdempotencyKey,
        requestHash: RequestHash,
        ticker: Ticker,
        quantity: OrderRules.Normalize(Quantity),
        status: OrderCodes.ParseStatus(Status),
        rejectionReason: RejectionReason is null ? null : OrderCodes.ParseRejectionReason(RejectionReason),
        priceUsd: PriceUsd is null ? null : OrderRules.Normalize(PriceUsd.Value),
        usdBrl: UsdBrl is null ? null : OrderRules.Normalize(UsdBrl.Value),
        totalBrl: TotalBrl,
        quoteAt: QuoteAt is null ? null : Utc(QuoteAt.Value),
        quoteSource: QuoteSource,
        version: Version,
        createdAt: Utc(CreatedAt),
        updatedAt: Utc(UpdatedAt));

    // DATETIME não guarda fuso; todo valor é gravado em UTC.
    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
