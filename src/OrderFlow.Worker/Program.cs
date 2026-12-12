using OrderFlow.Infrastructure.Messaging;
using OrderFlow.Infrastructure.Observability;
using OrderFlow.Infrastructure.Persistence;
using OrderFlow.Infrastructure.Quotes;
using OrderFlow.Worker;
using Serilog;

Log.Logger = new LoggerConfiguration().ConfigureOrderFlow("orderflow-worker").CreateLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);

    builder.Services.AddSerilog();
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddOrderFlowMySql(
        builder.Configuration.GetConnectionString("MySql")
        ?? throw new InvalidOperationException("ConnectionStrings:MySql is not configured."));
    builder.Services.AddOrderFlowRabbitMq(builder.Configuration);
    builder.Services.AddQuoteProvider(builder.Configuration);

    builder.Services.AddHostedService<OutboxRelay>();
    builder.Services.AddHostedService<OrderProcessor>();
    builder.Services.AddHostedService<StuckOrderMonitor>();

    var host = builder.Build();
    var fake = host.Services.GetRequiredService<FakeQuoteOptions>();
    Log.Information(
        "Worker starting with quote failure mode {quoteFailureMode} and simulated latency {fakeLatencyMs} ms",
        fake.FailureMode,
        fake.LatencyMs);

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
