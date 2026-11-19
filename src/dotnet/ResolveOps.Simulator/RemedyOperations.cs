using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ResolveOps.Commerce.Contracts;
using static ResolveOps.Simulator.OperationEndpoints;

namespace ResolveOps.Simulator;

internal static class RemedyOperations
{
    internal static async Task<IResult> Create(Guid tenantId, string key, string reference, string lineReference,
        int quantity, string kind, long amountCents, long? expectedRevision, string hash, ReplacementRequest? legacy,
        CommerceDbContext db, CancellationToken ct, HttpContext? http = null)
    {
        if (!ValidSyntax(key, reference, lineReference, quantity, kind, amountCents, expectedRevision, legacy))
            return Error(400, kind == "refund" ? "invalid_refund" : "invalid_replacement");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // One key namespace across kinds and orders; replay precedes current source preconditions.
        await LockKey(db, tenantId, key, ct);
        var existing = await db.Operations.SingleOrDefaultAsync(x => x.TenantId == tenantId && x.OperationKey == key, ct);
        if (existing is not null)
            return existing.RequestHash == hash && existing.Kind == kind
                ? Results.Ok(Snapshot(existing)) : Error(409, "idempotency_conflict");
        var scenario = await SimulationEvents.LockForOrder(db, tenantId, reference, ct);
        var signingKey = http?.RequestServices.GetRequiredService<IConfiguration>()["Evaluator:SigningKey"];
        if (scenario is not null && !SimulationEvents.CanSign(signingKey)) return Error(503, "simulation_signing_unavailable");
        var order = await LockOrder(db, tenantId, reference, ct);
        if (order is null) return Error(404, "order_not_found");
        if (expectedRevision is not null && expectedRevision != order.Revision || order.Revision == long.MaxValue ||
            legacy is not null && (order.Sku != legacy.Sku || order.UnitPriceCents != legacy.ExpectedUnitPriceCents ||
                order.DeliveredAt != legacy.ExpectedDeliveredAt))
            return Error(409, "source_changed");
        IPaidLine? line = lineReference == "primary" ? order : await db.OrderLines.SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.OrderReference == reference && x.Reference == lineReference, ct);
        if (line is null) return Error(404, "line_not_found");
        if (quantity > line.PurchasedQuantity - line.ReplacedQuantity - line.RefundedQuantity)
            return Error(409, "remedy_exhausted");
        var paidCents = (long)quantity * line.UnitPriceCents;
        InventoryItem? inventory = null;
        if (kind == "refund")
        {
            if (amountCents > paidCents) return Error(409, "refund_exceeds_paid");
            line.RefundedQuantity += quantity;
            line.RefundedCents += amountCents;
        }
        else
        {
            var stock = await db.Inventory.FromSqlInterpolated(
                $"SELECT * FROM \"Inventory\" WHERE \"TenantId\" = {tenantId} AND \"Sku\" = {line.Sku} FOR UPDATE")
                .SingleAsync(ct);
            if (stock.AvailableQuantity < quantity) return Error(409, "insufficient_stock");
            if (stock.Revision == long.MaxValue) return Error(409, "source_changed");
            stock.AvailableQuantity -= quantity;
            stock.Revision++;
            inventory = stock;
            line.ReplacedQuantity += quantity;
            amountCents = paidCents;
        }
        order.Revision++;
        var operation = new ReplacementOperation
        {
            TenantId = tenantId,
            OperationKey = key,
            Id = scenario is null ? Guid.NewGuid() : SimulationEvents.Identity(scenario, "operation:" + key),
            RequestHash = hash,
            OrderReference = reference,
            LineReference = lineReference,
            Sku = line.Sku,
            Quantity = quantity,
            Kind = kind,
            AmountCents = amountCents,
            Status = kind == "refund" ? "refunded" : "created",
            CreatedBusinessAt = scenario?.BusinessTime,
            DispatchDueAt = scenario is not null && kind == "replacement"
                ? scenario.BusinessTime.AddSeconds(SimulationEvents.Definition(scenario).DispatchAfterSeconds) : null
        };
        db.Operations.Add(operation);
        if (scenario is not null)
        {
            SimulationEvents.Emit(db, scenario, operation, kind + ".updated", signingKey!);
            if (inventory is not null) SimulationEvents.Emit(db, scenario, operation, "inventory.updated", signingKey!, inventory);
            var responseFault = SimulationEvents.Visit(scenario, kind + ".after_commit_before_response", out var occurrence);
            if (responseFault is not null) SimulationEvents.MarkApplied(scenario, responseFault);
            operation.ResponseFault = responseFault?.Effect;
            operation.ResponseFaultOccurrence = occurrence;
            if (http is not null) http.Items[SimulationFaultFilter.AfterCommitItem] = responseFault?.Effect == "connection_drop";
        }
        await db.SaveChangesAsync(ct);
        if (http is not null && http.Items.TryGetValue(SimulationFaultFilter.BeforeCommitItem, out var rollback) && rollback is true)
        {
            http.Items[SimulationFaultFilter.RollbackAppliedItem] = true;
            return Error(503, "source_unavailable");
        }
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/tenants/{tenantId}/operations/{key}", Snapshot(operation));
    }

    internal static async Task<IResult> Purchase(Guid tenantId, string reference, CommerceDbContext db, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await SimulationEvents.LockForOrder(db, tenantId, reference, ct);
        var order = await LockOrder(db, tenantId, reference, ct);
        if (order is null) return Error(404, "order_not_found");
        var additional = await db.OrderLines.AsNoTracking().Where(x => x.TenantId == tenantId && x.OrderReference == reference)
            .OrderBy(x => x.Reference).Take(100).ToListAsync(ct);
        // One primary plus at most 99 additional lines: never silently truncate an order.
        if (additional.Count == 100) return Error(409, "order_line_limit");
        var lines = new List<(string Reference, IPaidLine Line)> { ("primary", order) };
        lines.AddRange(additional.Select(x => (x.Reference, (IPaidLine)x)));
        var skus = lines.Select(x => x.Line.Sku).Distinct().ToArray();
        var stock = await db.Inventory.AsNoTracking().Where(x => x.TenantId == tenantId && skus.Contains(x.Sku))
            .ToDictionaryAsync(x => x.Sku, x => x.AvailableQuantity, ct);
        return Results.Ok(new PurchaseSnapshot(order.Reference, order.Revision, "USD", order.DeliveredAt,
            lines.Select(x => new PaidLineSnapshot(x.Reference, x.Line.Sku, x.Line.PurchasedQuantity, x.Line.UnitPriceCents,
                x.Line.ReplacedQuantity, x.Line.RefundedQuantity, x.Line.RefundedCents,
                (long)(x.Line.PurchasedQuantity - x.Line.ReplacedQuantity - x.Line.RefundedQuantity) * x.Line.UnitPriceCents,
                stock[x.Line.Sku])).ToArray()));
    }

    private static Task<CommerceOrder?> LockOrder(CommerceDbContext db, Guid tenantId, string reference, CancellationToken ct) =>
        db.Orders.FromSqlInterpolated($"SELECT * FROM \"Orders\" WHERE \"TenantId\" = {tenantId} AND \"Reference\" = {reference} FOR UPDATE")
            .SingleOrDefaultAsync(ct);

    internal static bool ValidSyntax(string key, string? reference, string? lineReference, int quantity, string kind,
        long amountCents, long? expectedRevision, ReplacementRequest? legacy) =>
        SimulationDefinition.ValidKey(key) && ValidReference(reference) && ValidReference(lineReference) && quantity > 0 &&
        !(expectedRevision is <= 0) && (kind != "refund" || amountCents > 0) && (legacy is null || ValidReference(legacy.Sku));

    private static bool ValidReference(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Contains('\0');
    internal static string Hash<T>(T request) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
}
