using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace OrderFlow.Infrastructure.Messaging;

/// <summary>
/// Uma conexão de vida longa por processo, aberta sob demanda. Quem chama repete a primeira conexão se ela falhar;
/// depois disso, o automatic recovery do client reconecta canais e consumidores sozinho.
/// </summary>
public sealed class RabbitMqConnection(IOptions<RabbitMqOptions> options, ILogger<RabbitMqConnection> logger)
    : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public bool IsOpen => _connection?.IsOpen ?? false;

    public async Task<IConnection> GetConnectionAsync(CancellationToken ct)
    {
        if (_connection is not null)
        {
            return _connection;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_connection is not null)
            {
                return _connection;
            }

            var settings = options.Value;
            var factory = new ConnectionFactory
            {
                HostName = settings.Host,
                Port = settings.Port,
                UserName = settings.Username,
                Password = settings.Password,
                VirtualHost = settings.VirtualHost,
                ClientProvidedName = settings.ClientName,
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true,
                NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
                RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
                ConsumerDispatchConcurrency = settings.ConsumerConcurrency,
            };

            var connection = await factory.CreateConnectionAsync(ct);
            connection.ConnectionShutdownAsync += (_, args) =>
            {
                logger.LogWarning("RabbitMQ connection lost: {reason}", args.ReplyText);
                return Task.CompletedTask;
            };
            connection.RecoverySucceededAsync += (_, _) =>
            {
                logger.LogInformation("RabbitMQ connection recovered");
                return Task.CompletedTask;
            };

            logger.LogInformation("Connected to RabbitMQ at {host}:{port}", settings.Host, settings.Port);
            _connection = connection;
            return connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            try
            {
                await _connection.CloseAsync();
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Error closing RabbitMQ connection");
            }

            await _connection.DisposeAsync();
        }

        _gate.Dispose();
    }
}
