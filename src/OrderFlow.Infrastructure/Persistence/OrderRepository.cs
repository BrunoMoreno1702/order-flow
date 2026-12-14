using Dapper;
using MySqlConnector;
using OrderFlow.Domain.Orders;

namespace OrderFlow.Infrastructure.Persistence;

public enum InsertOrderResult
{
    Created,
    DuplicateIdempotencyKey,
}

public enum SaveOutcomeResult
{
    Saved,

    /// <summary>A versão mudou: outra entrega já finalizou a ordem.</summary>
    VersionConflict,

    /// <summary>O message id já está na processed_messages.</summary>
    DuplicateMessage,
}

public sealed record OutboxMessage(
    Guid MessageId,
    string Type,
    string RoutingKey,
    string Payload,
    string CorrelationId,
    DateTime CreatedAt,
    string? TraceParent = null);

public sealed record StuckOrder(Guid Id, string ClientId, string Ticker, decimal Quantity, DateTime CreatedAt);

public sealed class OrderRepository(MySqlDataSource dataSource)
{
    private const string SelectColumns = """
        id, public_id, client_id, idempotency_key, request_hash, ticker, quantity, status,
        rejection_reason, price_usd, usd_brl, total_brl, quote_at, quote_source, version,
        created_at, updated_at
        """;

    /// <summary>
    /// Grava a ordem e o evento order.created na mesma transação, então um nunca existe sem o outro.
    /// Um (client_id, idempotency_key) duplicado aparece como o erro 1062 do MySQL.
    /// </summary>
    public async Task<InsertOrderResult> InsertWithOutboxAsync(Order order, OutboxMessage message, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO orders
                    (public_id, client_id, idempotency_key, request_hash, ticker, quantity, status, version, created_at, updated_at)
                VALUES
                    (@PublicId, @ClientId, @IdempotencyKey, @RequestHash, @Ticker, @Quantity, @Status, 0, @CreatedAt, @UpdatedAt);
                """,
                new
                {
                    PublicId = order.PublicId.ToString(),
                    order.ClientId,
                    order.IdempotencyKey,
                    order.RequestHash,
                    order.Ticker,
                    order.Quantity,
                    Status = order.Status.ToCode(),
                    order.CreatedAt,
                    order.UpdatedAt,
                },
                transaction,
                cancellationToken: ct));

            var id = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
                "SELECT LAST_INSERT_ID();", transaction: transaction, cancellationToken: ct));
            order.AssignId(id);

            await InsertOutboxAsync(connection, transaction, message, ct);

            await transaction.CommitAsync(ct);
            return InsertOrderResult.Created;
        }
        catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return InsertOrderResult.DuplicateIdempotencyKey;
        }
    }

    public async Task<Order?> GetByPublicIdAsync(Guid publicId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<OrderRow>(new CommandDefinition(
            $"SELECT {SelectColumns} FROM orders WHERE public_id = @PublicId;",
            new { PublicId = publicId.ToString() },
            cancellationToken: ct));
        return row?.ToDomain();
    }

    public async Task<Order?> GetByIdempotencyKeyAsync(string clientId, string idempotencyKey, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<OrderRow>(new CommandDefinition(
            $"SELECT {SelectColumns} FROM orders WHERE client_id = @ClientId AND idempotency_key = @IdempotencyKey;",
            new { ClientId = clientId, IdempotencyKey = idempotencyKey },
            cancellationToken: ct));
        return row?.ToDomain();
    }

    /// <summary>
    /// Persiste o estado final, registra a mensagem como processada e grava o evento seguinte no outbox
    /// (order.executed, quando houver), tudo na mesma transação.
    /// O UPDATE só é aplicado se a versão ainda for a que foi lida (concorrência otimista).
    /// </summary>
    public async Task<SaveOutcomeResult> SaveOutcomeAsync(
        Order order,
        int expectedVersion,
        Guid messageId,
        string consumer,
        DateTime processedAtUtc,
        OutboxMessage? followUp,
        CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        var affected = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE orders
               SET status = @Status,
                   rejection_reason = @RejectionReason,
                   price_usd = @PriceUsd,
                   usd_brl = @UsdBrl,
                   total_brl = @TotalBrl,
                   quote_at = @QuoteAt,
                   quote_source = @QuoteSource,
                   version = version + 1,
                   updated_at = @UpdatedAt
             WHERE id = @Id AND version = @ExpectedVersion;
            """,
            new
            {
                Status = order.Status.ToCode(),
                RejectionReason = order.RejectionReason?.ToCode(),
                order.PriceUsd,
                order.UsdBrl,
                order.TotalBrl,
                order.QuoteAt,
                order.QuoteSource,
                order.UpdatedAt,
                order.Id,
                ExpectedVersion = expectedVersion,
            },
            transaction,
            cancellationToken: ct));

        if (affected == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return SaveOutcomeResult.VersionConflict;
        }

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO processed_messages (message_id, consumer, processed_at) VALUES (@MessageId, @Consumer, @ProcessedAt);",
                new { MessageId = messageId.ToString(), Consumer = consumer, ProcessedAt = processedAtUtc },
                transaction,
                cancellationToken: ct));
        }
        catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return SaveOutcomeResult.DuplicateMessage;
        }

        if (followUp is not null)
        {
            await InsertOutboxAsync(connection, transaction, followUp, ct);
        }

        await transaction.CommitAsync(ct);
        return SaveOutcomeResult.Saved;
    }

    private static Task InsertOutboxAsync(
        MySqlConnection connection, MySqlTransaction transaction, OutboxMessage message, CancellationToken ct) =>
        connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO outbox (message_id, type, routing_key, payload, correlation_id, trace_parent, created_at, attempts)
            VALUES (@MessageId, @Type, @RoutingKey, @Payload, @CorrelationId, @TraceParent, @CreatedAt, 0);
            """,
            new
            {
                MessageId = message.MessageId.ToString(),
                message.Type,
                message.RoutingKey,
                message.Payload,
                message.CorrelationId,
                message.TraceParent,
                message.CreatedAt,
            },
            transaction,
            cancellationToken: ct));

    public async Task<IReadOnlyList<StuckOrder>> GetStuckAsync(DateTime createdBeforeUtc, int limit, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var rows = await connection.QueryAsync<OrderRow>(new CommandDefinition(
            $"""
            SELECT {SelectColumns}
              FROM orders
             WHERE status = 'PENDING' AND created_at < @CreatedBefore
             ORDER BY created_at
             LIMIT @Limit;
            """,
            new { CreatedBefore = createdBeforeUtc, Limit = limit },
            cancellationToken: ct));

        return rows
            .Select(r => r.ToDomain())
            .Select(o => new StuckOrder(o.PublicId, o.ClientId, o.Ticker, o.Quantity, o.CreatedAt))
            .ToList();
    }

    public async Task<long> CountStuckAsync(DateTime createdBeforeUtc, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM orders WHERE status = 'PENDING' AND created_at < @CreatedBefore;",
            new { CreatedBefore = createdBeforeUtc },
            cancellationToken: ct));
    }
}
