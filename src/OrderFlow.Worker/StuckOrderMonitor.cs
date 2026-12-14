using OpenTelemetry;
using OrderFlow.Domain.Orders;
using OrderFlow.Infrastructure.Persistence;

namespace OrderFlow.Worker;

/// <summary>A cada minuto, avisa sobre ordens que estão PENDING há mais tempo que o limite.</summary>
public sealed class StuckOrderMonitor(OrderRepository orders, TimeProvider clock, ILogger<StuckOrderMonitor> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                var threshold = clock.GetUtcNow().UtcDateTime - OrderRules.StuckOrderThreshold;
                long count;
                using (SuppressInstrumentationScope.Begin())
                {
                    count = await orders.CountStuckAsync(threshold, stoppingToken);
                }

                if (count > 0)
                {
                    logger.LogWarning(
                        "{stuckOrders} orders have been PENDING for more than {thresholdMinutes} minutes; see GET /ops/stuck-orders",
                        count,
                        OrderRules.StuckOrderThreshold.TotalMinutes);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Stuck order check failed: {error}", ex.Message);
            }
        }
        while (await WaitForNextTickAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitForNextTickAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
