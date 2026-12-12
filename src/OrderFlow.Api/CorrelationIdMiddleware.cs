using System.Text.RegularExpressions;
using OrderFlow.Infrastructure.Observability;
using Serilog.Context;

namespace OrderFlow.Api;

/// <summary>
/// Lê o X-Correlation-Id (ou gera um), devolve na resposta e coloca no contexto de log.
/// O mesmo id é gravado no outbox e viaja nos headers da mensagem até o worker.
/// </summary>
public sealed partial class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Correlation-Id";
    private const string ItemKey = "CorrelationId";

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[HeaderName].ToString();
        var correlationId = AllowedCorrelationId().IsMatch(incoming) ? incoming : Guid.NewGuid().ToString("N");

        context.Items[ItemKey] = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty(SerilogSetup.CorrelationIdProperty, correlationId))
        {
            await next(context);
        }
    }

    public static string Get(HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var value) && value is string id ? id : Guid.NewGuid().ToString("N");

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,64}$")]
    private static partial Regex AllowedCorrelationId();
}
