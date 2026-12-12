using System.Text.RegularExpressions;

namespace OrderFlow.Domain.Orders;

/// <summary>Regras de entrada de uma nova ordem.</summary>
public static partial class OrderRules
{
    public const int MaxQuantityDecimals = 6;
    public const decimal MaxQuantity = 1_000_000m;

    /// <summary>Tempo a partir do qual uma ordem que não saiu de PENDING é considerada presa.</summary>
    public static readonly TimeSpan StuckOrderThreshold = TimeSpan.FromMinutes(2);

    public static string NormalizeTicker(string ticker) => ticker.Trim().ToUpperInvariant();

    public static IReadOnlyDictionary<string, string[]> Validate(string? ticker, decimal? quantity)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(ticker))
        {
            errors["ticker"] = ["Ticker is required."];
        }
        else if (!TickerPattern().IsMatch(NormalizeTicker(ticker)))
        {
            errors["ticker"] = ["Ticker must have 1 to 10 characters: a letter followed by letters, digits or dots."];
        }

        if (quantity is null)
        {
            errors["quantity"] = ["Quantity is required."];
        }
        else if (quantity <= 0)
        {
            errors["quantity"] = ["Quantity must be greater than zero."];
        }
        else if (quantity > MaxQuantity)
        {
            errors["quantity"] = [$"Quantity must be at most {MaxQuantity}."];
        }
        else if (Normalize(quantity.Value).Scale > MaxQuantityDecimals)
        {
            errors["quantity"] = [$"Quantity accepts at most {MaxQuantityDecimals} decimal places."];
        }

        return errors;
    }

    /// <summary>Remove zeros à direita: 2.500000 vira 2.5.</summary>
    public static decimal Normalize(decimal value) => value / 1.0000000000000000000000000000m;

    [GeneratedRegex("^[A-Z][A-Z0-9.]{0,9}$")]
    private static partial Regex TickerPattern();
}
