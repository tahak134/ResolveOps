using Microsoft.EntityFrameworkCore;

namespace ResolveOps.Simulator;

public sealed class SimulationScenario
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public int Seed { get; set; }
    public string Checksum { get; set; } = "";
    public string DefinitionJson { get; set; } = "";
    public string VisitsJson { get; set; } = "{}";
    public DateTimeOffset BusinessTime { get; set; }
    public long ClockVersion { get; set; } = 1;
    public long NextSequence { get; set; } = 1;
}

public sealed class SimulationEvent
{
    public Guid TenantId { get; set; }
    public Guid ScenarioId { get; set; }
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public string PayloadJson { get; set; } = "";
    public string Signature { get; set; } = "";
    public DateTimeOffset AvailableAt { get; set; }
    public int Copies { get; set; } = 1;
}

public sealed class ClockCommand
{
    public Guid TenantId { get; set; }
    public Guid ScenarioId { get; set; }
    public string Key { get; set; } = "";
    public string Hash { get; set; } = "";
    public string ResultJson { get; set; } = "";
}

internal static class SimulationModels
{
    internal static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SimulationScenario>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Id });
            entity.Property(x => x.Checksum).HasMaxLength(64);
            entity.Property(x => x.DefinitionJson).HasMaxLength(32768);
            entity.Property(x => x.VisitsJson).HasMaxLength(8192);
            entity.ToTable(t => t.HasCheckConstraint("CK_Scenario_Clock", "\"ClockVersion\" > 0"));
        });
        modelBuilder.Entity<ClockCommand>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.ScenarioId, x.Key });
            entity.Property(x => x.Key).HasMaxLength(128);
            entity.Property(x => x.Hash).HasMaxLength(64);
            entity.Property(x => x.ResultJson).HasMaxLength(8192);
            entity.HasOne<SimulationScenario>().WithMany().HasForeignKey(x => new { x.TenantId, x.ScenarioId });
        });
        modelBuilder.Entity<SimulationEvent>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.ScenarioId, x.Sequence });
            entity.HasIndex(x => x.Id).IsUnique();
            entity.Property(x => x.PayloadJson).HasMaxLength(8192);
            entity.Property(x => x.Signature).HasMaxLength(64);
            entity.HasOne<SimulationScenario>().WithMany().HasForeignKey(x => new { x.TenantId, x.ScenarioId });
            entity.ToTable(t => t.HasCheckConstraint("CK_Event_Delivery", "\"Sequence\" > 0 AND \"Copies\" BETWEEN 0 AND 2"));
        });
    }
}
