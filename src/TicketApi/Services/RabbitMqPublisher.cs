using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Shared.Messaging;
using Shared.Observability;

namespace TicketApi.Services;

public interface IBookingMessagePublisher
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task PublishBookingRequestedAsync(BookingRequestedMessage message, CancellationToken cancellationToken = default);
    bool IsConnected { get; }
}

public sealed class RabbitMqPublisher(
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqPublisher> logger) : IBookingMessagePublisher, IAsyncDisposable
{
    private readonly RabbitMqOptions _options = options.Value;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;

    public bool IsConnected => _connection is { IsOpen: true } && _channel is { IsOpen: true };

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);
    }

    public async Task PublishBookingRequestedAsync(BookingRequestedMessage message, CancellationToken cancellationToken = default)
    {
        await _syncLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedCoreAsync(cancellationToken);

            var payload = JsonSerializer.Serialize(message);
            var body = Encoding.UTF8.GetBytes(payload);

            var properties = new BasicProperties
            {
                Persistent = true,
                DeliveryMode = DeliveryModes.Persistent,
                ContentType = "application/json",
                MessageId = message.BookingId.ToString(),
                CorrelationId = message.CorrelationId,
                Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                Headers = new Dictionary<string, object?>
                {
                    [CorrelationIdConstants.HeaderName] = message.CorrelationId,
                    [RabbitMqTopology.RetryCountHeader] = 0
                }
            };

            await _channel!.BasicPublishAsync(
                exchange: RabbitMqTopology.MainExchange,
                routingKey: RabbitMqTopology.MainRoutingKey,
                mandatory: false,
                basicProperties: properties,
                body: body,
                cancellationToken: cancellationToken);

            logger.LogInformation(
                "Published BookingRequestedMessage for BookingId={BookingId}, EventId={EventId}, Quantity={Quantity} to {Exchange}/{RoutingKey}",
                message.BookingId, message.EventId, message.Quantity, RabbitMqTopology.MainExchange, RabbitMqTopology.MainRoutingKey);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        await _syncLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureConnectedCoreAsync(cancellationToken);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task EnsureConnectedCoreAsync(CancellationToken cancellationToken)
    {
        if (IsConnected)
        {
            return;
        }

        if (_channel is not null)
        {
            await _channel.DisposeAsync();
            _channel = null;
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }

        _connection = await RabbitMqConnectionHelper.ConnectWithRetryAsync(
            _options,
            clientProvidedName: "ticket-api-publisher",
            logger: logger,
            maxRetries: 10,
            cancellationToken: cancellationToken);

        _channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
        await RabbitMqTopology.DeclareAsync(_channel, _options.RetryDelayMs, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null)
        {
            await _channel.DisposeAsync();
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        _syncLock.Dispose();
    }
}
