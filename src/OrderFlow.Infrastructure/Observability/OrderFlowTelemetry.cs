using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OrderFlow.Contracts;
using OrderFlow.Infrastructure.Messaging;

namespace OrderFlow.Infrastructure.Observability;

/// <summary>
/// Spans próprios do OrderFlow e a propagação do contexto W3C pela fila.
///
/// O RabbitMQ.Client 7 tem instrumentação nativa, mas ela propaga o contexto de quem chama o BasicPublish.
/// Aqui quem publica é o relay do outbox, fora da requisição HTTP, então o trace da API se perderia.
/// Por isso o traceparent é gravado na linha do outbox e injetado/extraído manualmente nos headers.
/// </summary>
public static class OrderFlowTelemetry
{
    public const string SourceName = "OrderFlow";
    public const string OtlpEndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";

    public static readonly ActivitySource Source = new(SourceName);

    /// <summary>O traceparent da atividade atual, para gravar junto do evento no outbox.</summary>
    public static string? CurrentTraceParent() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;

    /// <summary>Span de publicação, filho do contexto gravado no outbox (quando houver).</summary>
    public static Activity? StartPublish(string destination, string routingKey, Guid messageId, string? traceParent)
    {
        ActivityContext.TryParse(traceParent, null, out var parent);
        var activity = Source.StartActivity($"{destination} publish", ActivityKind.Producer, parent);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.operation", "publish");
        activity?.SetTag("messaging.destination.name", destination);
        activity?.SetTag("messaging.rabbitmq.destination.routing_key", routingKey);
        activity?.SetTag("messaging.message.id", messageId.ToString());
        return activity;
    }

    /// <summary>Span de processamento de uma entrega, continuando o trace que veio nos headers.</summary>
    public static Activity? StartProcess(string queue, IDictionary<string, object?>? headers)
    {
        var traceParent = MessageHeaderReader.GetString(headers, MessageHeaders.TraceParent);
        var traceState = MessageHeaderReader.GetString(headers, MessageHeaders.TraceState);
        ActivityContext.TryParse(traceParent, traceState, out var parent);

        var activity = Source.StartActivity($"{queue} process", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.operation", "process");
        activity?.SetTag("messaging.destination.name", queue);
        return activity;
    }

    /// <summary>Escreve o contexto da atividade atual nos headers de uma mensagem de saída.</summary>
    public static void Inject(IDictionary<string, object?> headers)
    {
        if (Activity.Current is not { IdFormat: ActivityIdFormat.W3C } activity)
        {
            return;
        }

        headers[MessageHeaders.TraceParent] = activity.Id;
        if (!string.IsNullOrEmpty(activity.TraceStateString))
        {
            headers[MessageHeaders.TraceState] = activity.TraceStateString;
        }
    }

    public static void RecordFailure(this Activity? activity, Exception exception)
    {
        if (activity is null)
        {
            return;
        }

        activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        activity.AddException(exception);
    }

    /// <summary>
    /// Liga o tracing via OTLP só quando OTEL_EXPORTER_OTLP_ENDPOINT está definido (no compose, o Aspire Dashboard).
    /// Sem a variável, nenhum listener é registrado e os spans próprios não custam nada.
    /// </summary>
    public static IServiceCollection AddOrderFlowTracing(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName,
        Action<TracerProviderBuilder>? configure = null)
    {
        if (string.IsNullOrWhiteSpace(configuration[OtlpEndpointVariable]))
        {
            return services;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(configuration["OTEL_SERVICE_NAME"] ?? serviceName))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(SourceName)
                    .AddSource("MySqlConnector")
                    .AddHttpClientInstrumentation();
                configure?.Invoke(tracing);
                tracing.AddOtlpExporter();
            });

        return services;
    }
}
