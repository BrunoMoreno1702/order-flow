namespace OrderFlow.Domain.Orders;

/// <summary>Dinheiro só em decimal. O total é arredondado para centavos com arredondamento bancário (ToEven).</summary>
public static class Pricing
{
    public const decimal MaxOrderTotalBrl = 50_000m;

    public static decimal CalculateTotalBrl(decimal quantity, decimal priceUsd, decimal usdBrl) =>
        Math.Round(quantity * priceUsd * usdBrl, 2, MidpointRounding.ToEven);

    public static bool ExceedsLimit(decimal totalBrl) => totalBrl > MaxOrderTotalBrl;
}
