using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using OrderFlow.IntegrationTests.Infrastructure;
using static OrderFlow.IntegrationTests.Infrastructure.TestHelpers;

namespace OrderFlow.IntegrationTests;

/// <summary>Cenários 1 e 2: o caminho do erro 1062 no MySQL real.</summary>
[Collection(InfrastructureCollection.Name)]
public sealed class IdempotencyTests(InfrastructureFixture fixture)
{
    [Fact]
    public async Task Same_key_and_payload_replays_the_original_response_and_creates_one_row()
    {
        var api = fixture.Api.CreateClient();
        var clientId = NewClientId();

        using var first = await api.SendAsync(PostOrder(clientId, "key-1", "AAPL", 2.5m));
        using var second = await api.SendAsync(PostOrder(clientId, "key-1", "AAPL", 2.5m));

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal("true", second.Headers.GetValues("Idempotent-Replayed").Single());

        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(firstBody.GetProperty("id").GetGuid(), secondBody.GetProperty("id").GetGuid());
        Assert.Equal(first.Headers.Location, second.Headers.Location);

        await using var connection = await fixture.MySql.OpenConnectionAsync();
        var rows = await connection.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM orders WHERE client_id = @clientId AND idempotency_key = 'key-1';", new { clientId });
        Assert.Equal(1, rows);
    }

    [Fact]
    public async Task Same_key_with_a_different_payload_is_a_conflict()
    {
        var api = fixture.Api.CreateClient();
        var clientId = NewClientId();

        using var first = await api.SendAsync(PostOrder(clientId, "key-2", "AAPL", 1m));
        using var conflict = await api.SendAsync(PostOrder(clientId, "key-2", "MSFT", 1m));

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("application/problem+json", conflict.Content.Headers.ContentType?.MediaType);
    }
}
