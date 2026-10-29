using Microsoft.EntityFrameworkCore;

namespace ResolveOps.Simulator;

public sealed class CommerceDbContext(DbContextOptions<CommerceDbContext> options) : DbContext(options)
{
    public DbSet<CommerceOrder> Orders => Set<CommerceOrder>();
    public DbSet<InventoryItem> Inventory => Set<InventoryItem>();
    public DbSet<ReplacementOperation> Operations => Set<ReplacementOperation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CommerceOrder>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Reference });
            entity.Property(x => x.Reference).HasMaxLength(128);
            entity.Property(x => x.Sku).HasMaxLength(128);
            entity.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.TenantId, x.Sku });
            entity.ToTable(t => t.HasCheckConstraint("CK_Order_Quantities",
                "\"PurchasedQuantity\" > 0 AND \"ReplacedQuantity\" >= 0 AND \"ReplacedQuantity\" <= \"PurchasedQuantity\" AND \"UnitPriceCents\" > 0"));
        });
        modelBuilder.Entity<InventoryItem>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Sku });
            entity.Property(x => x.Sku).HasMaxLength(128);
            entity.ToTable(t => t.HasCheckConstraint("CK_Inventory_Nonnegative", "\"AvailableQuantity\" >= 0"));
        });
        modelBuilder.Entity<ReplacementOperation>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.OperationKey });
            entity.HasIndex(x => x.Id).IsUnique();
            entity.Property(x => x.OperationKey).HasMaxLength(128);
            entity.Property(x => x.RequestHash).HasMaxLength(64);
            entity.Property(x => x.OrderReference).HasMaxLength(128);
            entity.Property(x => x.Sku).HasMaxLength(128);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.HasOne<CommerceOrder>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.OrderReference });
            entity.ToTable(t => t.HasCheckConstraint("CK_Operation_Quantity", "\"Quantity\" > 0"));
        });
    }
}

public sealed class CommerceOrder
{
    public Guid TenantId { get; set; }
    public string Reference { get; set; } = "";
    public string Sku { get; set; } = "";
    public int PurchasedQuantity { get; set; }
    public int ReplacedQuantity { get; set; }
    public int UnitPriceCents { get; set; }
    public DateTimeOffset DeliveredAt { get; set; }
}

public sealed class InventoryItem
{
    public Guid TenantId { get; set; }
    public string Sku { get; set; } = "";
    public int AvailableQuantity { get; set; }
}

public sealed class ReplacementOperation
{
    public Guid TenantId { get; set; }
    public string OperationKey { get; set; } = "";
    public Guid Id { get; set; }
    public string RequestHash { get; set; } = "";
    public string OrderReference { get; set; } = "";
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public string Status { get; set; } = "created";
}
