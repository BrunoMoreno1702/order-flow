using System.Text;
using MySqlConnector;
using OpenTelemetry;
using OrderFlow.Contracts;
using OrderFlow.Infrastructure.Messaging;
using OrderFlow.Infrastructure.Observability;
using OrderFlow.Infrastructure.Persistence;
using Serilog.Context;

namespace OrderFlow.Worker;

/// <summary>
/// Move os eventos da tabela outbox para o RabbitMQ.
/// As linhas são travadas com FOR UPDATE SKIP LOCKED, então vários relays nunca publicam a mesma linha ao mesmo tempo.
/// Uma linha só é marcada como publicada depois do confirm do broker. Se o processo morrer entre o confirm
/// e o commit, a linha é publicada de novo: a entrega é pelo menos uma vez, e o consumidor é idempotente.
/// Cada publicação abre um span filho do traceparent gravado na linha, então o trace da API continua na fila.
/// </summary>
public sealed class OutboxRelay(
    MySqlDataSource dataSource,
    OutboxStore outbox,
    RabbitMqPublisher publisher,
    TimeProvider clock,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    public const int BatchSize = 50;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Outbox relay started (batch size {batchSize})", BatchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // O polling roda a cada segundo; sem a supressão, cada consulta viraria um trace solto no dashboard.
                // Só o span de publicação (dentro do lote) é liberado.
                int published;
                using (SuppressInstrumentationScope.Begin())
                {
                    published = await RelayBatchAsync(stoppingToken);
                }

                if (published < BatchSize)
                {
                    await Task.Delay(PollInterval, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "Outbox relay cycle failed, retrying in {retryInSeconds}s: {error}",
                    FailureBackoff.TotalSeconds,
                    ex.Message);
                await DelayIgnoringCancellation(FailureBackoff, stoppingToken);
            }
        }
    }

    private async Task<int> RelayBatchAsync(CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        var batch = await outbox.LockPendingBatchAsync(connection, transaction, BatchSize, ct);
        if (batch.Count == 0)
        {
            await transaction.CommitAsync(ct);
            return 0;
        }

        var publishedIds = new List<long>(batch.Count);
        Exception? failure = null;

        foreach (var record in batch)
        {
            using var _ = LogContext.PushProperty(SerilogSetup.CorrelationIdProperty, record.CorrelationId);
            using var traced = SuppressInstrumentationScope.Begin(false);
            using var activity = OrderFlowTelemetry.StartPublish(Topology.Exchange, record.RoutingKey, record.MessageId, record.TraceParent);
            try
            {
                await publisher.PublishAsync(
                    Topology.Exchange,
                    record.RoutingKey,
                    Encoding.UTF8.GetBytes(record.Payload),
                    new OutgoingMessage(record.MessageId, record.CorrelationId, record.Type, Attempt: 1),
                    ct);
                publishedIds.Add(record.Id);
                logger.LogInformation(
                    "Outbox message {messageId} published to {exchange}/{routingKey}",
                    record.MessageId,
                    Topology.Exchange,
                    record.RoutingKey);
            }
            catch (MessagingUnavailableException ex)
            {
                activity.RecordFailure(ex);
                // Mantém a ordem: para na primeira falha, e o resto do lote espera o próximo ciclo.
                await outbox.RecordFailedAttemptAsync(connection, transaction, record.Id, ct);
                failure = ex;
                break;
            }
        }

        if (publishedIds.Count > 0)
        {
            await outbox.MarkPublishedAsync(connection, transaction, publishedIds, clock.GetUtcNow().UtcDateTime, ct);
        }

        await transaction.CommitAsync(ct);

        if (failure is not null)
        {
            throw failure;
        }

        return publishedIds.Count;
    }

    private static async Task DelayIgnoringCancellation(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
