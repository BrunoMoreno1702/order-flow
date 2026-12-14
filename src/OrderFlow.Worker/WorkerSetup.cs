using OrderFlow.Infrastructure.Messaging;
using OrderFlow.Infrastructure.Observability;
using OrderFlow.Infrastructure.Persistence;
using OrderFlow.Infrastructure.Portfolio;
using OrderFlow.Infrastructure.Quotes;

namespace OrderFlow.Worker;

public static class WorkerSetup
{
    /// <summary>"false" desliga só a projeção da carteira (cenário 11: a carteira fica atrasada e depois alcança).</summary>
    public const string ProjectorEnabledVariable = "PORTFOLIO_PROJECTOR_ENABLED";

    /// <summary>Registra tudo o que o worker roda. Os testes de integração montam o mesmo host a partir daqui.</summary>
    public static IServiceCollection AddOrderFlowWorker(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddOrderFlowMySql(
            configuration.GetConnectionString("MySql")
            ?? throw new InvalidOperationException("ConnectionStrings:MySql is not configured."));
        services.AddOrderFlowMongo(
            configuration.GetConnectionString("Mongo")
            ?? throw new InvalidOperationException("ConnectionStrings:Mongo is not configured."));
        services.AddOrderFlowRabbitMq(configuration);
        services.AddQuoteProvider(configuration);
        services.AddOrderFlowTracing(configuration, "orderflow-worker");

        services.AddHostedService<OutboxRelay>();
        services.AddHostedService<OrderProcessor>();
        if (!string.Equals(configuration[ProjectorEnabledVariable], "false", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<PortfolioProjector>();
        }

        services.AddHostedService<StuckOrderMonitor>();
        return services;
    }
}
