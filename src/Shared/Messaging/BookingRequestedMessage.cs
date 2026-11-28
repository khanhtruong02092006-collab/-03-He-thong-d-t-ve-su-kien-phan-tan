namespace Shared.Messaging;

public sealed record BookingRequestedMessage
{
    public Guid BookingId { get; init; }
    public Guid EventId { get; init; }
    public string UserId { get; init; } = string.Empty;
    public string UserName { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public string CorrelationId { get; init; } = string.Empty;
    public DateTime RequestedAtUtc { get; init; } = DateTime.UtcNow;
}
