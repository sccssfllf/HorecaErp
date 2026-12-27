using Microsoft.EntityFrameworkCore;
using HoReCa.Contracts.Events;

namespace HoReCa.OrderService.Data;

public class OrderEventEntity
{
    public long Id { get; set; }
    public Guid OrderId { get; set; }
    public int Version { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
}

public class OrderSnapshotEntity
{
    public Guid OrderId { get; set; }
    public int TableNumber { get; set; }
    public string WaiterId { get; set; } = string.Empty;
    public OrderStatus Status { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public string ItemsJson { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class OrderDbContext : DbContext
{
    public const string Schema = "orders";

    public OrderDbContext(DbContextOptions<OrderDbContext> options) : base(options)
    {
    }

    public DbSet<OrderEventEntity> OrderEvents => Set<OrderEventEntity>();
    public DbSet<OrderSnapshotEntity> OrderSnapshots => Set<OrderSnapshotEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<OrderEventEntity>(entity =>
        {
            entity.ToTable("order_events");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.OrderId);
            entity.HasIndex(e => new { e.OrderId, e.Version }).IsUnique();
            entity.Property(e => e.EventType).HasMaxLength(128).IsRequired();
            entity.Property(e => e.Payload).IsRequired();
        });

        modelBuilder.Entity<OrderSnapshotEntity>(entity =>
        {
            entity.ToTable("order_snapshots");
            entity.HasKey(e => e.OrderId);
            entity.Property(e => e.WaiterId).HasMaxLength(64).IsRequired();
            entity.Property(e => e.TotalAmount).HasPrecision(18, 4);
            entity.Property(e => e.PaidAmount).HasPrecision(18, 4);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(32);
        });
    }
}
