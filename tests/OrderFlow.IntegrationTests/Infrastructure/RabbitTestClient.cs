using System.Text;
using OrderFlow.Infrastructure.Messaging;
using RabbitMQ.Client;

namespace OrderFlow.IntegrationTests.Infrastructure;

/// <summary>Acesso direto ao broker para os testes: publicar mensagens e procurar uma mensagem numa fila.</summary>
public sealed class RabbitTestClient : IAsyncDisposable
{
    private readonly IConnection _connection;

    private RabbitTestClient(IConnection connection) => _connection = connection;

    public static async Task<RabbitTestClient> ConnectAsync(string host, int port)
    {
        var factory = new ConnectionFactory { HostName = host, Port = port, UserName = "orderflow", Password = "orderflow" };
        var connection = await factory.CreateConnectionAsync();

        // A topologia real, declarada antes de qualquer teste: um teste pode procurar numa fila
        // antes de a API ou o worker abrirem um canal (e declararem as filas).
        await using (var channel = await connection.CreateChannelAsync())
        {
            await RabbitMqTopology.DeclareAsync(channel, CancellationToken.None);
        }

        return new RabbitTestClient(connection);
    }

    public async Task PublishAsync(string exchange, string routingKey, string body, Guid messageId)
    {
        await using var channel = await _connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true));
        var properties = new BasicProperties
        {
            Persistent = true,
            MessageId = messageId.ToString(),
            Headers = new Dictionary<string, object?> { ["message_id"] = messageId.ToString() },
        };
        await channel.BasicPublishAsync(exchange, routingKey, mandatory: true, properties, Encoding.UTF8.GetBytes(body));
    }

    /// <summary>
    /// Procura na fila a mensagem com o message id dado, até o prazo. A mensagem encontrada é removida (ack);
    /// as outras voltam para a fila (nack com requeue) depois de cada varredura.
    /// </summary>
    public async Task<string?> TakeMessageAsync(string queue, Guid messageId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        await using var channel = await _connection.CreateChannelAsync();

        while (DateTime.UtcNow < deadline)
        {
            var seen = new List<ulong>();
            string? found = null;
            try
            {
                while (await channel.BasicGetAsync(queue, autoAck: false) is { } result)
                {
                    if (result.BasicProperties.MessageId == messageId.ToString())
                    {
                        await channel.BasicAckAsync(result.DeliveryTag, multiple: false);
                        found = Encoding.UTF8.GetString(result.Body.Span);
                        break;
                    }

                    seen.Add(result.DeliveryTag);
                }
            }
            finally
            {
                foreach (var tag in seen)
                {
                    await channel.BasicNackAsync(tag, multiple: false, requeue: true);
                }
            }

            if (found is not null)
            {
                return found;
            }

            await Task.Delay(300);
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.CloseAsync();
        await _connection.DisposeAsync();
    }
}
