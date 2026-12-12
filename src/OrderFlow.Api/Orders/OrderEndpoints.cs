using Microsoft.AspNetCore.Mvc;
using OrderFlow.Domain.Orders;
using OrderFlow.Infrastructure.Persistence;

namespace OrderFlow.Api.Orders;

public static class OrderEndpoints
{
    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/orders", (
                [FromHeader(Name = PlaceOrderHandler.IdempotencyKeyHeader)] string? idempotencyKey,
                [FromHeader(Name = PlaceOrderHandler.ClientIdHeader)] string? clientId,
                [FromBody] CreateOrderRequest? request,
                HttpContext httpContext,
                PlaceOrderHandler handler,
                CancellationToken ct) => handler.HandleAsync(idempotencyKey, clientId, request, httpContext, ct));

        app.MapGet("/orders/{id:guid}", async (Guid id, OrderRepository orders, CancellationToken ct) =>
        {
            var order = await orders.GetByPublicIdAsync(id, ct);
            return order is null ? Results.NotFound() : Results.Ok(OrderResponse.From(order));
        });

        return app;
    }

    public static IEndpointRouteBuilder MapOpsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/ops/stuck-orders", async (OrderRepository orders, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var stuck = await orders.GetStuckAsync(now - OrderRules.StuckOrderThreshold, limit: 100, ct);
            return Results.Ok(stuck.Select(o => new StuckOrderResponse(
                o.Id, o.ClientId, o.Ticker, o.Quantity, o.CreatedAt, (long)(now - o.CreatedAt).TotalSeconds)));
        });

        return app;
    }
}
