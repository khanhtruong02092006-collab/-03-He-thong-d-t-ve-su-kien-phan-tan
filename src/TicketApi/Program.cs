using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Shared.Data;
using Shared.Domain;
using Shared.Messaging;
using Shared.Observability;
using TicketApi.Contracts;
using TicketApi.Health;
using TicketApi.Middleware;
using TicketApi.Services;

var builder = WebApplication.CreateBuilder(args);

// Logging with Scope (CorrelationId)
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.IncludeScopes = true;
    options.SingleLine = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
});

// Database (PostgreSQL + EF Core)
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");

builder.Services.AddDbContext<TicketingDbContext>(options =>
    options.UseNpgsql(connectionString));

// RabbitMQ Publisher
builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<IBookingMessagePublisher, RabbitMqPublisher>();

// OpenAPI & CORS (allows direct browser calls if needed)
builder.Services.AddOpenApi();
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy => policy
        .AllowAnyOrigin()
        .AllowAnyHeader()
        .AllowAnyMethod()
        .WithExposedHeaders(CorrelationIdConstants.HeaderName));
});

// Health Checks
builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgresql")
    .AddCheck<RabbitMqHealthCheck>("rabbitmq");

var app = builder.Build();

app.UseCors();
app.UseMiddleware<CorrelationIdMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Auto-migrate & seed PostgreSQL + initialize RabbitMQ topology on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
    var startupLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("TicketApi.Startup");
    await DbInitializer.InitializeAsync(db, startupLogger, seedData: true);

    var publisher = scope.ServiceProvider.GetRequiredService<IBookingMessagePublisher>();
    try
    {
        await publisher.InitializeAsync();
    }
    catch (Exception ex)
    {
        startupLogger.LogWarning(ex, "RabbitMQ was not reachable at startup; TicketApi will retry automatically on first booking request.");
    }
}

// Health check endpoint (detailed JSON response)
app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        var payload = new
        {
            status = report.Status.ToString(),
            service = "TicketApi",
            timestampUtc = DateTime.UtcNow,
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                description = e.Value.Description
            })
        };
        await context.Response.WriteAsync(JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true
        }));
    }
});

// 1. GET /events - Tra cứu danh sách sự kiện và số vé còn lại
app.MapGet("/events", async (TicketingDbContext db, ILoggerFactory loggerFactory, CancellationToken ct) =>
{
    var logger = loggerFactory.CreateLogger("TicketApi.Events");
    var events = await db.Events
        .AsNoTracking()
        .OrderBy(e => e.EventDate)
        .Select(e => EventDto.FromEntity(e))
        .ToListAsync(ct);

    logger.LogInformation("Retrieved {Count} events.", events.Count);
    return Results.Ok(events);
});

// 2. GET /events/{id} - Tra cứu chi tiết một sự kiện
app.MapGet("/events/{id:guid}", async (Guid id, TicketingDbContext db, CancellationToken ct) =>
{
    var ev = await db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
    return ev is null
        ? Results.NotFound(new { error = $"Không tìm thấy sự kiện với Id = {id}." })
        : Results.Ok(EventDto.FromEntity(ev));
});

// 3. POST /bookings - Tạo yêu cầu đặt vé (Pending) và đẩy message vào RabbitMQ
app.MapPost("/bookings", async (
    CreateBookingRequest request,
    HttpContext httpContext,
    TicketingDbContext db,
    IBookingMessagePublisher publisher,
    ILoggerFactory loggerFactory,
    CancellationToken ct) =>
{
    var logger = loggerFactory.CreateLogger("TicketApi.Bookings");

    if (string.IsNullOrWhiteSpace(request.UserId) || string.IsNullOrWhiteSpace(request.UserName))
    {
        return Results.BadRequest(new { error = "UserId và UserName không được để trống." });
    }

    if (request.Quantity <= 0 || request.Quantity > 20)
    {
        return Results.BadRequest(new { error = "Số lượng vé đặt phải từ 1 đến 20." });
    }

    var ev = await db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == request.EventId, ct);
    if (ev is null)
    {
        return Results.NotFound(new { error = $"Sự kiện {request.EventId} không tồn tại." });
    }

    var correlationId = httpContext.Items[CorrelationIdConstants.ScopeKey]?.ToString() ?? httpContext.TraceIdentifier;

    var booking = new Booking
    {
        Id = Guid.NewGuid(),
        EventId = request.EventId,
        UserId = request.UserId.Trim(),
        UserName = request.UserName.Trim(),
        Quantity = request.Quantity,
        Status = BookingStatus.Pending,
        CorrelationId = correlationId,
        CreatedAt = DateTime.UtcNow
    };

    db.Bookings.Add(booking);
    await db.SaveChangesAsync(ct);

    logger.LogInformation(
        "Created Pending booking {BookingId} for Event {EventId} ({EventName}), User={UserId}, Quantity={Quantity}",
        booking.Id, ev.Id, ev.Name, booking.UserId, booking.Quantity);

    var message = new BookingRequestedMessage
    {
        BookingId = booking.Id,
        EventId = booking.EventId,
        UserId = booking.UserId,
        UserName = booking.UserName,
        Quantity = booking.Quantity,
        CorrelationId = correlationId,
        RequestedAtUtc = booking.CreatedAt
    };

    try
    {
        await publisher.PublishBookingRequestedAsync(message, ct);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to publish BookingId={BookingId} to RabbitMQ. Marking booking as Rejected.", booking.Id);
        booking.Status = BookingStatus.Rejected;
        booking.RejectionReason = "Hệ thống hàng đợi (RabbitMQ) tạm thời gián đoạn. Vui lòng thử lại sau.";
        booking.ProcessedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return Results.Problem(
            title: "Message Broker Unavailable",
            detail: booking.RejectionReason,
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var dto = BookingDto.FromEntity(booking, ev.Name);
    return Results.Accepted($"/bookings/{booking.Id}", dto);
});

// 4. GET /bookings/{id} - Tra cứu trạng thái yêu cầu đặt vé
app.MapGet("/bookings/{id:guid}", async (Guid id, TicketingDbContext db, CancellationToken ct) =>
{
    var booking = await db.Bookings
        .AsNoTracking()
        .Include(b => b.Event)
        .FirstOrDefaultAsync(b => b.Id == id, ct);

    return booking is null
        ? Results.NotFound(new { error = $"Không tìm thấy yêu cầu đặt vé với Id = {id}." })
        : Results.Ok(BookingDto.FromEntity(booking));
});

// 5. GET /users/{userId}/bookings - Tra cứu danh sách vé của một người dùng
app.MapGet("/users/{userId}/bookings", async (string userId, TicketingDbContext db, CancellationToken ct) =>
{
    var bookings = await db.Bookings
        .AsNoTracking()
        .Include(b => b.Event)
        .Where(b => b.UserId == userId)
        .OrderByDescending(b => b.CreatedAt)
        .Select(b => BookingDto.FromEntity(b, b.Event != null ? b.Event.Name : string.Empty))
        .ToListAsync(ct);

    return Results.Ok(bookings);
});

app.Run();
