using Dapper;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace OrderFlow.Infrastructure.Persistence;

public static class PersistenceSetup
{
    public static IServiceCollection AddOrderFlowMySql(this IServiceCollection services, string connectionString)
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;

        services.AddSingleton(_ => new MySqlDataSource(connectionString));
        services.AddSingleton<OrderRepository>();
        services.AddSingleton<InboxRepository>();
        services.AddSingleton<OutboxStore>();
        return services;
    }
}
