using OrderFlow.Domain.Quotes;

namespace OrderFlow.UnitTests;

public class QuoteFreshnessPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);
    private readonly QuoteFreshnessPolicy _policy = QuoteFreshnessPolicy.Default;

    private static Quote QuotedSecondsAgo(double seconds) =>
        new("AAPL", 189.25m, 5.45m, Now.AddSeconds(-seconds), "fake");

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(59.999)]
    [InlineData(60)]
    public void Quote_up_to_sixty_seconds_old_is_fresh(double ageSeconds)
    {
        Assert.True(_policy.IsFresh(QuotedSecondsAgo(ageSeconds), Now));
    }

    [Theory]
    [InlineData(60.001)]
    [InlineData(61)]
    [InlineData(3600)]
    public void Quote_older_than_sixty_seconds_is_stale(double ageSeconds)
    {
        Assert.False(_policy.IsFresh(QuotedSecondsAgo(ageSeconds), Now));
    }

    [Fact]
    public void Small_clock_skew_into_the_future_is_tolerated()
    {
        Assert.True(_policy.IsFresh(QuotedSecondsAgo(-2), Now));
    }

    [Fact]
    public void Quote_far_in_the_future_is_not_trusted()
    {
        Assert.False(_policy.IsFresh(QuotedSecondsAgo(-10), Now));
    }

    [Fact]
    public void Age_is_measured_from_the_quote_timestamp()
    {
        Assert.Equal(TimeSpan.FromSeconds(42), _policy.AgeOf(QuotedSecondsAgo(42), Now));
    }

    [Fact]
    public void Max_age_is_configurable()
    {
        var strict = new QuoteFreshnessPolicy(TimeSpan.FromSeconds(15));

        Assert.False(strict.IsFresh(QuotedSecondsAgo(20), Now));
    }
}
