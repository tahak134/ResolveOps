using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ResolveOps.Commerce.Contracts;

namespace ResolveOps.Simulator;

public static class OperationEndpoints
{
    public static void MapCommerceOperations(this WebApplication app)
    {
        var operations = app.MapGroup("/api/v1/tenants/{tenantId:guid}/operations/{key}");
        operations.MapPost("", Create).AddEndpointFilter(new SimulationFaultFilter("replacement"));
        operations.MapPost("/refund", (Guid tenantId, string key, RefundRequest request, CommerceDbContext db, CancellationToken ct, HttpContext http) =>
            RemedyOperations.Create(tenantId, key, request.OrderReference, request.LineReference, request.Quantity,
                "refund", request.AmountCents, request.ExpectedRevision, RemedyOperations.Hash(new { kind = "refund", request }), null, db, ct, http))
            .AddEndpointFilter(new SimulationFaultFilter("refund"));
        operations.MapPost("/replacement", (Guid tenantId, string key, LineReplacementRequest request, CommerceDbContext db, CancellationToken ct, HttpContext http) =>
            RemedyOperations.Create(tenantId, key, request.OrderReference, request.LineReference, request.Quantity,
                "replacement", 0, request.ExpectedRevision, RemedyOperations.Hash(new { kind = "replacement", request }), null, db, ct, http))
            .AddEndpointFilter(new SimulationFaultFilter("replacement"));
        app.MapGet("/api/v1/tenants/{tenantId:guid}/purchases/{reference}", RemedyOperations.Purchase);
        operations.MapGet("", async Task<IResult> (Guid tenantId, string key, CommerceDbContext db, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockKey(db, tenantId, key, ct);
            var operation = await db.Operations.AsNoTracking().SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.OperationKey == key, ct);
            return operation is null ? Error(404, "operation_not_found") : Results.Ok(Snapshot(operation));
        });
        operations.MapPost("/dispatch", async Task<IResult> (Guid tenantId, string key, CommerceDbContext db, CancellationToken ct, IConfiguration config) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockKey(db, tenantId, key, ct);
            var found = await db.Operations.AsNoTracking().SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.OperationKey == key, ct);
            if (found is null) return Error(404, "operation_not_found");
            var scenario = await SimulationEvents.LockForOrder(db, tenantId, found.OrderReference, ct);
            var operation = await db.Operations.SingleAsync(x => x.TenantId == tenantId && x.OperationKey == key, ct);
            if (operation.Kind != "replacement") return Error(409, "invalid_operation_kind");
            if (operation.Status == "dispatched") return Results.Ok(Snapshot(operation));
            var signingKey = config["Evaluator:SigningKey"];
            if (scenario is not null && !SimulationEvents.CanSign(signingKey)) return Error(503, "simulation_signing_unavailable");
            operation.Status = "dispatched";
            operation.SourceRevision++;
            if (scenario is not null) SimulationEvents.Emit(db, scenario, operation, "shipment.updated", signingKey!);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(Snapshot(operation));
        });
    }

    private static Task<IResult> Create(Guid tenantId, string key, ReplacementRequest request,
        CommerceDbContext db, CancellationToken ct, HttpContext http)
    {
        // Preserve the exact Phase 1 hash format so already-persisted requests still replay.
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            request with { ExpectedDeliveredAt = request.ExpectedDeliveredAt.ToUniversalTime() })));
        return RemedyOperations.Create(tenantId, key, request.OrderReference, "primary", request.Quantity,
            "replacement", 0, null, hash, request, db, ct, http);
    }

    internal static Task<int> LockKey(CommerceDbContext db, Guid tenantId, string key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({tenantId.ToString() + ":" + key}, 0))", ct);

    internal static OperationSnapshot Snapshot(ReplacementOperation operation) => new(operation.Id,
        operation.OperationKey, operation.OrderReference, operation.Sku, operation.Quantity, operation.Status,
        operation.Kind, operation.LineReference, operation.AmountCents);

    internal static IResult Error(int status, string code) => Results.Problem(statusCode: status,
        title: code.Replace('_', ' '), extensions: new Dictionary<string, object?> { ["code"] = code });
}
