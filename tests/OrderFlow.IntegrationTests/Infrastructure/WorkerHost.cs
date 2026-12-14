using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OrderFlow.Worker;

namespace OrderFlow.IntegrationTests.Infrastructure;

/// <summary>O worker real (mesmo AddOrderFlowWorker da produção), ligado e desligado por teste.</summary>
public sealed class WorkerHost : IAsyncDisposable
{
    private readonly IHost _host;

    private WorkerHost(IHost host) => _host = host;

    public IServiceProvider Services => _host.Services;

    /// <summary>Monta o host sem iniciar os serviços: útil para rodar só uma peça (o relay, por exemplo).</summary>
    public static WorkerHost Build()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddOrderFlowWorker(builder.Configuration);
        return new WorkerHost(builder.Build());
    }

    public static async Task<WorkerHost> StartAsync()
    {
        var worker = Build();
        await worker._host.StartAsync();
        return worker;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _host.StopAsync(TimeSpan.FromSeconds(10));
        }
        catch (InvalidOperationException)
        {
            // Nunca foi iniciado.
        }

        _host.Dispose();
    }
}
