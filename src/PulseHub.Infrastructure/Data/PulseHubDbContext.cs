using Microsoft.EntityFrameworkCore;
using PulseHub.Core.Domain;

namespace PulseHub.Infrastructure.Data;

public sealed class PulseHubDbContext(DbContextOptions<PulseHubDbContext> options) : DbContext(options)
{
    public DbSet<NotificationEvent> Events => Set<NotificationEvent>();
    public DbSet<Delivery> Deliveries => Set<Delivery>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<NotificationEvent>(e =>
        {
            e.ToTable("events");
            e.HasKey(x => x.Id);
            e.Property(x => x.Topic).HasMaxLength(64).IsRequired();
            e.Property(x => x.Type).HasMaxLength(64).IsRequired();
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.PayloadJson).IsRequired();
            e.Property(x => x.PublisherId).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.Topic);
            e.HasMany(x => x.Deliveries).WithOne(d => d.Event).HasForeignKey(d => d.EventId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<Delivery>(d =>
        {
            d.ToTable("deliveries");
            d.HasKey(x => new { x.UserId, x.EventId });
            d.Property(x => x.UserId).HasMaxLength(64);
            // Serves both "unread for user" and "missed since id for user".
            d.HasIndex(x => new { x.UserId, x.ReadAt });
        });

        model.Entity<Subscription>(s =>
        {
            s.ToTable("subscriptions");
            s.HasKey(x => new { x.UserId, x.Topic });
            s.Property(x => x.UserId).HasMaxLength(64);
            s.Property(x => x.Topic).HasMaxLength(64);
            s.HasIndex(x => x.Topic);
        });
    }
}
