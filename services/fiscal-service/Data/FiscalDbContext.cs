using Microsoft.EntityFrameworkCore;
using HoReCa.Contracts.Events;

namespace HoReCa.FiscalService.Data;

public class CheckoutSagaRecord
{
    public Guid SagaId { get; set; }
    public Guid OrderId { get; set; }
    public decimal Amount { get; set; }
    public string PaymentMethod { get; set; } = string.Empty;
    public CheckoutSagaStatus Status { get; set; }
    public string? PaymentTransactionId { get; set; }
    public string? FiscalReceiptNumber { get; set; }
    public string? FiscalCheckUrl { get; set; }
    public string? ErrorMessage { get; set; }
    public string? CompensationDetails { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset CompletedAt { get; set; }
}

public class FiscalDbContext : DbContext
{
    public const string Schema = "audit";

    public FiscalDbContext(DbContextOptions<FiscalDbContext> options) : base(options)
    {
    }

    public DbSet<CheckoutSagaRecord> SagaRecords => Set<CheckoutSagaRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<CheckoutSagaRecord>(entity =>
        {
            entity.ToTable("checkout_saga_log");
            entity.HasKey(e => e.SagaId);
            entity.HasIndex(e => e.OrderId);
            entity.Property(e => e.Amount).HasPrecision(18, 4);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(e => e.PaymentMethod).HasMaxLength(64);
            entity.Property(e => e.PaymentTransactionId).HasMaxLength(64);
            entity.Property(e => e.FiscalReceiptNumber).HasMaxLength(64);
        });
    }
}
