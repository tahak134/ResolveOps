using Microsoft.EntityFrameworkCore;

namespace ResolveOps.Api.Persistence;

internal static class CaseInteractionModels
{
    internal static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CaseMessage>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasOne<CustomerCase>().WithMany().HasForeignKey(x => new { x.TenantId, x.CaseId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.CaseId, x.SourceKey }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.CaseId, x.Sequence }).IsUnique();
            entity.Property(x => x.Body).HasMaxLength(8000);
            entity.Property(x => x.Origin).HasMaxLength(32);
            entity.Property(x => x.Actor).HasMaxLength(64);
            entity.Property(x => x.SourceKey).HasMaxLength(128);
            entity.Property(x => x.RequestHash).HasMaxLength(64);
        });
        modelBuilder.Entity<CaseWorkflowCommand>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasOne<CustomerCase>().WithMany().HasForeignKey(x => new { x.TenantId, x.CaseId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.CaseId, x.RequestKey }).IsUnique();
            entity.Property(x => x.RequestKey).HasMaxLength(128);
            entity.Property(x => x.RequestHash).HasMaxLength(64);
            entity.Property(x => x.Action).HasMaxLength(32);
            entity.Property(x => x.Reason).HasMaxLength(1000);
            entity.Property(x => x.ResultStatus).HasMaxLength(32);
        });
    }
}

public sealed class CaseMessage
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public string Body { get; set; } = "";
    public string Origin { get; set; } = "";
    public string Actor { get; set; } = "local-operator";
    public string SourceKey { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public long Sequence { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CaseWorkflowCommand
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public string RequestKey { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public string ResultStatus { get; set; } = "";
    public long CaseVersion { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}
