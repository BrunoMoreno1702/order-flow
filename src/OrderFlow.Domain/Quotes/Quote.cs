namespace OrderFlow.Domain.Quotes;

/// <param name="QuotedAt">Instante (UTC) em que o provedor gerou o preço.</param>
public sealed record Quote(string Ticker, decimal PriceUsd, decimal UsdBrl, DateTime QuotedAt, string Source);

public interface IQuoteProvider
{
    /// <exception cref="Processing.UnknownTickerException">O provedor não conhece o ticker.</exception>
    /// <exception cref="Processing.QuoteUnavailableException">O provedor não conseguiu responder.</exception>
    Task<Quote> GetQuoteAsync(string ticker, CancellationToken cancellationToken);
}
