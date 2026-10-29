using Microsoft.EntityFrameworkCore;

namespace ResolveOps.Api.Persistence;

internal static class ReplacementModels
{
    internal static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ReplacementProposal>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.CaseId }).IsUnique();
            entity.HasOne<CustomerCase>().WithMany().HasForeignKey(x => new { x.TenantId, x.CaseId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.OrderReference).HasMaxLength(128);
            entity.Property(x => x.Sku).HasMaxLength(128);
            entity.Property(x => x.CanonicalHash).HasMaxLength(64);
            entity.Property(x => x.PolicyVersion).HasMaxLength(64);
            entity.Property(x => x.State).HasMaxLength(32);
        });
        modelBuilder.Entity<ReplacementApproval>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.ProposalId });
            entity.HasOne<ReplacementProposal>().WithMany().HasForeignKey(x => new { x.TenantId, x.ProposalId });
            entity.Property(x => x.CanonicalHash).HasMaxLength(64);
            entity.Property(x => x.Approver).HasMaxLength(64);
        });
        modelBuilder.Entity<ActionIntent>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.ProposalId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.OperationKey }).IsUnique();
            entity.HasOne<ReplacementProposal>().WithMany().HasForeignKey(x => new { x.TenantId, x.ProposalId });
            entity.Property(x => x.OperationKey).HasMaxLength(128);
            entity.Property(x => x.State).HasMaxLength(32);
            entity.Property(x => x.SourceStatus).HasMaxLength(32);
            entity.Property(x => x.LastErrorCode).HasMaxLength(64);
        });
        modelBuilder.Entity<ActionAttempt>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.IntentId, x.Number }).IsUnique();
            entity.HasOne<ActionIntent>().WithMany().HasForeignKey(x => new { x.TenantId, x.IntentId });
            entity.Property(x => x.Outcome).HasMaxLength(32);
            entity.Property(x => x.ErrorCode).HasMaxLength(64);
        });
    }
}

public sealed class ReplacementProposal
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public string OrderReference { get; set; } = "";
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public int UnitPriceCents { get; set; }
    public long TotalCents { get; set; }
    public DateTimeOffset DeliveredAt { get; set; }
    public string CanonicalHash { get; set; } = "";
    public string PolicyVersion { get; set; } = "";
    public string State { get; set; } = "ready";
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class ReplacementApproval
{
    public Guid TenantId { get; set; }
    public Guid ProposalId { get; set; }
    public string CanonicalHash { get; set; } = "";
    public string Approver { get; set; } = "";
    public DateTimeOffset ApprovedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class ActionIntent
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ProposalId { get; set; }
    public string OperationKey { get; set; } = "";
    public string State { get; set; } = "executing";
    public Guid? ExternalId { get; set; }
    public string? SourceStatus { get; set; }
    public string? LastErrorCode { get; set; }
    public Guid? CurrentAttemptId { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
}

public sealed class ActionAttempt
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid IntentId { get; set; }
    public int Number { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string Outcome { get; set; } = "executing";
    public string? ErrorCode { get; set; }
}
