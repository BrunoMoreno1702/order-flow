using OrderFlow.Domain.Quotes;

namespace OrderFlow.Domain.Orders;

public sealed class Order
{
    private Order()
    {
    }

    public long Id { get; private set; }
    public Guid PublicId { get; private init; }
    public string ClientId { get; private init; } = string.Empty;
    public string IdempotencyKey { get; private init; } = string.Empty;
    public string RequestHash { get; private init; } = string.Empty;
    public string Ticker { get; private init; } = string.Empty;
    public decimal Quantity { get; private init; }
    public OrderStatus Status { get; private set; }
    public RejectionReason? RejectionReason { get; private set; }
    public decimal? PriceUsd { get; private set; }
    public decimal? UsdBrl { get; private set; }
    public decimal? TotalBrl { get; private set; }
    public DateTime? QuoteAt { get; private set; }
    public string? QuoteSource { get; private set; }

    /// <summary>Token de concorrência otimista, como foi lido do banco.</summary>
    public int Version { get; private init; }

    public DateTime CreatedAt { get; private init; }
    public DateTime UpdatedAt { get; private set; }

    public static Order CreateNew(
        Guid publicId,
        string clientId,
        string idempotencyKey,
        string requestHash,
        string ticker,
        decimal quantity,
        DateTime nowUtc) => new()
        {
            PublicId = publicId,
            ClientId = clientId,
            IdempotencyKey = idempotencyKey,
            RequestHash = requestHash,
            Ticker = ticker,
            Quantity = quantity,
            Status = OrderStatus.Pending,
            Version = 0,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc,
        };

    public static Order Rehydrate(
        long id,
        Guid publicId,
        string clientId,
        string idempotencyKey,
        string requestHash,
        string ticker,
        decimal quantity,
        OrderStatus status,
        RejectionReason? rejectionReason,
        decimal? priceUsd,
        decimal? usdBrl,
        decimal? totalBrl,
        DateTime? quoteAt,
        string? quoteSource,
        int version,
        DateTime createdAt,
        DateTime updatedAt) => new()
        {
            Id = id,
            PublicId = publicId,
            ClientId = clientId,
            IdempotencyKey = idempotencyKey,
            RequestHash = requestHash,
            Ticker = ticker,
            Quantity = quantity,
            Status = status,
            RejectionReason = rejectionReason,
            PriceUsd = priceUsd,
            UsdBrl = usdBrl,
            TotalBrl = totalBrl,
            QuoteAt = quoteAt,
            QuoteSource = quoteSource,
            Version = version,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
        };

    public void AssignId(long id)
    {
        if (Id != 0)
        {
            throw new InvalidOperationException("Order already has an id.");
        }

        Id = id;
    }

    public void Execute(Quote quote, decimal totalBrl, DateTime nowUtc)
    {
        OrderStateMachine.EnsureCanTransition(Status, OrderStatus.Executed);
        ApplyQuote(quote, totalBrl);
        Status = OrderStatus.Executed;
        RejectionReason = null;
        UpdatedAt = nowUtc;
    }

    public void Reject(RejectionReason reason, DateTime nowUtc, Quote? quote = null, decimal? totalBrl = null)
    {
        OrderStateMachine.EnsureCanTransition(Status, OrderStatus.Rejected);
        if (quote is not null)
        {
            ApplyQuote(quote, totalBrl);
        }

        Status = OrderStatus.Rejected;
        RejectionReason = reason;
        UpdatedAt = nowUtc;
    }

    private void ApplyQuote(Quote quote, decimal? totalBrl)
    {
        PriceUsd = quote.PriceUsd;
        UsdBrl = quote.UsdBrl;
        TotalBrl = totalBrl;
        QuoteAt = quote.QuotedAt;
        QuoteSource = quote.Source;
    }
}
