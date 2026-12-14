using OrderFlow.Infrastructure.Observability;
using OrderFlow.Infrastructure.Quotes;
using OrderFlow.Worker;
using Serilog;

Log.Logger = new LoggerConfiguration().ConfigureOrderFlow("orderflow-worker").CreateLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);

    builder.Services.AddSerilog();
    builder.Services.AddOrderFlowWorker(builder.Configuration);

    var host = builder.Build();
    if (QuoteProviderSetup.UsesRealProvider(builder.Configuration))
    {
        Log.Information("Worker starting with real quotes from {quoteSource}", RealQuoteProvider.SourceName);
    }
    else
    {
        var fake = host.Services.GetRequiredService<FakeQuoteOptions>();
        Log.Information(
            "Worker starting with fake quotes: failure mode {quoteFailureMode}, simulated latency {fakeLatencyMs} ms, BROKEN fixed {brokenTickerFixed}",
            fake.FailureMode,
            fake.LatencyMs,
            fake.BrokenTickerFixed);
    }

    if (string.Equals(builder.Configuration[WorkerSetup.ProjectorEnabledVariable], "false", StringComparison.OrdinalIgnoreCase))
    {
        Log.Warning("Portfolio projector disabled: order.executed events wait in {queue}", OrderFlow.Contracts.Topology.PortfolioProjectionQueue);
    }

    await host.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Worker terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}
