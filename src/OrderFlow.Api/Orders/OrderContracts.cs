using OrderFlow.Domain.Orders;

namespace OrderFlow.Api.Orders;

public sealed record CreateOrderRequest(string? Ticker, decimal? Quantity);

public sealed record CreateOrderResponse(Guid Id, string Status);

public sealed record OrderResponse(
    Guid Id,
    string Ticker,
    decimal Quantity,
    string Status,
    decimal? PriceUsd,
    decimal? UsdBrl,
    decimal? TotalBrl,
    DateTime? QuoteAt,
    string? QuoteSource,
    string? RejectionReason,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public static OrderResponse From(Order order) => new(
        order.PublicId,
        order.Ticker,
        order.Quantity,
        order.Status.ToCode(),
        order.PriceUsd,
        order.UsdBrl,
        order.TotalBrl,
        order.QuoteAt,
        order.QuoteSource,
        order.RejectionReason?.ToCode(),
        order.CreatedAt,
        order.UpdatedAt);
}

public sealed record PortfolioResponse(string ClientId, IReadOnlyList<PositionResponse> Positions, DateTime? UpdatedAt);

public sealed record PositionResponse(string Ticker, decimal Quantity, decimal TotalCostBrl);

public sealed record DeadLetterReprocessResponse(int Moved);

public sealed record StuckOrderResponse(Guid Id, string ClientId, string Ticker, decimal Quantity, DateTime CreatedAt, long PendingForSeconds);
