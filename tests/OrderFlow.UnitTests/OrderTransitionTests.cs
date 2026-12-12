using OrderFlow.Domain.Orders;
using OrderFlow.Domain.Quotes;

namespace OrderFlow.UnitTests;

public class OrderTransitionTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);
    private static readonly Quote AnyQuote = new("AAPL", 189.25m, 5.45m, Now, "fake");

    private static Order NewOrder() =>
        Order.CreateNew(Guid.NewGuid(), "client-1", "key-1", new string('a', 64), "AAPL", 2.5m, Now);

    [Theory]
    [InlineData(OrderStatus.Pending, OrderStatus.Executed, true)]
    [InlineData(OrderStatus.Pending, OrderStatus.Rejected, true)]
    [InlineData(OrderStatus.Pending, OrderStatus.Pending, false)]
    [InlineData(OrderStatus.Executed, OrderStatus.Rejected, false)]
    [InlineData(OrderStatus.Executed, OrderStatus.Pending, false)]
    [InlineData(OrderStatus.Executed, OrderStatus.Executed, false)]
    [InlineData(OrderStatus.Rejected, OrderStatus.Executed, false)]
    [InlineData(OrderStatus.Rejected, OrderStatus.Pending, false)]
    [InlineData(OrderStatus.Rejected, OrderStatus.Rejected, false)]
    public void Only_pending_moves_and_only_to_a_final_state(OrderStatus from, OrderStatus to, bool allowed)
    {
        Assert.Equal(allowed, OrderStateMachine.CanTransition(from, to));
    }

    [Fact]
    public void New_order_is_pending_without_quote()
    {
        var order = NewOrder();

        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Null(order.PriceUsd);
        Assert.Null(order.RejectionReason);
        Assert.Equal(0, order.Version);
    }

    [Fact]
    public void Execute_records_quote_and_total()
    {
        var order = NewOrder();
        var later = Now.AddSeconds(3);

        order.Execute(AnyQuote, 2578.53m, later);

        Assert.Equal(OrderStatus.Executed, order.Status);
        Assert.Equal(189.25m, order.PriceUsd);
        Assert.Equal(5.45m, order.UsdBrl);
        Assert.Equal(2578.53m, order.TotalBrl);
        Assert.Equal("fake", order.QuoteSource);
        Assert.Equal(later, order.UpdatedAt);
        Assert.Null(order.RejectionReason);
    }

    [Fact]
    public void Reject_without_quote_keeps_quote_fields_empty()
    {
        var order = NewOrder();

        order.Reject(RejectionReason.QuoteUnavailable, Now);

        Assert.Equal(OrderStatus.Rejected, order.Status);
        Assert.Equal(RejectionReason.QuoteUnavailable, order.RejectionReason);
        Assert.Null(order.PriceUsd);
        Assert.Null(order.TotalBrl);
    }

    [Fact]
    public void Reject_for_limit_keeps_the_quote_that_justified_it()
    {
        var order = NewOrder();

        order.Reject(RejectionReason.LimitExceeded, Now, AnyQuote, 60_000m);

        Assert.Equal(RejectionReason.LimitExceeded, order.RejectionReason);
        Assert.Equal(60_000m, order.TotalBrl);
    }

    [Fact]
    public void Executed_order_cannot_be_rejected()
    {
        var order = NewOrder();
        order.Execute(AnyQuote, 2578.53m, Now);

        var ex = Assert.Throws<InvalidOrderTransitionException>(() => order.Reject(RejectionReason.QuoteUnavailable, Now));
        Assert.Equal(OrderStatus.Executed, ex.From);
    }

    [Fact]
    public void Rejected_order_cannot_be_executed()
    {
        var order = NewOrder();
        order.Reject(RejectionReason.UnknownTicker, Now);

        Assert.Throws<InvalidOrderTransitionException>(() => order.Execute(AnyQuote, 1m, Now));
    }

    [Theory]
    [InlineData(OrderStatus.Pending, "PENDING")]
    [InlineData(OrderStatus.Executed, "EXECUTED")]
    [InlineData(OrderStatus.Rejected, "REJECTED")]
    public void Status_codes_round_trip(OrderStatus status, string code)
    {
        Assert.Equal(code, status.ToCode());
        Assert.Equal(status, OrderCodes.ParseStatus(code));
    }
}
