using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace OrderFlow.Infrastructure.Observability;

public static class SerilogSetup
{
    public const string CorrelationIdProperty = "correlationId";

    /// <summary>Logs em JSON no stdout, enriquecidos com o LogContext (correlationId, orderId, attempt...).</summary>
    public static LoggerConfiguration ConfigureOrderFlow(this LoggerConfiguration configuration, string application) =>
        configuration
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
            .MinimumLevel.Override("Polly", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("app", application)
            .WriteTo.Console(new RenderedCompactJsonFormatter());
}
