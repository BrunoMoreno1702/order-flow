using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace OrderFlow.Infrastructure.Portfolio;

public static class PortfolioSetup
{
    public const string DatabaseName = "orderflow";

    public static IServiceCollection AddOrderFlowMongo(this IServiceCollection services, string connectionString)
    {
        var settings = MongoClientSettings.FromConnectionString(connectionString);
        // Falha rápido quando o Mongo está fora, em vez de esperar os 30s padrão de seleção de servidor.
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(3);
        settings.ConnectTimeout = TimeSpan.FromSeconds(3);

        services.AddSingleton<IMongoClient>(_ => new MongoClient(settings));
        services.AddSingleton(sp => sp.GetRequiredService<IMongoClient>().GetDatabase(DatabaseName));
        services.AddSingleton<PortfolioStore>();
        return services;
    }
}
