using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace ResolveOps.Simulator;

internal static class SimulationEvents
{
    internal static async Task<SimulationScenario?> LockForOrder(CommerceDbContext db, Guid tenantId, string reference, CancellationToken ct)
    {
        var id = await db.Orders.AsNoTracking().Where(x => x.TenantId == tenantId && x.Reference == reference)
            .Select(x => x.ScenarioId).SingleOrDefaultAsync(ct);
        return id is Guid scenarioId ? await EvaluatorEndpoints.LockScenario(db, tenantId, scenarioId, ct) : null;
    }

    internal static ScenarioDefinition Definition(SimulationScenario scenario) =>
        JsonSerializer.Deserialize<ScenarioDefinition>(scenario.DefinitionJson, SimulationDefinition.Json)!;

    internal static bool CanSign(string? key) => key is not null && Encoding.UTF8.GetByteCount(key) >= 32;

    internal static Guid Identity(SimulationScenario scenario, string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(
        FormattableString.Invariant($"{scenario.TenantId:N}:{scenario.Id:N}:{scenario.Seed}:{value}"))).AsSpan(0, 16));

    internal static FaultRule? Visit(SimulationScenario scenario, string point)
        => Visit(scenario, point, out _);

    internal static string AppliedKey(FaultRule fault) => FormattableString.Invariant($"applied:{fault.Point}:{fault.Occurrence}");

    internal static void MarkApplied(SimulationScenario scenario, FaultRule fault)
    {
        var visits = JsonSerializer.Deserialize<Dictionary<string, long>>(scenario.VisitsJson, SimulationDefinition.Json)!;
        visits[AppliedKey(fault)] = 1;
        scenario.VisitsJson = SimulationDefinition.Serialize(visits);
    }

    internal static IEnumerable<FaultRule> AppliedFaults(SimulationScenario scenario)
    {
        var visits = JsonSerializer.Deserialize<Dictionary<string, long>>(scenario.VisitsJson, SimulationDefinition.Json)!;
        return Definition(scenario).Faults!.Where(x => visits.GetValueOrDefault(AppliedKey(x)) == 1);
    }

    internal static FaultRule? Visit(SimulationScenario scenario, string point, out long occurrence)
    {
        var visits = JsonSerializer.Deserialize<Dictionary<string, long>>(scenario.VisitsJson, SimulationDefinition.Json)!;
        var current = checked(visits.GetValueOrDefault(point) + 1);
        occurrence = current;
        visits[point] = current;
        scenario.VisitsJson = SimulationDefinition.Serialize(visits);
        return Definition(scenario).Faults!.SingleOrDefault(x => x.Point == point && x.Occurrence == current);
    }

    internal static void Emit(CommerceDbContext db, SimulationScenario scenario, ReplacementOperation? operation,
        string type, string key, InventoryItem? stock = null, DateTimeOffset? occurredAt = null)
    {
        // Scenarios created before the event migration have the additive column's zero sentinel.
        var sequence = Math.Max(1, scenario.NextSequence);
        scenario.NextSequence = checked(sequence + 1);
        var id = Identity(scenario, "event:" + sequence.ToString(CultureInfo.InvariantCulture) + ":" + type);
        var occurred = occurredAt ?? scenario.BusinessTime;
        object data = operation is null ? new { sku = stock!.Sku, availableStock = stock.AvailableQuantity }
            : new
            {
                operationId = operation.Id,
                operation.OperationKey,
                operation.OrderReference,
                operation.LineReference,
                operation.Sku,
                operation.Status,
                operation.Quantity,
                operation.AmountCents,
                availableStock = stock?.AvailableQuantity
            };
        var payload = SimulationDefinition.Serialize(new
        {
            schemaVersion = 1,
            id,
            tenantId = scenario.TenantId,
            scenarioId = scenario.Id,
            sequence,
            sourceId = stock?.Sku ?? operation!.Id.ToString("N"),
            sourceRevision = stock?.Revision ?? operation!.SourceRevision,
            type,
            occurredAt = occurred,
            data
        });
        var fault = Visit(scenario, type);
        if (fault is not null) MarkApplied(scenario, fault);
        db.SourceEvents.Add(new SimulationEvent
        {
            TenantId = scenario.TenantId,
            ScenarioId = scenario.Id,
            Sequence = sequence,
            Id = id,
            PayloadJson = payload,
            Signature = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(payload))),
            Copies = fault?.Effect == "drop_event" ? 0 : fault?.Effect == "duplicate_event" ? 2 : 1,
            AvailableAt = occurred.AddSeconds(fault?.Effect == "delay_event" ? fault.DelaySeconds : 0)
        });
    }

    internal static async Task DispatchDue(CommerceDbContext db, SimulationScenario scenario, string signingKey, CancellationToken ct)
    {
        var reference = SimulationDefinition.Reference(scenario.Id);
        var due = await db.Operations.Where(x => x.TenantId == scenario.TenantId && x.OrderReference == reference &&
            x.Kind == "replacement" && x.Status == "created" && x.DispatchDueAt <= scenario.BusinessTime)
            .OrderBy(x => x.DispatchDueAt).ThenBy(x => x.OperationKey).Take(1000).ToListAsync(ct);
        foreach (var operation in due)
        {
            operation.Status = "dispatched";
            operation.SourceRevision++;
            Emit(db, scenario, operation, "shipment.updated", signingKey, occurredAt: operation.DispatchDueAt);
        }
    }
}
