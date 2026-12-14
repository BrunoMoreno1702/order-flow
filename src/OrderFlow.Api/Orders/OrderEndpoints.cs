using Microsoft.AspNetCore.Mvc;
using OrderFlow.Domain.Orders;
using OrderFlow.Infrastructure.Messaging;
using OrderFlow.Infrastructure.Persistence;
using OrderFlow.Infrastructure.Portfolio;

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

        // Read model no Mongo: eventualmente consistente com o MySQL; updatedAt mostra quando foi atualizado.
        app.MapGet("/portfolio", async (
            [FromHeader(Name = PlaceOrderHandler.ClientIdHeader)] string? clientId,
            PortfolioStore portfolios,
            CancellationToken ct) =>
        {
            if (!PlaceOrderHandler.IsValidClientId(clientId))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [PlaceOrderHandler.ClientIdHeader] = [PlaceOrderHandler.ClientIdError],
                });
            }

            var portfolio = await portfolios.GetAsync(clientId!, ct);
            var positions = (portfolio?.Positions ?? [])
                .OrderBy(p => p.Ticker, StringComparer.Ordinal)
                .Select(p => new PositionResponse(p.Ticker, p.Quantity, p.TotalCostBrl))
                .ToList();
            return Results.Ok(new PortfolioResponse(clientId!, positions, portfolio?.UpdatedAt));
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

        // Devolve a DLQ para orders.processing depois de corrigida a causa. O consumidor é idempotente,
        // então reprocessar uma mensagem que já teve efeito não muda nada.
        app.MapPost("/ops/dlq/reprocess", async (DeadLetterReprocessor reprocessor, CancellationToken ct) =>
        {
            var moved = await reprocessor.ReprocessAsync(ct);
            return Results.Accepted(value: new DeadLetterReprocessResponse(moved));
        });

        return app;
    }
}
