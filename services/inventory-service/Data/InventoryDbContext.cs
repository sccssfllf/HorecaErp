using Microsoft.EntityFrameworkCore;
using HoReCa.InventoryService.Domain;

namespace HoReCa.InventoryService.Data;

public class InventoryDbContext : DbContext
{
    public const string Schema = "inventory";

    public InventoryDbContext(DbContextOptions<InventoryDbContext> options) : base(options)
    {
    }

    public DbSet<StockItem> StockItems => Set<StockItem>();
    public DbSet<InventoryBatch> Batches => Set<InventoryBatch>();
    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<RecipeComponent> RecipeComponents => Set<RecipeComponent>();
    public DbSet<WriteOffJournal> WriteOffLedger => Set<WriteOffJournal>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<StockItem>(entity =>
        {
            entity.ToTable("stock_items");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Sku).IsUnique();
            entity.Property(e => e.Sku).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Name).HasMaxLength(256).IsRequired();
            entity.Property(e => e.Unit).HasMaxLength(32).IsRequired();
            entity.Property(e => e.QuantityOnHand).HasPrecision(18, 4);
            entity.Property(e => e.MinimumThreshold).HasPrecision(18, 4);
            entity.Property(e => e.IsInStopList).HasDefaultValue(false);
        });

        modelBuilder.Entity<InventoryBatch>(entity =>
        {
            entity.ToTable("batches");
            entity.HasKey(e => e.BatchId);
            entity.Property(e => e.QuantityInitial).HasPrecision(18, 4);
            entity.Property(e => e.QuantityAvailable).HasPrecision(18, 4);
            entity.Property(e => e.UnitCost).HasPrecision(18, 4);
            entity.HasIndex(e => new { e.StockItemId, e.ReceivedAt });

            entity.HasOne(e => e.StockItem)
                .WithMany(s => s.Batches)
                .HasForeignKey(e => e.StockItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Recipe>(entity =>
        {
            entity.ToTable("recipes");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.DishId);
            entity.Property(e => e.DishName).HasMaxLength(256).IsRequired();
            entity.Property(e => e.YieldPortions).HasPrecision(18, 4);
        });

        modelBuilder.Entity<RecipeComponent>(entity =>
        {
            entity.ToTable("recipe_components");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.QuantityGross).HasPrecision(18, 4);
            entity.Property(e => e.QuantityNet).HasPrecision(18, 4);
            entity.Property(e => e.ColdLossPercentage).HasPrecision(5, 2);
            entity.Property(e => e.HotLossPercentage).HasPrecision(5, 2);

            entity.HasOne(e => e.Recipe)
                .WithMany(r => r.Components)
                .HasForeignKey(e => e.RecipeId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.StockItem)
                .WithMany()
                .HasForeignKey(e => e.StockItemId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.SubRecipe)
                .WithMany()
                .HasForeignKey(e => e.SubRecipeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WriteOffJournal>(entity =>
        {
            entity.ToTable("write_off_journal");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.OrderId);
            entity.HasIndex(e => e.DishId);
            entity.Property(e => e.QuantityDeducted).HasPrecision(18, 4);
            entity.Property(e => e.UnitCost).HasPrecision(18, 4);
            entity.Property(e => e.TotalCost).HasPrecision(18, 4);

            entity.HasOne(e => e.StockItem)
                .WithMany(s => s.WriteOffEntries)
                .HasForeignKey(e => e.StockItemId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Batch)
                .WithMany()
                .HasForeignKey(e => e.BatchId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
