using OrderFlow.Domain.Orders;

namespace OrderFlow.UnitTests;

public class PricingTests
{
    [Fact]
    public void Total_is_quantity_times_price_times_rate_rounded_to_cents()
    {
        // 2.5 x 189.25 x 5.45 = 2578.53125
        var total = Pricing.CalculateTotalBrl(2.5m, 189.25m, 5.45m);

        Assert.Equal(2578.53m, total);
    }

    [Theory]
    [InlineData("0.125", "0.12")] // ponto médio, dígito anterior par: arredonda para baixo
    [InlineData("0.135", "0.14")] // ponto médio, dígito anterior ímpar: arredonda para cima
    [InlineData("0.145", "0.14")]
    [InlineData("0.1251", "0.13")] // acima do ponto médio sempre arredonda para cima
    public void Rounding_is_bankers_rounding(string raw, string expected)
    {
        var total = Pricing.CalculateTotalBrl(1m, decimal.Parse(raw), 1m);

        Assert.Equal(decimal.Parse(expected), total);
    }

    [Fact]
    public void Calculation_keeps_decimal_precision_with_fractional_quantities()
    {
        // 0.000001 x 100 x 5 = 0.0005 -> 0.00 (ToEven); um double perderia precisão aqui.
        Assert.Equal(0.00m, Pricing.CalculateTotalBrl(0.000001m, 100m, 5m));
        Assert.Equal(1234567.89m, Pricing.CalculateTotalBrl(123456.789m, 10m, 1m));
    }

    [Theory]
    [InlineData("50000.00", false)]
    [InlineData("49999.99", false)]
    [InlineData("50000.01", true)]
    public void Limit_is_fifty_thousand_reais_inclusive(string total, bool exceeds)
    {
        Assert.Equal(exceeds, Pricing.ExceedsLimit(decimal.Parse(total)));
    }
}
