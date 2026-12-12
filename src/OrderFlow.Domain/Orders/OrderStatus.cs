namespace OrderFlow.Domain.Orders;

public enum OrderStatus
{
    Pending,
    Executed,
    Rejected,
}

public enum RejectionReason
{
    QuoteUnavailable,
    UnknownTicker,
    LimitExceeded,
}

/// <summary>Códigos de texto estáveis usados no banco e na API pública.</summary>
public static class OrderCodes
{
    public static string ToCode(this OrderStatus status) => status switch
    {
        OrderStatus.Pending => "PENDING",
        OrderStatus.Executed => "EXECUTED",
        OrderStatus.Rejected => "REJECTED",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static OrderStatus ParseStatus(string code) => code switch
    {
        "PENDING" => OrderStatus.Pending,
        "EXECUTED" => OrderStatus.Executed,
        "REJECTED" => OrderStatus.Rejected,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Unknown order status code"),
    };

    public static string ToCode(this RejectionReason reason) => reason switch
    {
        RejectionReason.QuoteUnavailable => "QUOTE_UNAVAILABLE",
        RejectionReason.UnknownTicker => "UNKNOWN_TICKER",
        RejectionReason.LimitExceeded => "LIMIT_EXCEEDED",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    public static RejectionReason ParseRejectionReason(string code) => code switch
    {
        "QUOTE_UNAVAILABLE" => RejectionReason.QuoteUnavailable,
        "UNKNOWN_TICKER" => RejectionReason.UnknownTicker,
        "LIMIT_EXCEEDED" => RejectionReason.LimitExceeded,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Unknown rejection reason code"),
    };
}
