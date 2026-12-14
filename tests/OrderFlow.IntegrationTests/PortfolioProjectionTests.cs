using Microsoft.Extensions.DependencyInjection;
using OrderFlow.Infrastructure.Portfolio;
using OrderFlow.IntegrationTests.Infrastructure;

namespace OrderFlow.IntegrationTests;

/// <summary>Cenário 12: a projeção no Mongo é idempotente pelo id do evento.</summary>
[Collection(InfrastructureCollection.Name)]
public sealed class PortfolioProjectionTests(InfrastructureFixture fixture)
{
    private PortfolioStore CreateStore() =>
        new ServiceCollection()
            .AddSingleton(TimeProvider.System)
            .AddOrderFlowMongo(fixture.MongoConnectionString)
            .BuildServiceProvider()
            .GetRequiredService<PortfolioStore>();

    [Fact]
    public async Task Duplicate_event_does_not_double_the_position()
    {
        var store = CreateStore();
        var clientId = TestHelpers.NewClientId();
        var delta = new PositionDelta(Guid.NewGuid().ToString(), clientId, "AAPL", 2m, 2062.82m);

        Assert.Equal(ApplyResult.Applied, await store.ApplyAsync(delta, CancellationToken.None));
        Assert.Equal(ApplyResult.Duplicate, await store.ApplyAsync(delta, CancellationToken.None));

        var position = Assert.Single((await store.GetAsync(clientId, CancellationToken.None))!.Positions);
        Assert.Equal(2m, position.Quantity);
        Assert.Equal(2062.82m, position.TotalCostBrl);
    }

    [Fact]
    public async Task Distinct_events_accumulate_per_ticker()
    {
        var store = CreateStore();
        var clientId = TestHelpers.NewClientId();

        await store.ApplyAsync(new PositionDelta(Guid.NewGuid().ToString(), clientId, "AAPL", 2m, 2062.82m), CancellationToken.None);
        await store.ApplyAsync(new PositionDelta(Guid.NewGuid().ToString(), clientId, "AAPL", 0.5m, 515.71m), CancellationToken.None);
        await store.ApplyAsync(new PositionDelta(Guid.NewGuid().ToString(), clientId, "MSFT", 1m, 2262.30m), CancellationToken.None);

        var portfolio = (await store.GetAsync(clientId, CancellationToken.None))!;
        var aapl = portfolio.Positions.Single(p => p.Ticker == "AAPL");
        Assert.Equal(2.5m, aapl.Quantity);
        Assert.Equal(2578.53m, aapl.TotalCostBrl);
        Assert.Equal(1m, portfolio.Positions.Single(p => p.Ticker == "MSFT").Quantity);
        Assert.Equal(3, portfolio.AppliedEvents.Count);
    }

    [Fact]
    public async Task Concurrent_deliveries_of_the_same_event_apply_once()
    {
        var store = CreateStore();
        var clientId = TestHelpers.NewClientId();
        var delta = new PositionDelta(Guid.NewGuid().ToString(), clientId, "NVDA", 4m, 2632.35m);

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => store.ApplyAsync(delta, CancellationToken.None)));

        Assert.Single(results, r => r == ApplyResult.Applied);
        Assert.Equal(4m, Assert.Single((await store.GetAsync(clientId, CancellationToken.None))!.Positions).Quantity);
    }

    [Fact]
    public async Task Applied_events_list_is_capped()
    {
        var store = CreateStore();
        var clientId = TestHelpers.NewClientId();

        for (var i = 0; i < PortfolioStore.AppliedEventsWindow + 5; i++)
        {
            await store.ApplyAsync(new PositionDelta(Guid.NewGuid().ToString(), clientId, "TSLA", 1m, 10m), CancellationToken.None);
        }

        var portfolio = (await store.GetAsync(clientId, CancellationToken.None))!;
        Assert.Equal(PortfolioStore.AppliedEventsWindow, portfolio.AppliedEvents.Count);
        Assert.Equal(PortfolioStore.AppliedEventsWindow + 5, portfolio.Positions.Single().Quantity);
    }
}
