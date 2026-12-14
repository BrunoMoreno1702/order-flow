using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace OrderFlow.Infrastructure.Quotes;

public enum FakeQuoteFailureMode
{
    None,
    TooManyRequestsFirst3,
    Timeout,
    AlwaysFail,
    InternalServerError,
}

/// <param name="BrokenTickerFixed">Simula o deploy da correção: o ticker BROKEN passa a ter cotação válida (cenário 13).</param>
public sealed record FakeQuoteOptions(FakeQuoteFailureMode FailureMode, int LatencyMs, bool BrokenTickerFixed = false)
{
    public const string FailureModeVariable = "QUOTE_FAILURE_MODE";
    public const string LatencyVariable = "FAKE_LATENCY_MS";
    public const string BrokenTickerFixedVariable = "FAKE_BROKEN_TICKER_FIXED";

    public static FakeQuoteOptions FromConfiguration(IConfiguration configuration)
    {
        var mode = ParseMode(configuration[FailureModeVariable]);
        var latencyText = configuration[LatencyVariable];
        var latency = 0;
        if (!string.IsNullOrWhiteSpace(latencyText)
            && (!int.TryParse(latencyText, NumberStyles.Integer, CultureInfo.InvariantCulture, out latency) || latency < 0))
        {
            throw new InvalidOperationException($"{LatencyVariable} must be a non-negative integer, got '{latencyText}'.");
        }

        var fixedText = configuration[BrokenTickerFixedVariable];
        var brokenFixed = false;
        if (!string.IsNullOrWhiteSpace(fixedText) && !bool.TryParse(fixedText, out brokenFixed))
        {
            throw new InvalidOperationException($"{BrokenTickerFixedVariable} must be true or false, got '{fixedText}'.");
        }

        return new FakeQuoteOptions(mode, latency, brokenFixed);
    }

    public static FakeQuoteFailureMode ParseMode(string? value) => (value?.Trim().ToLowerInvariant()) switch
    {
        null or "" or "none" => FakeQuoteFailureMode.None,
        "429_first_3" => FakeQuoteFailureMode.TooManyRequestsFirst3,
        "timeout" => FakeQuoteFailureMode.Timeout,
        "always_fail" => FakeQuoteFailureMode.AlwaysFail,
        "500" => FakeQuoteFailureMode.InternalServerError,
        _ => throw new InvalidOperationException(
            $"{FailureModeVariable} must be one of: none, 429_first_3, timeout, always_fail, 500. Got '{value}'."),
    };
}

/// <summary>Contador de chamadas do processo inteiro: "429_first_3" significa as três primeiras chamadas desde que o worker subiu.</summary>
public sealed class FakeQuoteState
{
    private int _calls;

    public int NextCallNumber() => Interlocked.Increment(ref _calls);
}
