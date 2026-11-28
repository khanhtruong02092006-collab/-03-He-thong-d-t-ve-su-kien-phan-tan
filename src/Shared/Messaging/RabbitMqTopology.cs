using RabbitMQ.Client;

namespace Shared.Messaging;

public static class RabbitMqTopology
{
    public const string MainExchange = "ticketing.exchange";
    public const string MainQueue = "booking.requests";
    public const string MainRoutingKey = "booking.requested";

    public const string RetryExchange = "ticketing.retry.exchange";
    public const string RetryQueue = "booking.requests.retry";
    public const string RetryRoutingKey = "booking.retry";

    public const string DeadLetterExchange = "ticketing.dlx";
    public const string DeadLetterQueue = "booking.requests.dlq";
    public const string DeadLetterRoutingKey = "booking.dlq";

    public const string RetryCountHeader = "x-retry-count";
    public const string ErrorReasonHeader = "x-error-reason";

    /// <summary>
    /// Declares durable exchanges and queues for Main, Retry (TTL + DLX), and Dead-Letter Queue (DLQ).
    /// </summary>
    public static async Task DeclareAsync(IChannel channel, int retryDelayMs = 5000, CancellationToken cancellationToken = default)
    {
        // 1. Dead-Letter Exchange & Queue
        await channel.ExchangeDeclareAsync(
            exchange: DeadLetterExchange,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: DeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: DeadLetterQueue,
            exchange: DeadLetterExchange,
            routingKey: DeadLetterRoutingKey,
            cancellationToken: cancellationToken);

        // 2. Main Exchange & Durable Queue (with DLX fallback)
        await channel.ExchangeDeclareAsync(
            exchange: MainExchange,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        var mainQueueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = DeadLetterExchange,
            ["x-dead-letter-routing-key"] = DeadLetterRoutingKey
        };

        await channel.QueueDeclareAsync(
            queue: MainQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: mainQueueArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: MainQueue,
            exchange: MainExchange,
            routingKey: MainRoutingKey,
            cancellationToken: cancellationToken);

        // 3. Retry Exchange & Retry Queue (messages expire after retryDelayMs and route back to MainExchange)
        await channel.ExchangeDeclareAsync(
            exchange: RetryExchange,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        var retryQueueArgs = new Dictionary<string, object?>
        {
            ["x-message-ttl"] = retryDelayMs,
            ["x-dead-letter-exchange"] = MainExchange,
            ["x-dead-letter-routing-key"] = MainRoutingKey
        };

        await channel.QueueDeclareAsync(
            queue: RetryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: retryQueueArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RetryQueue,
            exchange: RetryExchange,
            routingKey: RetryRoutingKey,
            cancellationToken: cancellationToken);
    }
}
