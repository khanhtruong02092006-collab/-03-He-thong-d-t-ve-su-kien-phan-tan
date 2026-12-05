using Microsoft.Extensions.Diagnostics.HealthChecks;
using Shared.Data;
using TicketApi.Services;

namespace TicketApi.Health;

public sealed class PostgresHealthCheck(TicketingDbContext dbContext) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await dbContext.Database.CanConnectAsync(cancellationToken);
            return canConnect
                ? HealthCheckResult.Healthy("PostgreSQL connection is healthy.")
                : HealthCheckResult.Unhealthy("Cannot connect to PostgreSQL.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL health check failed.", ex);
        }
    }
}

public sealed class RabbitMqHealthCheck(IBookingMessagePublisher publisher) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(publisher.IsConnected
            ? HealthCheckResult.Healthy("RabbitMQ publisher connection is healthy.")
            : HealthCheckResult.Degraded("RabbitMQ publisher is currently disconnected (will reconnect on publish)."));
    }
}
