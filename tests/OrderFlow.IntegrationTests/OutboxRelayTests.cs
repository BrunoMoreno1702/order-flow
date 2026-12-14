using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using OrderFlow.Contracts;
using OrderFlow.Infrastructure.Messaging;
using OrderFlow.Infrastructure.Persistence;
using OrderFlow.IntegrationTests.Infrastructure;
using OrderFlow.Worker;
using static OrderFlow.IntegrationTests.Infrastructure.TestHelpers;

namespace OrderFlow.IntegrationTests;

/// <summary>Cenário 3: com o relay desligado o evento fica no outbox; ligado, ele é publicado.</summary>
[Collection(InfrastructureCollection.Name)]
public sealed class OutboxRelayTests(InfrastructureFixture fixture)
{
    [Fact]
    public async Task Event_waits_in_the_outbox_until_the_relay_publishes_it()
    {
        var api = fixture.Api.CreateClient();
        var orderId = await PlaceOrderAsync(api, NewClientId(), "AAPL", 1m);

        await using var connection = await fixture.MySql.OpenConnectionAsync();
        var row = await connection.QuerySingleAsync<(Guid MessageId, DateTime? PublishedAt)>(
            """
            SELECT message_id, published_at FROM outbox
             WHERE type = 'order.created' AND JSON_UNQUOTE(JSON_EXTRACT(payload, '$.payload.orderId')) = @orderId;
            """,
            new { orderId = orderId.ToString() });
        Assert.Null(row.PublishedAt);

        // Só o relay, sem o consumidor: a mensagem tem de aparecer na fila orders.processing.
        await using var worker = WorkerHost.Build();
        var relay = new OutboxRelay(
            worker.Services.GetRequiredService<MySqlDataSource>(),
            worker.Services.GetRequiredService<OutboxStore>(),
            worker.Services.GetRequiredService<RabbitMqPublisher>(),
            TimeProvider.System,
            NullLogger<OutboxRelay>.Instance);
        await relay.StartAsync(CancellationToken.None);
        try
        {
            var message = await fixture.Rabbit.TakeMessageAsync(Topology.ProcessingQueue, row.MessageId, TimeSpan.FromSeconds(20));
            Assert.NotNull(message);
            Assert.Contains(orderId.ToString(), message);

            // O relay marca published_at depois do confirm e do commit do lote, então a marca pode chegar
            // um pouco depois da mensagem.
            var publishedAt = await EventuallyAsync(
                () => connection.ExecuteScalarAsync<DateTime?>(
                    "SELECT published_at FROM outbox WHERE message_id = @MessageId;", new { row.MessageId }),
                value => value is not null,
                TimeSpan.FromSeconds(10));
            Assert.NotNull(publishedAt);
        }
        finally
        {
            await relay.StopAsync(CancellationToken.None);
        }
    }
}
