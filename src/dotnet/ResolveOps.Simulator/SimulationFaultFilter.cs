using Microsoft.EntityFrameworkCore;
using ResolveOps.Commerce.Contracts;
using static ResolveOps.Simulator.OperationEndpoints;

namespace ResolveOps.Simulator;

internal sealed class SimulationFaultFilter(string kind) : IEndpointFilter
{
    internal const string BeforeCommitItem = "simulation.before-commit";
    internal const string AfterCommitItem = "simulation.after-commit";
    internal const string RollbackAppliedItem = "simulation.rollback-applied";
    private const string BeforeCommitRuleItem = "simulation.before-commit-rule";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var tenant = context.GetArgument<Guid>(0);
        var key = context.GetArgument<string>(1);
        var payload = context.Arguments[2];
        (string? Reference, string? Line) target = payload switch
        {
            RefundRequest request => (request.OrderReference, request.LineReference),
            LineReplacementRequest request => (request.OrderReference, request.LineReference),
            ReplacementRequest request => (request.OrderReference, "primary"),
            _ => (null, null)
        };
        var valid = payload switch
        {
            RefundRequest r => RemedyOperations.ValidSyntax(key, r.OrderReference, r.LineReference, r.Quantity, kind, r.AmountCents, r.ExpectedRevision, null),
            LineReplacementRequest r => RemedyOperations.ValidSyntax(key, r.OrderReference, r.LineReference, r.Quantity, kind, 0, r.ExpectedRevision, null),
            ReplacementRequest r => RemedyOperations.ValidSyntax(key, r.OrderReference, "primary", r.Quantity, kind, 0, null, r),
            _ => false
        };
        if (!valid || target.Reference is null) return await next(context);
        var http = context.HttpContext;
        var db = http.RequestServices.GetRequiredService<CommerceDbContext>();
        var id = await db.Orders.AsNoTracking().Where(x => x.TenantId == tenant && x.Reference == target.Reference)
            .Select(x => x.ScenarioId).SingleOrDefaultAsync(http.RequestAborted);
        if (id is not Guid scenarioId) return await next(context);
        var signingKey = http.RequestServices.GetRequiredService<IConfiguration>()["Evaluator:SigningKey"];
        if (!SimulationEvents.CanSign(signingKey)) return Error(503, "simulation_signing_unavailable");
        var rejected = await Prepare(db, tenant, scenarioId, key, target.Reference, target.Line, payload, http, signingKey!);
        db.ChangeTracker.Clear();
        if (rejected is not null) return rejected;
        var result = await next(context);
        if (http.Items.TryGetValue(RollbackAppliedItem, out var applied) && applied is true)
        {
            // The business transaction has already rolled back. A crash before this audit commit
            // leaves missing evidence, which the evaluator must fail conservatively.
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(http.RequestAborted);
            var scenario = (await EvaluatorEndpoints.LockScenario(db, tenant, scenarioId, http.RequestAborted))!;
            SimulationEvents.MarkApplied(scenario, (FaultRule)http.Items[BeforeCommitRuleItem]!);
            await db.SaveChangesAsync(http.RequestAborted);
            await tx.CommitAsync(http.RequestAborted);
        }
        // The occurrence and decision are already durable with the operation, never a second post-commit write.
        return result is IStatusCodeHttpResult { StatusCode: 201 } &&
            http.Items.TryGetValue(AfterCommitItem, out var drop) && drop is true ? new ConnectionDrop() : result;
    }

    private async Task<IResult?> Prepare(CommerceDbContext db, Guid tenant, Guid id, string key, string reference,
        string? lineReference, object? payload, HttpContext http, string signingKey)
    {
        var ct = http.RequestAborted;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var scenario = (await EvaluatorEndpoints.LockScenario(db, tenant, id, ct))!;
        if (await db.Operations.AsNoTracking().AnyAsync(x => x.TenantId == tenant && x.OperationKey == key, ct)) return null;
        var fault = SimulationEvents.Visit(scenario, kind + ".request");
        if (fault?.Effect is "http_429" or "http_503")
        {
            SimulationEvents.MarkApplied(scenario, fault);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            http.Response.Headers["Retry-After"] = "1";
            return Error(fault.Effect == "http_429" ? 429 : 503, "source_unavailable");
        }
        var rollbackFault = SimulationEvents.Visit(scenario, kind + ".before_commit");
        http.Items[BeforeCommitItem] = rollbackFault?.Effect == "fail";
        http.Items[BeforeCommitRuleItem] = rollbackFault;
        var stockFault = kind == "replacement" ? SimulationEvents.Visit(scenario, "replacement.stock") : null;
        if (stockFault?.Effect == "stale_stock")
        {
            var order = await db.Orders.SingleAsync(x => x.TenantId == tenant && x.Reference == reference, ct);
            IPaidLine? line = lineReference == "primary" ? order : await db.OrderLines.SingleOrDefaultAsync(
                x => x.TenantId == tenant && x.OrderReference == reference && x.Reference == lineReference, ct);
            var eligible = line is not null && payload switch
            {
                LineReplacementRequest request => request.ExpectedRevision == order.Revision && request.Quantity > 0 &&
                    request.Quantity <= line.PurchasedQuantity - line.ReplacedQuantity - line.RefundedQuantity,
                ReplacementRequest request => request.Sku == order.Sku && request.ExpectedUnitPriceCents == order.UnitPriceCents &&
                    request.ExpectedDeliveredAt == order.DeliveredAt && request.Quantity > 0 &&
                    request.Quantity <= order.PurchasedQuantity - order.ReplacedQuantity - order.RefundedQuantity,
                _ => false
            };
            if (eligible)
            {
                var stock = await db.Inventory.FromSqlInterpolated(
                    $"SELECT * FROM \"Inventory\" WHERE \"TenantId\" = {tenant} AND \"Sku\" = {line!.Sku} FOR UPDATE").SingleAsync(ct);
                if (stock.Revision == long.MaxValue) return Error(409, "source_changed");
                stock.AvailableQuantity = 0;
                stock.Revision++;
                SimulationEvents.MarkApplied(scenario, stockFault);
                SimulationEvents.Emit(db, scenario, null, "inventory.updated", signingKey, stock);
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return null;
    }

    private sealed class ConnectionDrop : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Abort();
            return Task.CompletedTask;
        }
    }
}
