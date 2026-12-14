using System.Data.Common;
using Dapper;

namespace OrderFlow.Infrastructure.Persistence;

public sealed class OutboxRecord
{
    public long Id { get; set; }
    public Guid MessageId { get; set; }
    public string Type { get; set; } = string.Empty;
    public string RoutingKey { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public string? TraceParent { get; set; }
    public int Attempts { get; set; }
}

/// <summary>
/// Consultas do outbox usadas pelo relay. Rodam dentro de uma transação controlada por quem chama,
/// porque os locks de linha do FOR UPDATE SKIP LOCKED precisam durar até o lote ser marcado.
/// </summary>
public sealed class OutboxStore
{
    public async Task<IReadOnlyList<OutboxRecord>> LockPendingBatchAsync(
        DbConnection connection, DbTransaction transaction, int batchSize, CancellationToken ct)
    {
        var rows = await connection.QueryAsync<OutboxRecord>(new CommandDefinition(
            """
            SELECT id, message_id, type, routing_key, payload, correlation_id, trace_parent, attempts
              FROM outbox
             WHERE published_at IS NULL
             ORDER BY id
             LIMIT @BatchSize
               FOR UPDATE SKIP LOCKED;
            """,
            new { BatchSize = batchSize },
            transaction,
            cancellationToken: ct));
        return rows.ToList();
    }

    public Task MarkPublishedAsync(
        DbConnection connection, DbTransaction transaction, IReadOnlyCollection<long> ids, DateTime publishedAtUtc, CancellationToken ct) =>
        connection.ExecuteAsync(new CommandDefinition(
            "UPDATE outbox SET published_at = @PublishedAt, attempts = attempts + 1 WHERE id IN @Ids;",
            new { PublishedAt = publishedAtUtc, Ids = ids },
            transaction,
            cancellationToken: ct));

    public Task RecordFailedAttemptAsync(
        DbConnection connection, DbTransaction transaction, long id, CancellationToken ct) =>
        connection.ExecuteAsync(new CommandDefinition(
            "UPDATE outbox SET attempts = attempts + 1 WHERE id = @Id;",
            new { Id = id },
            transaction,
            cancellationToken: ct));
}
