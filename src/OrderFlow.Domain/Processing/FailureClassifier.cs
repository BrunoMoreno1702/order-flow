using System.Data.Common;
using System.Text.Json;

namespace OrderFlow.Domain.Processing;

public enum FailureKind
{
    /// <summary>Rejeita a ordem e faz ack da mensagem.</summary>
    Business,

    /// <summary>Tenta de novo mais tarde (retry no processo, depois a fila de retry).</summary>
    Transient,

    /// <summary>Manda a mensagem para a dead-letter queue. A ordem continua PENDING.</summary>
    Poison,
}

public static class FailureClassifier
{
    public static FailureKind Classify(Exception exception) => exception switch
    {
        BusinessRuleException => FailureKind.Business,

        TransientFailureException => FailureKind.Transient,
        TimeoutException => FailureKind.Transient,
        HttpRequestException => FailureKind.Transient,
        OperationCanceledException => FailureKind.Transient,
        DbException => FailureKind.Transient,

        PoisonMessageException => FailureKind.Poison,
        JsonException => FailureKind.Poison,

        // O que não foi previsto é tratado como venenoso: repetir um bug não o corrige,
        // e estacionar a mensagem na DLQ a mantém disponível para investigação.
        _ => FailureKind.Poison,
    };
}
