using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using OrderFlow.Domain.Processing;
using OrderFlow.Domain.Quotes;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace OrderFlow.Infrastructure.Quotes;

/// <summary>
/// Cotação real: preço da ação no Finnhub e câmbio USD/BRL na AwesomeAPI, ligada quando FINNHUB_API_KEY existe.
///
/// O cache (15s para ações, 30s para câmbio) protege o rate limit do plano gratuito. QuotedAt é o instante da
/// busca mais antiga das duas, então uma cotação vinda do cache tem no máximo 30s, dentro da idade máxima de 60s.
/// Não há fallback: se o provedor não responde e o cache expirou, a falha é transitória e segue a política de retry.
/// </summary>
public sealed class RealQuoteProvider(FinnhubClient finnhub, AwesomeApiClient awesomeApi, IMemoryCache cache, TimeProvider clock)
    : IQuoteProvider
{
    public const string SourceName = "finnhub";
    public static readonly TimeSpan StockCacheDuration = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan FxCacheDuration = TimeSpan.FromSeconds(30);

    public async Task<Quote> GetQuoteAsync(string ticker, CancellationToken cancellationToken)
    {
        var price = await GetCachedAsync($"quote:stock:{ticker}", StockCacheDuration,
            ct => finnhub.GetPriceUsdAsync(ticker, ct), cancellationToken);
        var fx = await GetCachedAsync("quote:fx:USD-BRL", FxCacheDuration, awesomeApi.GetUsdBrlAsync, cancellationToken);

        var quotedAt = price.FetchedAt < fx.FetchedAt ? price.FetchedAt : fx.FetchedAt;
        return new Quote(ticker, price.Value, fx.Value, quotedAt, SourceName);
    }

    private async Task<CachedValue> GetCachedAsync(
        string key, TimeSpan duration, Func<CancellationToken, Task<decimal>> fetch, CancellationToken ct)
    {
        if (cache.TryGetValue(key, out CachedValue? cached) && cached is not null)
        {
            return cached;
        }

        var value = new CachedValue(await fetch(ct), clock.GetUtcNow().UtcDateTime);
        cache.Set(key, value, duration);
        return value;
    }

    private sealed record CachedValue(decimal Value, DateTime FetchedAt);
}

/// <summary>GET /quote do Finnhub. A chave vai no header X-Finnhub-Token, nunca na URL (que aparece em logs e traces).</summary>
public sealed class FinnhubClient(HttpClient httpClient)
{
    public async Task<decimal> GetPriceUsdAsync(string ticker, CancellationToken ct)
    {
        using var response = await ProviderHttp.GetAsync(httpClient, $"quote?symbol={Uri.EscapeDataString(ticker)}", "Finnhub", ct);
        var body = await ProviderHttp.ReadJsonAsync<FinnhubQuote>(response, "Finnhub", ct);

        // Símbolo desconhecido: o Finnhub responde 200 com tudo zerado.
        if (body.Current <= 0 && body.Timestamp == 0)
        {
            throw new UnknownTickerException(ticker);
        }

        return body.Current;
    }

    private sealed record FinnhubQuote(
        [property: JsonPropertyName("c")] decimal Current,
        [property: JsonPropertyName("t")] long Timestamp);
}

/// <summary>GET /json/last/USD-BRL da AwesomeAPI. O campo bid vem como texto.</summary>
public sealed class AwesomeApiClient(HttpClient httpClient)
{
    public async Task<decimal> GetUsdBrlAsync(CancellationToken ct)
    {
        using var response = await ProviderHttp.GetAsync(httpClient, "json/last/USD-BRL", "AwesomeAPI", ct);
        var body = await ProviderHttp.ReadJsonAsync<Dictionary<string, AwesomeApiRate>>(response, "AwesomeAPI", ct);

        if (!body.TryGetValue("USDBRL", out var rate)
            || !decimal.TryParse(rate.Bid, NumberStyles.Number, CultureInfo.InvariantCulture, out var bid)
            || bid <= 0)
        {
            throw new QuoteUnavailableException("AwesomeAPI answered without a usable USDBRL bid.");
        }

        return bid;
    }

    private sealed record AwesomeApiRate([property: JsonPropertyName("bid")] string? Bid);
}

/// <summary>Traduz falhas HTTP de provedores externos em falhas de domínio, depois do pipeline de resiliência.</summary>
internal static class ProviderHttp
{
    public static async Task<HttpResponseMessage> GetAsync(HttpClient httpClient, string path, string provider, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(path, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException or BrokenCircuitException
                                   || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new QuoteUnavailableException($"{provider} did not answer: {ex.Message}", ex);
        }

        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new QuoteUnavailableException(status == (int)HttpStatusCode.TooManyRequests
                ? $"{provider} rate limit (429) after in-process retries."
                : $"{provider} answered {status} after in-process retries.");
        }

        return response;
    }

    public static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, string provider, CancellationToken ct)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(ct)
                   ?? throw new QuoteUnavailableException($"{provider} returned an empty body.");
        }
        catch (JsonException ex)
        {
            // Diferente do Fake: um corpo inválido de um provedor externo (página de erro de um proxy, por exemplo)
            // costuma ser passageiro, então é tratado como transitório.
            throw new QuoteUnavailableException($"{provider} returned a malformed body.", ex);
        }
    }
}
