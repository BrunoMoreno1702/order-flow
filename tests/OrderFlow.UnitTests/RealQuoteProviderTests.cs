using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using OrderFlow.Domain.Processing;
using OrderFlow.Infrastructure.Quotes;

namespace OrderFlow.UnitTests;

public class RealQuoteProviderTests
{
    private const string AwesomeApiBody = """{"USDBRL":{"code":"USD","codein":"BRL","bid":"5.4321","ask":"5.4331"}}""";

    [Fact]
    public async Task Combines_the_Finnhub_price_with_the_AwesomeAPI_bid()
    {
        var provider = CreateProvider("""{"c":189.5,"d":1.2,"t":1700000000}""", AwesomeApiBody, out _, out _);

        var quote = await provider.GetQuoteAsync("AAPL", CancellationToken.None);

        Assert.Equal(189.5m, quote.PriceUsd);
        Assert.Equal(5.4321m, quote.UsdBrl);
        Assert.Equal("finnhub", quote.Source);
        Assert.True(DateTime.UtcNow - quote.QuotedAt < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Unknown_symbol_is_a_business_failure()
    {
        // O Finnhub responde 200 com tudo zerado para um símbolo que não existe.
        var provider = CreateProvider("""{"c":0,"d":null,"dp":null,"h":0,"l":0,"o":0,"pc":0,"t":0}""", AwesomeApiBody, out _, out _);

        await Assert.ThrowsAsync<UnknownTickerException>(() => provider.GetQuoteAsync("XPTO", CancellationToken.None));
    }

    [Fact]
    public async Task Second_quote_within_the_cache_window_does_not_call_the_providers()
    {
        var provider = CreateProvider("""{"c":189.5,"t":1700000000}""", AwesomeApiBody, out var finnhubCalls, out var fxCalls);

        var first = await provider.GetQuoteAsync("AAPL", CancellationToken.None);
        var second = await provider.GetQuoteAsync("AAPL", CancellationToken.None);

        Assert.Equal(1, finnhubCalls.Count);
        Assert.Equal(1, fxCalls.Count);
        Assert.Equal(first.QuotedAt, second.QuotedAt);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Provider_errors_are_transient(HttpStatusCode status)
    {
        var provider = CreateProvider(status, AwesomeApiBody);

        var ex = await Assert.ThrowsAsync<QuoteUnavailableException>(() => provider.GetQuoteAsync("AAPL", CancellationToken.None));
        Assert.Equal(FailureKind.Transient, FailureClassifier.Classify(ex));
    }

    [Fact]
    public async Task Malformed_body_from_an_external_provider_is_transient()
    {
        var provider = CreateProvider("<html>bad gateway</html>", AwesomeApiBody, out _, out _);

        var ex = await Assert.ThrowsAsync<QuoteUnavailableException>(() => provider.GetQuoteAsync("AAPL", CancellationToken.None));
        Assert.Equal(FailureKind.Transient, FailureClassifier.Classify(ex));
    }

    [Fact]
    public void Cached_quotes_stay_within_the_maximum_quote_age()
    {
        var maxAge = OrderFlow.Domain.Quotes.QuoteFreshnessPolicy.Default.MaxAge;
        Assert.True(RealQuoteProvider.StockCacheDuration < maxAge);
        Assert.True(RealQuoteProvider.FxCacheDuration < maxAge);
    }

    private static RealQuoteProvider CreateProvider(
        string finnhubBody, string awesomeBody, out CallCounter finnhubCalls, out CallCounter fxCalls)
    {
        finnhubCalls = new CallCounter();
        fxCalls = new CallCounter();
        return Build(
            new StubHandler(HttpStatusCode.OK, finnhubBody, finnhubCalls),
            new StubHandler(HttpStatusCode.OK, awesomeBody, fxCalls));
    }

    private static RealQuoteProvider CreateProvider(HttpStatusCode finnhubStatus, string awesomeBody) =>
        Build(
            new StubHandler(finnhubStatus, "{}", new CallCounter()),
            new StubHandler(HttpStatusCode.OK, awesomeBody, new CallCounter()));

    private static RealQuoteProvider Build(HttpMessageHandler finnhub, HttpMessageHandler awesome) =>
        new(
            new FinnhubClient(new HttpClient(finnhub) { BaseAddress = new Uri("https://finnhub.test/api/v1/") }),
            new AwesomeApiClient(new HttpClient(awesome) { BaseAddress = new Uri("https://awesomeapi.test/") }),
            new MemoryCache(new MemoryCacheOptions()),
            TimeProvider.System);

    private sealed class CallCounter
    {
        public int Count;
    }

    private sealed class StubHandler(HttpStatusCode status, string body, CallCounter calls) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls.Count);
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
