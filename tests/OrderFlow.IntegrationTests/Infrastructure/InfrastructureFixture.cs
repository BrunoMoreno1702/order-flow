using Dapper;
using Microsoft.AspNetCore.Mvc.Testing;
using MySqlConnector;
using Testcontainers.MongoDb;
using Testcontainers.MySql;
using Testcontainers.RabbitMq;

namespace OrderFlow.IntegrationTests.Infrastructure;

/// <summary>
/// Sobe MySQL (com o schema real), RabbitMQ e Mongo uma vez para a suíte inteira.
/// A configuração vai por variáveis de ambiente, que a API e o worker leem igual em produção.
/// </summary>
public sealed class InfrastructureFixture : IAsyncLifetime
{
    private readonly MySqlContainer _mySql = new MySqlBuilder("mysql:8.4")
        .WithDatabase("orderflow")
        .WithUsername("orderflow")
        .WithPassword("orderflow")
        .WithResourceMapping(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "db", "001_schema.sql")), DotNet.Testcontainers.Builders.FilePath.Of("/docker-entrypoint-initdb.d/001_schema.sql"))
        .Build();

    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:3.13-management")
        .WithUsername("orderflow")
        .WithPassword("orderflow")
        .Build();

    private readonly MongoDbContainer _mongo = new MongoDbBuilder("mongo:7.0").Build();

    private WebApplicationFactory<Program>? _api;

    public string MySqlConnectionString { get; private set; } = string.Empty;
    public string MongoConnectionString { get; private set; } = string.Empty;
    public string RabbitHost => _rabbit.Hostname;
    public int RabbitPort => _rabbit.GetMappedPublicPort(5672);
    public MySqlDataSource MySql { get; private set; } = null!;
    public RabbitTestClient Rabbit { get; private set; } = null!;

    /// <summary>A API real, em memória, apontando para os containers.</summary>
    public WebApplicationFactory<Program> Api => _api ??= new WebApplicationFactory<Program>();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_mySql.StartAsync(), _rabbit.StartAsync(), _mongo.StartAsync());

        MySqlConnectionString = _mySql.GetConnectionString() + ";Connection Timeout=5;Default Command Timeout=15";
        MongoConnectionString = _mongo.GetConnectionString();
        MySql = new MySqlDataSource(MySqlConnectionString);
        await WaitForSchemaAsync();

        var settings = new Dictionary<string, string>
        {
            ["ConnectionStrings__MySql"] = MySqlConnectionString,
            ["ConnectionStrings__Mongo"] = MongoConnectionString,
            ["RabbitMq__Host"] = RabbitHost,
            ["RabbitMq__Port"] = RabbitPort.ToString(),
            ["RabbitMq__Username"] = "orderflow",
            ["RabbitMq__Password"] = "orderflow",
            ["QUOTE_FAILURE_MODE"] = "none",
            ["FAKE_LATENCY_MS"] = "0",
        };
        foreach (var (key, value) in settings)
        {
            Environment.SetEnvironmentVariable(key, value);
        }

        Rabbit = await RabbitTestClient.ConnectAsync(RabbitHost, RabbitPort);
    }

    public async Task DisposeAsync()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }

        await Rabbit.DisposeAsync();
        await MySql.DisposeAsync();
        await Task.WhenAll(_mySql.DisposeAsync().AsTask(), _rabbit.DisposeAsync().AsTask(), _mongo.DisposeAsync().AsTask());
    }

    /// <summary>O entrypoint do MySQL roda o init em um servidor temporário só com socket; espera o schema pela rede.</summary>
    private async Task WaitForSchemaAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (true)
        {
            try
            {
                await using var connection = await MySql.OpenConnectionAsync();
                var tables = await connection.ExecuteScalarAsync<long>(
                    "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'orderflow' AND table_name = 'processed_messages';");
                if (tables == 1)
                {
                    return;
                }
            }
            catch (MySqlException) when (DateTime.UtcNow < deadline)
            {
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("MySQL schema was not created in time.");
            }

            await Task.Delay(500);
        }
    }
}

[CollectionDefinition(Name)]
public sealed class InfrastructureCollection : ICollectionFixture<InfrastructureFixture>
{
    public const string Name = "infrastructure";
}
