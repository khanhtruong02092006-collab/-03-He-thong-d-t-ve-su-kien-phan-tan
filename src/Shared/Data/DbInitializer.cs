using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Domain;

namespace Shared.Data;

public static class DbInitializer
{
    public static readonly Guid ConcertEventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid TechConfEventId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid FootballEventId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid LimitedVipEventId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    public static async Task InitializeAsync(
        TicketingDbContext dbContext,
        ILogger logger,
        bool seedData = true,
        int maxRetries = 10,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                logger.LogInformation("Connecting to PostgreSQL and applying migrations (attempt {Attempt}/{MaxRetries})...", attempt, maxRetries);
                await dbContext.Database.MigrateAsync(cancellationToken);

                if (seedData && !await dbContext.Events.AnyAsync(cancellationToken))
                {
                    logger.LogInformation("Seeding sample events into PostgreSQL...");
                    var now = DateTime.UtcNow;
                    dbContext.Events.AddRange(
                        new Event
                        {
                            Id = ConcertEventId,
                            Name = "Đêm Nhạc Acoustic Mùa Thu 2026",
                            Description = "Chương trình hòa nhạc trực tiếp với sự góp mặt của các nghệ sĩ Indie hàng đầu.",
                            Venue = "Nhà Hát Lớn Hà Nội",
                            EventDate = now.AddDays(15),
                            TicketPrice = 550000m,
                            TotalTickets = 50,
                            AvailableTickets = 50,
                            CreatedAt = now
                        },
                        new Event
                        {
                            Id = TechConfEventId,
                            Name = ".NET Distributed Systems Summit 2026",
                            Description = "Hội thảo chuyên sâu về Microservices, RabbitMQ, PostgreSQL và Cloud-Native trên .NET 10.",
                            Venue = "Trung Tâm Hội Nghị Quốc Gia",
                            EventDate = now.AddDays(30),
                            TicketPrice = 350000m,
                            TotalTickets = 100,
                            AvailableTickets = 100,
                            CreatedAt = now
                        },
                        new Event
                        {
                            Id = FootballEventId,
                            Name = "Trận Giao Hữu Siêu Cúp CLB",
                            Description = "Trận cầu đỉnh cao giữa hai đội bóng hàng đầu khu vực.",
                            Venue = "Sân Vận Động Mỹ Đình",
                            EventDate = now.AddDays(45),
                            TicketPrice = 250000m,
                            TotalTickets = 200,
                            AvailableTickets = 200,
                            CreatedAt = now
                        },
                        new Event
                        {
                            Id = LimitedVipEventId,
                            Name = "Workshop VIP Kiến Trúc Hệ Thống (Số lượng có hạn)",
                            Description = "Sự kiện giới hạn chỉ 5 vé — lý tưởng để kiểm thử race condition và chống overselling.",
                            Venue = "Phòng Lab A1 - Tầng 5",
                            EventDate = now.AddDays(7),
                            TicketPrice = 1200000m,
                            TotalTickets = 5,
                            AvailableTickets = 5,
                            CreatedAt = now
                        });

                    await dbContext.SaveChangesAsync(cancellationToken);
                    logger.LogInformation("Seeded 4 sample events successfully.");
                }

                logger.LogInformation("PostgreSQL initialization completed.");
                return;
            }
            catch (Exception ex) when (attempt < maxRetries)
            {
                var delaySeconds = Math.Min(2 * attempt, 10);
                logger.LogWarning(ex, "PostgreSQL not ready (attempt {Attempt}/{MaxRetries}). Retrying in {Delay}s...", attempt, maxRetries, delaySeconds);
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
            }
        }

        // Final attempt lets exception propagate
        await dbContext.Database.MigrateAsync(cancellationToken);
    }
}
