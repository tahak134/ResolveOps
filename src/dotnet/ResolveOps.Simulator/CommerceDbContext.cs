using Microsoft.EntityFrameworkCore;

namespace ResolveOps.Simulator;

public sealed class CommerceDbContext(DbContextOptions<CommerceDbContext> options) : DbContext(options)
{
    public DbSet<CommerceOrder> Orders => Set<CommerceOrder>();
    public DbSet<InventoryItem> Inventory => Set<InventoryItem>();
    public DbSet<ReplacementOperation> Operations => Set<ReplacementOperation>();
    public DbSet<CommerceOrderLine> OrderLines => Set<CommerceOrderLine>();
    public DbSet<SimulationScenario> Scenarios => Set<SimulationScenario>();
    public DbSet<ClockCommand> ClockCommands => Set<ClockCommand>();
    public DbSet<SimulationEvent> SourceEvents => Set<SimulationEvent>();

    private const string RemedyConstraint = "\"RefundedQuantity\" >= 0 AND \"ReplacedQuantity\" >= 0 AND " +
        "\"RefundedQuantity\"::bigint + \"ReplacedQuantity\" <= \"PurchasedQuantity\" AND " +
        "\"PurchasedQuantity\" > 0 AND \"UnitPriceCents\" > 0 AND \"RefundedCents\" >= 0 AND " +
        "\"RefundedCents\" <= \"RefundedQuantity\"::bigint * \"UnitPriceCents\"";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        SimulationModels.Configure(modelBuilder);
        modelBuilder.Entity<CommerceOrder>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Reference });
            entity.Property(x => x.Reference).HasMaxLength(128);
            entity.Property(x => x.Sku).HasMaxLength(128);
            entity.Property(x => x.Revision).HasDefaultValue(1L);
            entity.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.TenantId, x.Sku });
            entity.HasOne<SimulationScenario>().WithMany().HasForeignKey(x => new { x.TenantId, x.ScenarioId });
            entity.ToTable(t => t.HasCheckConstraint("CK_Order_Quantities",
                "\"PurchasedQuantity\" > 0 AND \"ReplacedQuantity\" >= 0 AND \"ReplacedQuantity\" <= \"PurchasedQuantity\" AND \"UnitPriceCents\" > 0"));
            entity.ToTable(t => t.HasCheckConstraint("CK_Order_Remedy", RemedyConstraint + " AND \"Revision\" > 0"));
        });
        modelBuilder.Entity<CommerceOrderLine>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.OrderReference, x.Reference });
            entity.Property(x => x.OrderReference).HasMaxLength(128);
            entity.Property(x => x.Reference).HasMaxLength(128);
            entity.Property(x => x.Sku).HasMaxLength(128);
            entity.HasOne<CommerceOrder>().WithMany().HasForeignKey(x => new { x.TenantId, x.OrderReference });
            entity.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.TenantId, x.Sku });
            entity.ToTable(t => t.HasCheckConstraint("CK_Line_Remedy", RemedyConstraint + " AND \"Reference\" <> 'primary' AND length(\"Reference\") > 0"));
        });
        modelBuilder.Entity<InventoryItem>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Sku });
            entity.Property(x => x.Sku).HasMaxLength(128);
            entity.ToTable(t => t.HasCheckConstraint("CK_Inventory_Nonnegative", "\"AvailableQuantity\" >= 0"));
            entity.Property(x => x.Revision).HasDefaultValue(1L);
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
            entity.Property(x => x.Kind).HasMaxLength(32).HasDefaultValue("replacement");
            entity.Property(x => x.LineReference).HasMaxLength(128).HasDefaultValue("primary");
            entity.Property(x => x.SourceRevision).HasDefaultValue(1L);
            entity.Property(x => x.ResponseFault).HasMaxLength(32);
            entity.ToTable(t => t.HasCheckConstraint("CK_Operation_ResponseFault",
                "(\"ResponseFault\" IS NULL OR \"ResponseFault\" = 'connection_drop') AND (\"ResponseFaultOccurrence\" IS NULL OR \"ResponseFaultOccurrence\" > 0)"));
            entity.HasOne<CommerceOrder>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.OrderReference });
            entity.ToTable(t => t.HasCheckConstraint("CK_Operation_Quantity", "\"Quantity\" > 0"));
            entity.ToTable(t => t.HasCheckConstraint("CK_Operation_Remedy",
                "(\"Kind\" = 'replacement' AND \"Status\" IN ('created', 'dispatched') AND \"AmountCents\" >= 0) OR " +
                "(\"Kind\" = 'refund' AND \"Status\" = 'refunded' AND \"AmountCents\" > 0)"));
        });
    }
}

public interface IPaidLine
{
    string Sku { get; }
    int PurchasedQuantity { get; }
    int UnitPriceCents { get; }
    int ReplacedQuantity { get; set; }
    int RefundedQuantity { get; set; }
    long RefundedCents { get; set; }
}

public sealed class CommerceOrder : IPaidLine
{
    public Guid TenantId { get; set; }
    public string Reference { get; set; } = "";
    public string Sku { get; set; } = "";
    public int PurchasedQuantity { get; set; }
    public int ReplacedQuantity { get; set; }
    public int UnitPriceCents { get; set; }
    public DateTimeOffset DeliveredAt { get; set; }
    public int RefundedQuantity { get; set; }
    public long RefundedCents { get; set; }
    public long Revision { get; set; } = 1;
    public Guid? ScenarioId { get; set; }
}

public sealed class CommerceOrderLine : IPaidLine
{
    public Guid TenantId { get; set; }
    public string OrderReference { get; set; } = "";
    public string Reference { get; set; } = "";
    public string Sku { get; set; } = "";
    public int PurchasedQuantity { get; set; }
    public int UnitPriceCents { get; set; }
    public int ReplacedQuantity { get; set; }
    public int RefundedQuantity { get; set; }
    public long RefundedCents { get; set; }
}

public sealed class InventoryItem
{
    public Guid TenantId { get; set; }
    public string Sku { get; set; } = "";
    public int AvailableQuantity { get; set; }
    public long Revision { get; set; } = 1;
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
    public string Kind { get; set; } = "replacement";
    public string LineReference { get; set; } = "primary";
    public long AmountCents { get; set; }
    public long SourceRevision { get; set; } = 1;
    public DateTimeOffset? CreatedBusinessAt { get; set; }
    public DateTimeOffset? DispatchDueAt { get; set; }
    public string? ResponseFault { get; set; }
    public long? ResponseFaultOccurrence { get; set; }
}
