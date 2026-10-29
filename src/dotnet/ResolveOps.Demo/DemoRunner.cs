using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ResolveOps.Api.Persistence;
using ResolveOps.Simulator;

namespace ResolveOps.Demo;

public sealed class DemoRunner(CommerceDbContext source, CaseDbContext core,
    HttpClient api, HttpClient commerce, TimeProvider clock)
{
    public async Task<DemoReport> RunAsync(bool seedOnly, CancellationToken ct = default)
    {
        var tenant = CaseDbContext.NorthstarTenantId;
        var root = $"/api/v1/tenants/{tenant}";
        var reference = $"phase1-{Guid.NewGuid():N}";
        // Fresh synthetic fixture only. Never refill stock, reuse a paid unit, or reset existing data.
        source.Inventory.Add(new InventoryItem { TenantId = tenant, Sku = reference, AvailableQuantity = 3 });
        source.Orders.Add(new CommerceOrder
        {
            TenantId = tenant,
            Reference = reference,
            Sku = reference,
            PurchasedQuantity = 1,
            UnitPriceCents = 12500,
            DeliveredAt = clock.GetUtcNow().AddDays(-2)
        });
        await source.SaveChangesAsync(ct);
        var created = await Call(api, HttpMethod.Post, $"{root}/cases", HttpStatusCode.Created, new
        {
            goal = "Replace the damaged synthetic kettle",
            orderReference = reference,
            workflowKind = "damaged_item_replacement"
        }, $"{reference}:case", ct);
        var caseId = created.GetProperty("id").GetGuid();
        var path = $"{root}/cases/{caseId}";
        await Call(api, HttpMethod.Post, $"{path}/messages", HttpStatusCode.Created, new
        {
            body = "Synthetic customer confirms the kettle arrived damaged.",
            origin = "customer_reply",
            expectedVersion = 1
        }, $"{reference}:message", ct);
        await Call(api, HttpMethod.Post, $"{path}/workflow/commands", HttpStatusCode.OK, new
        {
            action = "start_investigation",
            reason = "Review the synthetic damage request.",
            expectedVersion = 2
        }, $"{reference}:investigate", ct);
        var proposal = await Call(api, HttpMethod.Post, $"{path}/replacement/propose", HttpStatusCode.Created, new { quantity = 1 }, ct: ct);
        var proposalId = proposal.GetProperty("id").GetGuid();
        var hash = proposal.GetProperty("canonicalHash").GetString()!;
        Check(proposal.GetProperty("totalCents").GetInt64() == 12500 &&
            proposal.GetProperty("state").GetString() == "awaiting_approval", "canonical proposal requires approval");
        var blocked = await Call(api, HttpMethod.Post, $"{path}/replacement/execute", HttpStatusCode.Conflict, ct: ct);
        Check(blocked.GetProperty("code").GetString() == "approval_required", "execution blocked before approval");
        Check(!await core.ActionIntents.AnyAsync(x => x.TenantId == tenant && x.ProposalId == proposalId, ct), "no pre-approval intent");
        if (seedOnly)
        {
            var stock = await source.Inventory.AsNoTracking().SingleAsync(x => x.TenantId == tenant && x.Sku == reference, ct);
            Check(stock.AvailableQuantity == 3, "seed does not consume stock");
            return new DemoReport(caseId, new Uri(api.BaseAddress!, path).AbsoluteUri, reference, proposalId,
                hash, "awaiting_approval", null, null, null, 3, stock.AvailableQuantity, 0, 0);
        }

        var approval = await Call(api, HttpMethod.Post, $"{path}/replacement/approve", HttpStatusCode.OK, new { approver = "local-approver" }, ct: ct);
        Check(approval.GetProperty("canonicalHash").GetString() == hash, "approval binds canonical hash");
        var action = await Call(api, HttpMethod.Post, $"{path}/replacement/execute", HttpStatusCode.OK, ct: ct);
        var intentId = action.GetProperty("id").GetGuid();
        var externalId = action.GetProperty("externalId").GetGuid();
        var key = action.GetProperty("operationKey").GetString()!;
        Check(key == $"replacement:{intentId:N}", "stable key derives from the persisted intent");
        var replay = await Call(api, HttpMethod.Post, $"{path}/replacement/execute", HttpStatusCode.OK, ct: ct);
        Check(replay.GetProperty("id").GetGuid() == intentId && replay.GetProperty("externalId").GetGuid() == externalId &&
            replay.GetProperty("attemptCount").GetInt32() == 1, "execution replay reuses the original result");
        await Call(api, HttpMethod.Post, $"{path}/replacement/reconcile", HttpStatusCode.OK, ct: ct);
        var waiting = await Call(api, HttpMethod.Get, path, HttpStatusCode.OK, ct: ct);
        Check(waiting.GetProperty("status").GetString() == "awaiting_external", "creation alone does not resolve a case");
        await Call(commerce, HttpMethod.Post, $"{root}/operations/{key}/dispatch", HttpStatusCode.OK, ct: ct);
        await Call(api, HttpMethod.Post, $"{path}/replacement/reconcile", HttpStatusCode.OK, ct: ct);
        await Call(api, HttpMethod.Post, $"{path}/replacement/reconcile", HttpStatusCode.OK, ct: ct);
        var resolved = await Call(api, HttpMethod.Get, path, HttpStatusCode.OK, ct: ct);
        Check(resolved.GetProperty("status").GetString() == "resolved", "source-confirmed dispatch resolves the case");

        source.ChangeTracker.Clear();
        var order = await source.Orders.AsNoTracking().SingleAsync(x => x.TenantId == tenant && x.Reference == reference, ct);
        var inventory = await source.Inventory.AsNoTracking().SingleAsync(x => x.TenantId == tenant && x.Sku == reference, ct);
        var operation = await source.Operations.AsNoTracking().SingleAsync(x => x.TenantId == tenant && x.OperationKey == key, ct);
        var persisted = await core.ActionIntents.AsNoTracking().SingleAsync(x => x.TenantId == tenant && x.Id == intentId, ct);
        var attempts = await core.ActionAttempts.AsNoTracking().Where(x => x.TenantId == tenant && x.IntentId == intentId).ToListAsync(ct);
        var boundApproval = await core.Approvals.AsNoTracking().SingleAsync(x => x.TenantId == tenant && x.ProposalId == proposalId, ct);
        Check(order.ReplacedQuantity == 1 && inventory.AvailableQuantity == 2 && operation.Id == externalId &&
            operation.Status == "dispatched", "authoritative source state has exactly one replacement effect");
        Check(persisted.State == "succeeded" && persisted.ExternalId == externalId && persisted.SourceStatus == "dispatched" &&
            attempts.Count == 1 && attempts[0].Outcome == "succeeded" && attempts[0].FinishedAt is not null,
            "core result and completed attempt are persisted");
        Check(boundApproval.CanonicalHash == hash, "persisted approval binding");
        Check(await core.AuditEvents.CountAsync(x => x.TenantId == tenant && x.CaseId == caseId &&
            x.EventType == "replacement.dispatched", ct) == 1, "reconciliation does not duplicate dispatch audit");
        return new DemoReport(caseId, new Uri(api.BaseAddress!, path).AbsoluteUri, reference, proposalId,
            hash, "resolved", intentId, externalId, key, 3, inventory.AvailableQuantity, order.ReplacedQuantity, attempts.Count);
    }

    private static async Task<JsonElement> Call(HttpClient client, HttpMethod method, string path,
        HttpStatusCode expected, object? body = null, string? key = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        using var response = await client.SendAsync(request, ct);
        Check(response.StatusCode == expected, $"{method} {path}: expected {(int)expected}, received {(int)response.StatusCode}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private static void Check(bool valid, string invariant)
    {
        if (!valid) throw new InvalidOperationException($"Phase 1 acceptance failed: {invariant}.");
    }
}

public sealed record DemoReport(Guid CaseId, string CaseUrl, string OrderReference, Guid ProposalId,
    string CanonicalHash, string Status, Guid? IntentId, Guid? ExternalId, string? OperationKey,
    int InitialStock, int FinalStock, int ReplacedQuantity, int AttemptCount);
