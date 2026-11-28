using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Shared.Messaging;

public static class RabbitMqConnectionHelper
{
    public static ConnectionFactory CreateFactory(RabbitMqOptions options, string clientProvidedName)
    {
        return new ConnectionFactory
        {
            HostName = options.HostName,
            Port = options.Port,
            UserName = options.UserName,
            Password = options.Password,
            VirtualHost = options.VirtualHost,
            ClientProvidedName = clientProvidedName,
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5)
        };
    }

    public static async Task<IConnection> ConnectWithRetryAsync(
        RabbitMqOptions options,
        string clientProvidedName,
        ILogger logger,
        int maxRetries = 15,
        CancellationToken cancellationToken = default)
    {
        var factory = CreateFactory(options, clientProvidedName);

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                logger.LogInformation(
                    "Connecting to RabbitMQ at {Host}:{Port} as {ClientName} (attempt {Attempt}/{MaxRetries})...",
                    options.HostName, options.Port, clientProvidedName, attempt, maxRetries);

                var connection = await factory.CreateConnectionAsync(cancellationToken);
                logger.LogInformation("Connected to RabbitMQ successfully ({ClientName}).", clientProvidedName);
                return connection;
            }
            catch (Exception ex) when (attempt < maxRetries)
            {
                var delaySeconds = Math.Min(2 * attempt, 10);
                logger.LogWarning(
                    ex,
                    "RabbitMQ not ready (attempt {Attempt}/{MaxRetries}). Retrying in {Delay}s...",
                    attempt, maxRetries, delaySeconds);
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
            }
        }

        return await factory.CreateConnectionAsync(cancellationToken);
    }
}
