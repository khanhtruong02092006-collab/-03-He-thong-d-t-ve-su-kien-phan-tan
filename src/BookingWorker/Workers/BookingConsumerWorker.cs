using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Shared.Data;
using Shared.Domain;
using Shared.Messaging;
using Shared.Observability;

namespace BookingWorker.Workers;

public sealed class BookingConsumerWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqOptions> rabbitOptions,
    ILogger<BookingConsumerWorker> logger) : BackgroundService
{
    private readonly RabbitMqOptions _options = rabbitOptions.Value;
    private IConnection? _connection;
    private IChannel? _channel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("BookingWorker starting up...");

        // 1. Ensure PostgreSQL is reachable and migrated
        using (var scope = scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            await DbInitializer.InitializeAsync(db, logger, seedData: false, cancellationToken: stoppingToken);
        }

        // 2. Connect to RabbitMQ with retry
        _connection = await RabbitMqConnectionHelper.ConnectWithRetryAsync(
            _options,
            clientProvidedName: "booking-worker-consumer",
            logger: logger,
            maxRetries: 20,
            cancellationToken: stoppingToken);

        _channel = await _connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await RabbitMqTopology.DeclareAsync(_channel, _options.RetryDelayMs, stoppingToken);

        // Fair dispatch: process 1 message at a time per worker instance
        await _channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += async (_, ea) => await HandleMessageAsync(ea, stoppingToken);

        await _channel.BasicConsumeAsync(
            queue: RabbitMqTopology.MainQueue,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation(
            "BookingWorker is now listening on queue '{Queue}' (MaxRetries={MaxRetries}, RetryDelayMs={RetryDelayMs}ms).",
            RabbitMqTopology.MainQueue, _options.MaxRetries, _options.RetryDelayMs);

        // Keep running until shutdown signal
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("BookingWorker stopping...");
        }
    }

    private async Task HandleMessageAsync(BasicDeliverEventArgs ea, CancellationToken stoppingToken)
    {
        var correlationId = ExtractCorrelationId(ea.BasicProperties);
        var retryCount = ExtractRetryCount(ea.BasicProperties);
        var rawBody = Encoding.UTF8.GetString(ea.Body.ToArray());

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            [CorrelationIdConstants.ScopeKey] = correlationId
        });

        logger.LogInformation(
            "Received message DeliveryTag={DeliveryTag}, RetryCount={RetryCount}",
            ea.DeliveryTag, retryCount);

        BookingRequestedMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<BookingRequestedMessage>(rawBody);
            if (message is null || message.BookingId == Guid.Empty)
            {
                throw new JsonException("Message payload is null or missing BookingId.");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Permanent deserialization error. Moving message directly to DLQ.");
            await PublishToDlqAsync(ea.Body.ToArray(), correlationId, retryCount, $"DeserializationError: {ex.Message}", stoppingToken);
            await _channel!.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
            return;
        }

        try
        {
            await ProcessBookingAsync(message, stoppingToken);
            await _channel!.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Error processing BookingId={BookingId} (attempt {Attempt}/{MaxRetries}).",
                message.BookingId, retryCount + 1, _options.MaxRetries + 1);

            if (retryCount < _options.MaxRetries)
            {
                var nextRetry = retryCount + 1;
                logger.LogWarning(
                    "Scheduling retry {NextRetry}/{MaxRetries} for BookingId={BookingId} via '{RetryQueue}' (delay {Delay}ms).",
                    nextRetry, _options.MaxRetries, message.BookingId, RabbitMqTopology.RetryQueue, _options.RetryDelayMs);

                await PublishToRetryAsync(ea.Body.ToArray(), correlationId, nextRetry, stoppingToken);
            }
            else
            {
                logger.LogError(
                    "Max retries ({MaxRetries}) exceeded for BookingId={BookingId}. Routing message to DLQ '{Dlq}'.",
                    _options.MaxRetries, message.BookingId, RabbitMqTopology.DeadLetterQueue);

                await PublishToDlqAsync(ea.Body.ToArray(), correlationId, retryCount, ex.Message, stoppingToken);
            }

            await _channel!.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
        }
    }

    private async Task ProcessBookingAsync(BookingRequestedMessage message, CancellationToken ct)
    {
        using var diScope = scopeFactory.CreateScope();
        var db = diScope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // 1. Lock the Booking row (FOR UPDATE) to guarantee Idempotency across concurrent deliveries
        var booking = await db.Bookings
            .FromSqlInterpolated($"SELECT * FROM \"Bookings\" WHERE \"Id\" = {message.BookingId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);

        if (booking is null)
        {
            throw new InvalidOperationException($"Booking {message.BookingId} not found in database.");
        }

        // Idempotent Consumer check: if already Confirmed or Rejected, skip without touching tickets
        if (booking.Status != BookingStatus.Pending)
        {
            logger.LogWarning(
                "Idempotent Consumer: BookingId={BookingId} already processed with Status={Status}. Ignoring duplicate message.",
                booking.Id, booking.Status);
            await transaction.CommitAsync(ct);
            return;
        }

        // 2. Lock the Event row (FOR UPDATE) to prevent race conditions / overselling
        var ev = await db.Events
            .FromSqlInterpolated($"SELECT * FROM \"Events\" WHERE \"Id\" = {booking.EventId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);

        if (ev is null)
        {
            booking.Status = BookingStatus.Rejected;
            booking.RejectionReason = "Sự kiện không tồn tại.";
            booking.ProcessedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            logger.LogWarning("Rejected BookingId={BookingId}: Event {EventId} not found.", booking.Id, booking.EventId);
            return;
        }

        // 3. Check availability and update atomically inside the locked transaction
        if (ev.AvailableTickets >= booking.Quantity)
        {
            ev.AvailableTickets -= booking.Quantity;
            booking.Status = BookingStatus.Confirmed;
            booking.RejectionReason = null;
            booking.ProcessedAt = DateTime.UtcNow;

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            logger.LogInformation(
                "CONFIRMED BookingId={BookingId} for User={UserId} ({Quantity} tickets). Event='{EventName}' remaining tickets: {Remaining}/{Total}.",
                booking.Id, booking.UserId, booking.Quantity, ev.Name, ev.AvailableTickets, ev.TotalTickets);
        }
        else
        {
            booking.Status = BookingStatus.Rejected;
            booking.RejectionReason = $"Không đủ vé. Yêu cầu {booking.Quantity} vé, nhưng chỉ còn {ev.AvailableTickets} vé.";
            booking.ProcessedAt = DateTime.UtcNow;

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            logger.LogWarning(
                "REJECTED BookingId={BookingId} for User={UserId}. Requested={Requested}, Available={Available}.",
                booking.Id, booking.UserId, booking.Quantity, ev.AvailableTickets);
        }
    }

    private async Task PublishToRetryAsync(byte[] body, string correlationId, int nextRetryCount, CancellationToken ct)
    {
        var props = new BasicProperties
        {
            Persistent = true,
            DeliveryMode = DeliveryModes.Persistent,
            ContentType = "application/json",
            CorrelationId = correlationId,
            Headers = new Dictionary<string, object?>
            {
                [CorrelationIdConstants.HeaderName] = correlationId,
                [RabbitMqTopology.RetryCountHeader] = nextRetryCount
            }
        };

        await _channel!.BasicPublishAsync(
            exchange: RabbitMqTopology.RetryExchange,
            routingKey: RabbitMqTopology.RetryRoutingKey,
            mandatory: false,
            basicProperties: props,
            body: body,
            cancellationToken: ct);
    }

    private async Task PublishToDlqAsync(byte[] body, string correlationId, int retryCount, string errorReason, CancellationToken ct)
    {
        var props = new BasicProperties
        {
            Persistent = true,
            DeliveryMode = DeliveryModes.Persistent,
            ContentType = "application/json",
            CorrelationId = correlationId,
            Headers = new Dictionary<string, object?>
            {
                [CorrelationIdConstants.HeaderName] = correlationId,
                [RabbitMqTopology.RetryCountHeader] = retryCount,
                [RabbitMqTopology.ErrorReasonHeader] = errorReason
            }
        };

        await _channel!.BasicPublishAsync(
            exchange: RabbitMqTopology.DeadLetterExchange,
            routingKey: RabbitMqTopology.DeadLetterRoutingKey,
            mandatory: false,
            basicProperties: props,
            body: body,
            cancellationToken: ct);
    }

    private static string ExtractCorrelationId(IReadOnlyBasicProperties? props)
    {
        if (!string.IsNullOrWhiteSpace(props?.CorrelationId))
        {
            return props.CorrelationId;
        }

        if (props?.Headers is not null &&
            props.Headers.TryGetValue(CorrelationIdConstants.HeaderName, out var headerVal) &&
            headerVal is not null)
        {
            return headerVal is byte[] bytes
                ? Encoding.UTF8.GetString(bytes)
                : headerVal.ToString() ?? Guid.NewGuid().ToString("N");
        }

        return Guid.NewGuid().ToString("N");
    }

    private static int ExtractRetryCount(IReadOnlyBasicProperties? props)
    {
        if (props?.Headers is null ||
            !props.Headers.TryGetValue(RabbitMqTopology.RetryCountHeader, out var value) ||
            value is null)
        {
            return 0;
        }

        return value switch
        {
            int i => i,
            long l => (int)l,
            byte b => b,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
            _ => 0
        };
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        if (_channel is not null)
        {
            await _channel.DisposeAsync();
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }
}
