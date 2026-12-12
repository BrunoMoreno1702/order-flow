namespace OrderFlow.Domain.Orders;

/// <summary>
/// Uma ordem nasce PENDING e muda exatamente uma vez para um estado final.
/// EXECUTED e REJECTED são terminais.
/// </summary>
public static class OrderStateMachine
{
    public static bool CanTransition(OrderStatus from, OrderStatus to) =>
        from == OrderStatus.Pending && to is OrderStatus.Executed or OrderStatus.Rejected;

    public static void EnsureCanTransition(OrderStatus from, OrderStatus to)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidOrderTransitionException(from, to);
        }
    }
}

public sealed class InvalidOrderTransitionException(OrderStatus from, OrderStatus to)
    : Exception($"Order cannot move from {from.ToCode()} to {to.ToCode()}.")
{
    public OrderStatus From { get; } = from;
    public OrderStatus To { get; } = to;
}
