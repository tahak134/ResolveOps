using Microsoft.EntityFrameworkCore;

namespace ResolveOps.Api.Persistence;

public sealed class CaseDbContext(DbContextOptions<CaseDbContext> options) : DbContext(options)
{
    public static readonly Guid NorthstarTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<CustomerCase> Cases => Set<CustomerCase>();
    public DbSet<CaseAuditEvent> AuditEvents => Set<CaseAuditEvent>();
    public DbSet<CaseMessage> Messages => Set<CaseMessage>();
    public DbSet<CaseWorkflowCommand> WorkflowCommands => Set<CaseWorkflowCommand>();
    public DbSet<ReplacementProposal> Proposals => Set<ReplacementProposal>();
    public DbSet<ReplacementApproval> Approvals => Set<ReplacementApproval>();
    public DbSet<ActionIntent> ActionIntents => Set<ActionIntent>();
    public DbSet<ActionAttempt> ActionAttempts => Set<ActionAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ReplacementModels.Configure(modelBuilder);
        CaseInteractionModels.Configure(modelBuilder);
        modelBuilder.Entity<Tenant>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(128);
            entity.HasData(new Tenant { Id = NorthstarTenantId, Name = "Northstar Goods" });
        });
        modelBuilder.Entity<CustomerCase>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId);
            entity.Property(x => x.Goal).HasMaxLength(4000);
            entity.Property(x => x.OrderReference).HasMaxLength(128);
            entity.Property(x => x.WorkflowKind).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.CreationKey).HasMaxLength(128);
            entity.Property(x => x.CreationHash).HasMaxLength(64);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.TenantId, x.CreationKey }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.Status, x.CreatedAt });
        });
        modelBuilder.Entity<CaseAuditEvent>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EventType).HasMaxLength(64);
            entity.Property(x => x.Reason).HasMaxLength(1000);
            entity.HasOne<CustomerCase>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.CaseId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.CaseId, x.Sequence }).IsUnique();
        });
    }
}

public sealed class Tenant
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class CustomerCase
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Goal { get; set; } = "";
    public string OrderReference { get; set; } = "";
    public string WorkflowKind { get; set; } = "";
    public string Status { get; set; } = "open";
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public string CreationKey { get; set; } = "";
    public string CreationHash { get; set; } = "";
}

public sealed class CaseAuditEvent
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public long Sequence { get; set; }
    public string EventType { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public string? Reason { get; set; }
    public Guid? ReferenceId { get; set; }
}
