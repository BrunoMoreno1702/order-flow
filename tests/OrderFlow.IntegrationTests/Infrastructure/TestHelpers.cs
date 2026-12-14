using System.Net.Http.Json;
using System.Text.Json;

namespace OrderFlow.IntegrationTests.Infrastructure;

public static class TestHelpers
{
    public static string NewClientId() => "it-" + Guid.NewGuid().ToString("N")[..20];

    public static HttpRequestMessage PostOrder(string clientId, string idempotencyKey, string ticker, decimal quantity) =>
        new(HttpMethod.Post, "/orders")
        {
            Headers = { { "Idempotency-Key", idempotencyKey }, { "X-Client-Id", clientId } },
            Content = JsonContent.Create(new { ticker, quantity }),
        };

    public static async Task<Guid> PlaceOrderAsync(HttpClient api, string clientId, string ticker, decimal quantity)
    {
        using var response = await api.SendAsync(PostOrder(clientId, Guid.NewGuid().ToString("N"), ticker, quantity));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("id").GetGuid();
    }

    /// <summary>Repete a leitura até a condição valer ou o prazo acabar; devolve o último valor lido.</summary>
    public static async Task<T> EventuallyAsync<T>(Func<Task<T>> read, Func<T, bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            var value = await read();
            if (condition(value) || DateTime.UtcNow >= deadline)
            {
                return value;
            }

            await Task.Delay(250);
        }
    }

    public static async Task<JsonElement> GetOrderAsync(HttpClient api, Guid orderId) =>
        await api.GetFromJsonAsync<JsonElement>($"/orders/{orderId}");

    public static async Task<JsonElement> GetPortfolioAsync(HttpClient api, string clientId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/portfolio") { Headers = { { "X-Client-Id", clientId } } };
        using var response = await api.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    public static decimal? PositionQuantity(JsonElement portfolio, string ticker) =>
        portfolio.GetProperty("positions").EnumerateArray()
            .Where(p => p.GetProperty("ticker").GetString() == ticker)
            .Select(p => (decimal?)p.GetProperty("quantity").GetDecimal())
            .FirstOrDefault();
}
