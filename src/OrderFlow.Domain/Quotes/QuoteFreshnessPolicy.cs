namespace OrderFlow.Domain.Quotes;

/// <summary>
/// Uma cotação só pode ser usada enquanto é recente. Nunca há fallback para cotação velha:
/// cotação velha é tratada como "sem cotação".
/// </summary>
public sealed class QuoteFreshnessPolicy(TimeSpan maxAge)
{
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromSeconds(60);

    /// <summary>Uma cotação levemente no futuro é aceita para absorver diferença de relógio entre máquinas.</summary>
    public static readonly TimeSpan ClockSkewTolerance = TimeSpan.FromSeconds(5);

    public TimeSpan MaxAge { get; } = maxAge;

    public static QuoteFreshnessPolicy Default { get; } = new(DefaultMaxAge);

    public TimeSpan AgeOf(Quote quote, DateTime nowUtc) => nowUtc - quote.QuotedAt;

    public bool IsFresh(Quote quote, DateTime nowUtc)
    {
        var age = AgeOf(quote, nowUtc);
        return age <= MaxAge && age >= -ClockSkewTolerance;
    }
}
