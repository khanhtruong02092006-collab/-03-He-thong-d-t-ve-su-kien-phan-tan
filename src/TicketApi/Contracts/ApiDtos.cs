using Shared.Domain;

namespace TicketApi.Contracts;

public sealed record CreateBookingRequest(
    Guid EventId,
    string UserId,
    string UserName,
    int Quantity);

public sealed record EventDto(
    Guid Id,
    string Name,
    string Description,
    string Venue,
    DateTime EventDate,
    decimal TicketPrice,
    int TotalTickets,
    int AvailableTickets)
{
    public static EventDto FromEntity(Event e) => new(
        e.Id,
        e.Name,
        e.Description,
        e.Venue,
        e.EventDate,
        e.TicketPrice,
        e.TotalTickets,
        e.AvailableTickets);
}

public sealed record BookingDto(
    Guid Id,
    Guid EventId,
    string EventName,
    string UserId,
    string UserName,
    int Quantity,
    string Status,
    string? RejectionReason,
    string CorrelationId,
    DateTime CreatedAt,
    DateTime? ProcessedAt)
{
    public static BookingDto FromEntity(Booking b, string? eventName = null) => new(
        b.Id,
        b.EventId,
        eventName ?? b.Event?.Name ?? string.Empty,
        b.UserId,
        b.UserName,
        b.Quantity,
        b.Status.ToString(),
        b.RejectionReason,
        b.CorrelationId,
        b.CreatedAt,
        b.ProcessedAt);
}
