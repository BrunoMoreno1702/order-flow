using System.Data.Common;
using System.Text.Json;
using OrderFlow.Domain.Orders;
using OrderFlow.Domain.Processing;

namespace OrderFlow.UnitTests;

public class FailureClassifierTests
{
    public static TheoryData<Exception> BusinessFailures => new()
    {
        new UnknownTickerException("XPTO"),
        new BusinessRuleException(RejectionReason.LimitExceeded, "too big"),
    };

    public static TheoryData<Exception> TransientFailures => new()
    {
        new QuoteUnavailableException("429"),
        new StaleQuoteException(TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(60)),
        new TimeoutException(),
        new HttpRequestException("connection refused"),
        new TaskCanceledException(),
        new FakeDbException(),
    };

    public static TheoryData<Exception> PoisonFailures => new()
    {
        new PoisonMessageException("bad envelope"),
        new JsonException("unexpected token"),
        new InvalidOperationException("bug"),
        new NullReferenceException(),
        new InvalidOrderTransitionException(OrderStatus.Executed, OrderStatus.Rejected),
    };

    [Theory]
    [MemberData(nameof(BusinessFailures))]
    public void Business_rules_reject_the_order(Exception exception)
    {
        Assert.Equal(FailureKind.Business, FailureClassifier.Classify(exception));
    }

    [Theory]
    [MemberData(nameof(TransientFailures))]
    public void Timeouts_throttling_and_outages_are_transient(Exception exception)
    {
        Assert.Equal(FailureKind.Transient, FailureClassifier.Classify(exception));
    }

    [Theory]
    [MemberData(nameof(PoisonFailures))]
    public void Invalid_messages_and_unexpected_errors_are_poison(Exception exception)
    {
        Assert.Equal(FailureKind.Poison, FailureClassifier.Classify(exception));
    }

    [Fact]
    public void Unknown_ticker_carries_its_rejection_reason()
    {
        Assert.Equal(RejectionReason.UnknownTicker, new UnknownTickerException("XPTO").Reason);
    }

    private sealed class FakeDbException() : DbException("connection lost");
}
