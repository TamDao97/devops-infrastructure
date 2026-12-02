using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace CloudMart.BuildingBlocks.Messaging;

/// <summary>
/// Lazily owns one long-lived RabbitMQ connection. Channels are cheap and are
/// created per operation so a failed publish cannot poison the connection.
/// </summary>
public sealed class RabbitMqConnection(
    RabbitMqOptions options,
    ILogger<RabbitMqConnection> logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public async Task<IConnection> GetConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (_connection?.IsOpen == true)
        {
            return _connection;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_connection?.IsOpen == true)
            {
                return _connection;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            var uri = new Uri(options.ConnectionString);
            var userInfo = uri.UserInfo.Split(':', 2);

            var factory = new ConnectionFactory
            {
                HostName = uri.Host,
                Port = uri.Port > 0 ? uri.Port : 5672,
                VirtualHost = string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/'))
                    ? "/"
                    : Uri.UnescapeDataString(uri.AbsolutePath.Trim('/')),
                UserName = userInfo.Length == 2 ? Uri.UnescapeDataString(userInfo[0]) : "guest",
                Password = userInfo.Length == 2 ? Uri.UnescapeDataString(userInfo[1]) : "guest",
                AutomaticRecoveryEnabled = true,
                NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
                ClientProvidedName = options.ClientName
            };

            if (uri.Scheme.Equals("amqps", StringComparison.OrdinalIgnoreCase))
            {
                factory.Ssl.Enabled = true;
                factory.Ssl.ServerName = uri.Host;
            }

            logger.LogInformation("Connecting to RabbitMQ at {Host}:{Port}", uri.Host, factory.Port);
            _connection = await factory.CreateConnectionAsync(cancellationToken);
            return _connection;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "RabbitMQ connection failed; caller should retry");
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IChannel> CreateChannelAsync(CancellationToken cancellationToken = default)
    {
        var connection = await GetConnectionAsync(cancellationToken);
        return await connection.CreateChannelAsync(cancellationToken: cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        _gate.Dispose();
    }
}
