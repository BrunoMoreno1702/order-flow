using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OrderFlow.Domain.Processing;
using OrderFlow.Domain.Quotes;
using Polly.Timeout;

namespace OrderFlow.Infrastructure.Quotes;

/// <summary>
/// Chama a API de cotação (falsa) por um HttpClient resiliente e traduz os resultados HTTP em falhas de domínio.
/// </summary>
public sealed class FakeQuoteProvider(HttpClient httpClient) : IQuoteProvider
{
    public const string SourceName = "fake";

    public async Task<Quote> GetQuoteAsync(string ticker, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync($"quotes/{Uri.EscapeDataString(ticker)}", cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new QuoteUnavailableException($"Quote provider did not answer: {ex.Message}", ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new UnknownTickerException(ticker);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new QuoteUnavailableException(
                    $"Quote provider answered {(int)response.StatusCode} after in-process retries.");
            }

            FakeQuoteResponse? body;
            try
            {
                body = await response.Content.ReadFromJsonAsync<FakeQuoteResponse>(cancellationToken);
            }
            catch (JsonException ex)
            {
                // Não é transitório: a mesma requisição receberá a mesma resposta quebrada. Classificado como venenoso.
                throw new InvalidOperationException("Quote provider returned a malformed body.", ex);
            }

            if (body is null)
            {
                throw new InvalidOperationException("Quote provider returned an empty body.");
            }

            return new Quote(
                body.Ticker,
                body.PriceUsd,
                body.UsdBrl,
                DateTime.SpecifyKind(body.QuotedAt, DateTimeKind.Utc),
                SourceName);
        }
    }
}
