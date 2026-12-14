using Dapper;
using OrderFlow.Contracts;
using OrderFlow.IntegrationTests.Infrastructure;
using static OrderFlow.IntegrationTests.Infrastructure.TestHelpers;

namespace OrderFlow.IntegrationTests;

/// <summary>Cenários 4 e 8: mensagem duplicada tem efeito único; mensagem venenosa vai para a DLQ.</summary>
[Collection(InfrastructureCollection.Name)]
public sealed class MessageProcessingTests(InfrastructureFixture fixture)
{
    [Fact]
    public async Task Duplicate_message_has_a_single_effect()
    {
        var api = fixture.Api.CreateClient();
        var clientId = NewClientId();
        await using var worker = await WorkerHost.StartAsync();

        var orderId = await PlaceOrderAsync(api, clientId, "MSFT", 3m);
        var order = await EventuallyAsync(() => GetOrderAsync(api, orderId), o => o.GetProperty("status").GetString() == "EXECUTED");
        Assert.Equal("EXECUTED", order.GetProperty("status").GetString());

        await using var connection = await fixture.MySql.OpenConnectionAsync();
        var original = await connection.QuerySingleAsync<(Guid MessageId, string Payload)>(
            """
            SELECT message_id, payload FROM outbox
             WHERE type = 'order.created' AND JSON_UNQUOTE(JSON_EXTRACT(payload, '$.payload.orderId')) = @orderId;
            """,
            new { orderId = orderId.ToString() });

        // A mesma mensagem entregue mais duas vezes.
        await fixture.Rabbit.PublishAsync(Topology.Exchange, Topology.OrderCreatedRoutingKey, original.Payload, original.MessageId);
        await fixture.Rabbit.PublishAsync(Topology.Exchange, Topology.OrderCreatedRoutingKey, original.Payload, original.MessageId);
        await Task.Delay(TimeSpan.FromSeconds(3));

        var processed = await connection.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM processed_messages WHERE message_id = @MessageId;", new { original.MessageId });
        var version = await connection.ExecuteScalarAsync<int>(
            "SELECT version FROM orders WHERE public_id = @orderId;", new { orderId = orderId.ToString() });
        var executedEvents = await connection.ExecuteScalarAsync<long>(
            """
            SELECT COUNT(*) FROM outbox
             WHERE type = 'order.executed' AND JSON_UNQUOTE(JSON_EXTRACT(payload, '$.payload.orderId')) = @orderId;
            """,
            new { orderId = orderId.ToString() });

        Assert.Equal(1, processed);
        Assert.Equal(1, version);
        Assert.Equal(1, executedEvents);

        var portfolio = await EventuallyAsync(() => GetPortfolioAsync(api, clientId), p => PositionQuantity(p, "MSFT") is not null);
        Assert.Equal(3m, PositionQuantity(portfolio, "MSFT"));
    }

    [Fact]
    public async Task Poison_message_goes_to_the_dead_letter_queue()
    {
        await using var worker = await WorkerHost.StartAsync();
        var messageId = Guid.NewGuid();

        await fixture.Rabbit.PublishAsync(Topology.Exchange, Topology.OrderCreatedRoutingKey, "this is not json", messageId);

        var deadLettered = await fixture.Rabbit.TakeMessageAsync(Topology.DeadLetterQueue, messageId, TimeSpan.FromSeconds(20));
        Assert.Equal("this is not json", deadLettered);
    }
}
