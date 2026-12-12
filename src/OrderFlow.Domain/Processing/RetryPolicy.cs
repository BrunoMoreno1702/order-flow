namespace OrderFlow.Domain.Processing;

public readonly record struct RetryDecision(bool GiveUp, int NextAttempt)
{
    public static RetryDecision RetryWith(int nextAttempt) => new(false, nextAttempt);
    public static RetryDecision Stop() => new(true, 0);
}

/// <summary>
/// Decide o que acontece depois de uma falha transitória em uma tentativa de entrega.
/// As tentativas começam em 1. As tentativas 1 a 3 vão para a fila de retry; uma falha na 4ª desiste
/// e a ordem vira REJECTED com QUOTE_UNAVAILABLE.
/// </summary>
public static class RetryPolicy
{
    public const int MaxAttempts = 4;

    public static RetryDecision Decide(int attempt)
    {
        var current = Math.Max(1, attempt);
        return current >= MaxAttempts
            ? RetryDecision.Stop()
            : RetryDecision.RetryWith(current + 1);
    }
}
