using Dapper;
using MySqlConnector;

namespace OrderFlow.Infrastructure.Persistence;

/// <summary>Leitura da processed_messages. A escrita acontece dentro de <see cref="OrderRepository.SaveOutcomeAsync"/>.</summary>
public sealed class InboxRepository(MySqlDataSource dataSource)
{
    public async Task<bool> IsProcessedAsync(Guid messageId, string consumer, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var exists = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM processed_messages WHERE message_id = @MessageId AND consumer = @Consumer);",
            new { MessageId = messageId.ToString(), Consumer = consumer },
            cancellationToken: ct));
        return exists == 1;
    }
}
