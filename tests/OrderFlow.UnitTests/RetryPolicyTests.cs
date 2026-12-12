using OrderFlow.Domain.Processing;

namespace OrderFlow.UnitTests;

public class RetryPolicyTests
{
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(3, 4)]
    public void Attempts_before_the_fourth_go_to_the_retry_queue(int attempt, int expectedNext)
    {
        var decision = RetryPolicy.Decide(attempt);

        Assert.False(decision.GiveUp);
        Assert.Equal(expectedNext, decision.NextAttempt);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(99)]
    public void Failure_on_the_fourth_attempt_gives_up(int attempt)
    {
        Assert.True(RetryPolicy.Decide(attempt).GiveUp);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Missing_or_invalid_attempt_counts_as_the_first(int attempt)
    {
        var decision = RetryPolicy.Decide(attempt);

        Assert.False(decision.GiveUp);
        Assert.Equal(2, decision.NextAttempt);
    }

    [Fact]
    public void Max_attempts_is_four()
    {
        Assert.Equal(4, RetryPolicy.MaxAttempts);
    }
}
