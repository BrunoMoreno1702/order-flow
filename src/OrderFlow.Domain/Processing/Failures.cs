using OrderFlow.Domain.Orders;

namespace OrderFlow.Domain.Processing;

/// <summary>Uma regra de negócio recusou a ordem. Ela vira REJECTED e a mensagem recebe ack.</summary>
public class BusinessRuleException(RejectionReason reason, string message) : Exception(message)
{
    public RejectionReason Reason { get; } = reason;
}

public sealed class UnknownTickerException(string ticker)
    : BusinessRuleException(RejectionReason.UnknownTicker, $"Ticker '{ticker}' is unknown to the quote provider.")
{
    public string Ticker { get; } = ticker;
}

/// <summary>Falha que pode dar certo se tentada de novo mais tarde.</summary>
public class TransientFailureException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public sealed class QuoteUnavailableException(string message, Exception? innerException = null)
    : TransientFailureException(message, innerException);

public sealed class StaleQuoteException(TimeSpan age, TimeSpan maxAge)
    : TransientFailureException($"Quote is {age.TotalMilliseconds:F0} ms old; the maximum is {maxAge.TotalMilliseconds:F0} ms.")
{
    public TimeSpan Age { get; } = age;
}

/// <summary>Mensagem que nunca será processada com sucesso, por mais que seja reenviada.</summary>
public sealed class PoisonMessageException(string message, Exception? innerException = null)
    : Exception(message, innerException);
