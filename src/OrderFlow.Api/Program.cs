using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OrderFlow.Api;
using OrderFlow.Api.Health;
using OrderFlow.Api.Orders;
using OrderFlow.Infrastructure.Messaging;
using OrderFlow.Infrastructure.Observability;
using OrderFlow.Infrastructure.Persistence;
using OpenTelemetry.Trace;
using OrderFlow.Infrastructure.Portfolio;
using Serilog;
using Serilog.Events;

Log.Logger = new LoggerConfiguration().ConfigureOrderFlow("orderflow-api").CreateLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Services.AddSerilog();
    builder.Services.AddProblemDetails();
    builder.Services.AddExceptionHandler<DatabaseUnavailableExceptionHandler>();
    builder.Services.AddSingleton(TimeProvider.System);

    builder.Services.AddOrderFlowMySql(
        builder.Configuration.GetConnectionString("MySql")
        ?? throw new InvalidOperationException("ConnectionStrings:MySql is not configured."));
    builder.Services.AddOrderFlowMongo(
        builder.Configuration.GetConnectionString("Mongo")
        ?? throw new InvalidOperationException("ConnectionStrings:Mongo is not configured."));
    builder.Services.AddOrderFlowRabbitMq(builder.Configuration);
    builder.Services.AddSingleton<PlaceOrderHandler>();
    builder.Services.AddOrderFlowTracing(builder.Configuration, "orderflow-api", tracing =>
        tracing.AddAspNetCoreInstrumentation(options =>
            options.Filter = context => !context.Request.Path.StartsWithSegments("/health")));

    builder.Services.AddHealthChecks()
        .AddCheck<MySqlHealthCheck>("mysql", tags: ["ready"])
        .AddCheck<RabbitMqHealthCheck>("rabbitmq", tags: ["ready"])
        .AddCheck<MongoHealthCheck>("mongo", tags: ["ready"]);

    var app = builder.Build();

    app.UseMiddleware<CorrelationIdMiddleware>();
    app.UseSerilogRequestLogging(options =>
    {
        options.GetLevel = (context, _, exception) =>
            exception is not null || context.Response.StatusCode >= 500 ? LogEventLevel.Error
            : context.Request.Path.StartsWithSegments("/health") ? LogEventLevel.Verbose
            : LogEventLevel.Information;
    });
    app.UseExceptionHandler();
    app.UseStatusCodePages();

    app.MapOrderEndpoints();
    app.MapOpsEndpoints();

    app.MapHealthChecks("/health/live", new HealthCheckOptions
    {
        Predicate = _ => false,
        ResponseWriter = HealthResponseWriter.WriteAsync,
    });
    app.MapHealthChecks("/health/ready", new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("ready"),
        ResponseWriter = HealthResponseWriter.WriteAsync,
    });

    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "API terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>Exposto para o WebApplicationFactory dos testes de integração.</summary>
public partial class Program;
