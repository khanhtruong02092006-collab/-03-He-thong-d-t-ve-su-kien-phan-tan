using Microsoft.EntityFrameworkCore;
using Shared.Domain;

namespace Shared.Data;

public class TicketingDbContext(DbContextOptions<TicketingDbContext> options) : DbContext(options)
{
    public DbSet<Event> Events => Set<Event>();
    public DbSet<Booking> Bookings => Set<Booking>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Event>(entity =>
        {
            entity.ToTable("Events");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).HasMaxLength(200).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(1000);
            entity.Property(e => e.Venue).HasMaxLength(300).IsRequired();
            entity.Property(e => e.TicketPrice).HasPrecision(18, 2);
            entity.Property(e => e.TotalTickets).IsRequired();
            entity.Property(e => e.AvailableTickets).IsRequired();
            entity.Property(e => e.CreatedAt).IsRequired();
        });

        modelBuilder.Entity<Booking>(entity =>
        {
            entity.ToTable("Bookings");
            entity.HasKey(b => b.Id);
            entity.Property(b => b.UserId).HasMaxLength(100).IsRequired();
            entity.Property(b => b.UserName).HasMaxLength(200).IsRequired();
            entity.Property(b => b.Quantity).IsRequired();
            entity.Property(b => b.Status)
                .HasConversion<string>()
                .HasMaxLength(30)
                .IsRequired();
            entity.Property(b => b.RejectionReason).HasMaxLength(500);
            entity.Property(b => b.CorrelationId).HasMaxLength(100);
            entity.Property(b => b.CreatedAt).IsRequired();

            entity.HasIndex(b => b.UserId);
            entity.HasIndex(b => b.EventId);
            entity.HasIndex(b => b.Status);

            entity.HasOne(b => b.Event)
                .WithMany(e => e.Bookings)
                .HasForeignKey(b => b.EventId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
