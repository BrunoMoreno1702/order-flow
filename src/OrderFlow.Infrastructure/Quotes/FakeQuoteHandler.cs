using System.Net;
using System.Net.Http.Json;

namespace OrderFlow.Infrastructure.Quotes;

/// <summary>
/// Faz o papel de uma API remota de cotação no nível HTTP, para que o HttpClient e o pipeline de
/// resiliência reais rodem na frente dela. Os modos de falha vêm de QUOTE_FAILURE_MODE.
/// </summary>
public sealed class FakeQuoteHandler(FakeQuoteOptions options, FakeQuoteState state, TimeProvider clock) : HttpMessageHandler
{
    /// <summary>Câmbio USD/BRL simulado.</summary>
    public const decimal UsdBrl = 5.4500m;

    /// <summary>
    /// Ticker que faz o Fake responder com corpo inválido: um erro inesperado, usado para demonstrar a DLQ.
    /// Com FAKE_BROKEN_TICKER_FIXED=true ele responde normalmente, simulando o bug corrigido.
    /// </summary>
    public const string MalformedResponseTicker = "BROKEN";

    private static readonly IReadOnlyDictionary<string, decimal> PricesUsd = new Dictionary<string, decimal>
    {
        ["AAPL"] = 189.25m,
        ["MSFT"] = 415.10m,
        ["NVDA"] = 120.75m,
        ["GOOGL"] = 172.40m,
        ["AMZN"] = 185.60m,
        ["META"] = 505.30m,
        ["TSLA"] = 248.90m,
        ["BRK.B"] = 452.15m,
        [MalformedResponseTicker] = 1m,
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var callNumber = state.NextCallNumber();

        if (options.LatencyMs > 0)
        {
            await Task.Delay(options.LatencyMs, cancellationToken);
        }

        switch (options.FailureMode)
        {
            case FakeQuoteFailureMode.Timeout:
                await Task.Delay(Timeout.Infinite, cancellationToken);
                break;
            case FakeQuoteFailureMode.AlwaysFail:
                throw new HttpRequestException("Simulated connection failure to the quote provider.");
            case FakeQuoteFailureMode.InternalServerError:
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            case FakeQuoteFailureMode.TooManyRequestsFirst3 when callNumber <= 3:
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        }

        var ticker = Uri.UnescapeDataString(request.RequestUri!.Segments[^1]).ToUpperInvariant();
        if (!PricesUsd.TryGetValue(ticker, out var price))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (ticker == MalformedResponseTicker && !options.BrokenTickerFixed)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ticker\": \"BROKEN\", \"priceUsd\": ", System.Text.Encoding.UTF8, "application/json"),
            };
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new FakeQuoteResponse(ticker, price, UsdBrl, clock.GetUtcNow().UtcDateTime)),
        };
    }
}

public sealed record FakeQuoteResponse(string Ticker, decimal PriceUsd, decimal UsdBrl, DateTime QuotedAt);
