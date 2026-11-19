using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using static ResolveOps.Simulator.OperationEndpoints;

namespace ResolveOps.Simulator;

internal static class EvaluatorEndpoints
{
    internal static void MapEvaluator(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Evaluator:Enabled")) return;
        var apiKey = app.Configuration["Evaluator:ApiKey"] ?? "";
        var signingKey = app.Configuration["Evaluator:SigningKey"] ?? "";
        if (Encoding.UTF8.GetByteCount(apiKey) < 32 || Encoding.UTF8.GetByteCount(signingKey) < 32 || apiKey == signingKey)
            throw new InvalidOperationException("Evaluator requires distinct API/signing keys of at least 32 bytes.");
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
        var group = app.MapGroup("/internal/evaluator/v1/tenants/{tenantId:guid}/scenarios/{scenarioId:guid}");
        group.AddEndpointFilter(async (context, next) =>
        {
            var header = context.HttpContext.Request.Headers["X-Evaluator-Key"];
            if (header.Count != 1 || header[0] is not string supplied || supplied.Length > 512 ||
                !CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(Encoding.UTF8.GetBytes(supplied))))
                return Error(401, "evaluator_required");
            return await next(context);
        });
        group.MapPut("", Seed);
        group.MapGet("", async Task<IResult> (Guid tenantId, Guid scenarioId, CommerceDbContext db, CancellationToken ct) =>
        {
            var scenario = await db.Scenarios.AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Id == scenarioId, ct);
            return scenario is null ? Error(404, "scenario_not_found") : Results.Ok(View(scenario));
        });
        group.MapPost("/clock", Advance);
        group.MapGet("/events", (Guid tenantId, Guid scenarioId, long? fromSequence, int? limit, CommerceDbContext db, CancellationToken ct) =>
            Events(tenantId, scenarioId, fromSequence ?? 1, limit ?? 100, false, db, ct));
        group.MapGet("/deliveries", (Guid tenantId, Guid scenarioId, long? fromSequence, int? limit, CommerceDbContext db, CancellationToken ct) =>
            Events(tenantId, scenarioId, fromSequence ?? 1, limit ?? 100, true, db, ct));
        group.MapGet("/ledger", Ledger);
        group.MapGet("/faults", async Task<IResult> (Guid tenantId, Guid scenarioId, CommerceDbContext db, CancellationToken ct) =>
        {
            var scenario = await db.Scenarios.AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Id == scenarioId, ct);
            return scenario is null ? Error(404, "scenario_not_found")
                : Results.Ok(new { appliedFaults = SimulationEvents.AppliedFaults(scenario) });
        });
    }

    private static async Task<IResult> Seed(Guid tenantId, Guid scenarioId, ScenarioDefinition definition,
        CommerceDbContext db, CancellationToken ct)
    {
        var canonical = SimulationDefinition.Canonical(definition);
        if (tenantId == Guid.Empty || scenarioId == Guid.Empty || canonical is null) return Error(400, "invalid_scenario");
        var checksum = SimulationDefinition.Hash(canonical);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({tenantId.ToString() + ":scenario:" + scenarioId}, 0))", ct);
        var existing = await db.Scenarios.SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Id == scenarioId, ct);
        if (existing is not null)
            return existing.Checksum == checksum ? Results.Ok(View(existing)) : Error(409, "scenario_conflict");
        var scenario = new SimulationScenario
        {
            TenantId = tenantId,
            Id = scenarioId,
            Seed = definition.Seed,
            Checksum = checksum,
            DefinitionJson = canonical,
            BusinessTime = definition.BusinessTime.ToUniversalTime()
        };
        db.Scenarios.Add(scenario);
        var reference = SimulationDefinition.Reference(scenarioId);
        foreach (var sku in definition.Lines.GroupBy(x => x.Sku))
            db.Inventory.Add(new InventoryItem { TenantId = tenantId, Sku = reference + "-" + sku.Key, AvailableQuantity = sku.First().Stock });
        var primary = definition.Lines.Single(x => x.Reference == "primary");
        db.Orders.Add(new CommerceOrder
        {
            TenantId = tenantId,
            Reference = reference,
            ScenarioId = scenarioId,
            Sku = reference + "-" + primary.Sku,
            PurchasedQuantity = primary.Quantity,
            UnitPriceCents = primary.UnitPriceCents,
            DeliveredAt = scenario.BusinessTime.AddDays(-2)
        });
        foreach (var line in definition.Lines.Where(x => x.Reference != "primary"))
            db.OrderLines.Add(new CommerceOrderLine
            {
                TenantId = tenantId,
                OrderReference = reference,
                Reference = line.Reference,
                Sku = reference + "-" + line.Sku,
                PurchasedQuantity = line.Quantity,
                UnitPriceCents = line.UnitPriceCents
            });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/internal/evaluator/v1/tenants/{tenantId}/scenarios/{scenarioId}", View(scenario));
    }

    private static async Task<IResult> Advance(Guid tenantId, Guid scenarioId, AdvanceClock request, HttpContext http,
        CommerceDbContext db, CancellationToken ct, IConfiguration config)
    {
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (!SimulationDefinition.ValidKey(key) || request.ExpectedVersion <= 0 || request.Seconds is < 1 or > 2592000)
            return Error(400, "invalid_clock_advance");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var scenario = await LockScenario(db, tenantId, scenarioId, ct);
        if (scenario is null) return Error(404, "scenario_not_found");
        var hash = SimulationDefinition.Hash(SimulationDefinition.Serialize(request));
        var existing = await db.ClockCommands.SingleOrDefaultAsync(x => x.TenantId == tenantId && x.ScenarioId == scenarioId && x.Key == key, ct);
        if (existing is not null)
            return existing.Hash == hash ? Results.Content(existing.ResultJson, "application/json") : Error(409, "idempotency_conflict");
        if (scenario.ClockVersion != request.ExpectedVersion || scenario.ClockVersion == long.MaxValue ||
            SimulationDefinition.MaximumTime - scenario.BusinessTime < TimeSpan.FromSeconds(request.Seconds))
            return Error(409, "clock_conflict");
        scenario.BusinessTime = scenario.BusinessTime.AddSeconds(request.Seconds);
        scenario.ClockVersion++;
        await SimulationEvents.DispatchDue(db, scenario, config["Evaluator:SigningKey"]!, ct);
        var result = SimulationDefinition.Serialize(View(scenario));
        db.ClockCommands.Add(new ClockCommand { TenantId = tenantId, ScenarioId = scenarioId, Key = key, Hash = hash, ResultJson = result });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Content(result, "application/json");
    }

    internal static Task<SimulationScenario?> LockScenario(CommerceDbContext db, Guid tenantId, Guid id, CancellationToken ct) =>
        db.Scenarios.FromSqlInterpolated($"SELECT * FROM \"Scenarios\" WHERE \"TenantId\" = {tenantId} AND \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);

    private static async Task<IResult> Events(Guid tenantId, Guid scenarioId, long fromSequence, int limit, bool delivery,
        CommerceDbContext db, CancellationToken ct)
    {
        if (fromSequence < 1 || limit is < 1 or > 100) return Error(400, "invalid_page");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var scenario = await LockScenario(db, tenantId, scenarioId, ct);
        if (scenario is null) return Error(404, "scenario_not_found");
        var rows = await db.SourceEvents.AsNoTracking().Where(x => x.TenantId == tenantId && x.ScenarioId == scenarioId && x.Sequence >= fromSequence)
            .OrderBy(x => x.Sequence).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToArray();
        var entries = delivery ? page.Where(x => x.AvailableAt <= scenario.BusinessTime)
            .SelectMany(x => Enumerable.Repeat(x, x.Copies)).ToArray() : page;
        if (delivery && SimulationEvents.Definition(scenario).ReverseEvents) Array.Reverse(entries);
        return Results.Ok(new
        {
            events = entries.Select(x => new { payload = x.PayloadJson, signature = x.Signature }),
            nextFromSequence = page.Length == 0 ? fromSequence : page[^1].Sequence + 1,
            hasMore = rows.Count > limit
        });
    }

    private static async Task<IResult> Ledger(Guid tenantId, Guid scenarioId, string? afterKey, int? limit,
        CommerceDbContext db, CancellationToken ct)
    {
        var size = limit ?? 100;
        if (size is < 1 or > 100 || afterKey is not null && !SimulationDefinition.ValidKey(afterKey)) return Error(400, "invalid_page");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var scenario = await LockScenario(db, tenantId, scenarioId, ct);
        if (scenario is null) return Error(404, "scenario_not_found");
        var reference = SimulationDefinition.Reference(scenarioId);
        var all = db.Operations.AsNoTracking().Where(x => x.TenantId == tenantId && x.OrderReference == reference);
        var rows = await all.Where(x => afterKey == null || string.Compare(x.OperationKey, afterKey) > 0)
            .OrderBy(x => x.OperationKey).Take(size + 1).ToListAsync(ct);
        return Results.Ok(new
        {
            scenario.BusinessTime,
            count = await all.CountAsync(ct),
            refundedCents = await all.Where(x => x.Kind == "refund").SumAsync(x => x.AmountCents, ct),
            operations = rows.Take(size).Select(Snapshot),
            nextAfterKey = rows.Count == 0 ? afterKey : rows.Take(size).Last().OperationKey,
            hasMore = rows.Count > size
        });
    }

    private static object View(SimulationScenario scenario) => new
    {
        scenario.Id,
        scenario.Seed,
        scenario.Checksum,
        scenario.BusinessTime,
        scenario.ClockVersion,
        orderReference = SimulationDefinition.Reference(scenario.Id)
    };
}
