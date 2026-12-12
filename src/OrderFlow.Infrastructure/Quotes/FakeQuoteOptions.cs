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

public sealed record FakeQuoteOptions(FakeQuoteFailureMode FailureMode, int LatencyMs)
{
    public const string FailureModeVariable = "QUOTE_FAILURE_MODE";
    public const string LatencyVariable = "FAKE_LATENCY_MS";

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

        return new FakeQuoteOptions(mode, latency);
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
