using OrderFlow.IntegrationTests.Infrastructure;
using static OrderFlow.IntegrationTests.Infrastructure.TestHelpers;

namespace OrderFlow.IntegrationTests;

/// <summary>Caminho feliz completo: API → outbox → fila → worker (Fake) → MySQL → order.executed → Mongo.</summary>
[Collection(InfrastructureCollection.Name)]
public sealed class EndToEndTests(InfrastructureFixture fixture)
{
    [Fact]
    public async Task Order_is_executed_and_shows_up_in_the_portfolio()
    {
        var api = fixture.Api.CreateClient();
        var clientId = NewClientId();
        await using var worker = await WorkerHost.StartAsync();

        var orderId = await PlaceOrderAsync(api, clientId, "AAPL", 2m);

        var order = await EventuallyAsync(() => GetOrderAsync(api, orderId), o => o.GetProperty("status").GetString() != "PENDING");
        Assert.Equal("EXECUTED", order.GetProperty("status").GetString());
        Assert.Equal("fake", order.GetProperty("quoteSource").GetString());
        // 2 × 189.25 × 5.45 = 2062.825 → 2062.82 (arredondamento bancário).
        Assert.Equal(2062.82m, order.GetProperty("totalBrl").GetDecimal());

        var portfolio = await EventuallyAsync(() => GetPortfolioAsync(api, clientId), p => PositionQuantity(p, "AAPL") is not null);
        var position = Assert.Single(portfolio.GetProperty("positions").EnumerateArray());
        Assert.Equal("AAPL", position.GetProperty("ticker").GetString());
        Assert.Equal(2m, position.GetProperty("quantity").GetDecimal());
        Assert.Equal(2062.82m, position.GetProperty("totalCostBrl").GetDecimal());
        Assert.Equal(System.Text.Json.JsonValueKind.String, portfolio.GetProperty("updatedAt").ValueKind);
    }
}
