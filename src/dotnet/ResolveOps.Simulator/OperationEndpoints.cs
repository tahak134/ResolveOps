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
        operations.MapPost("", Create);
        operations.MapGet("", async Task<IResult> (Guid tenantId, string key, CommerceDbContext db, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockKey(db, tenantId, key, ct);
            var operation = await db.Operations.AsNoTracking().SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.OperationKey == key, ct);
            return operation is null ? Error(404, "operation_not_found") : Results.Ok(Snapshot(operation));
        });
        operations.MapPost("/dispatch", async Task<IResult> (Guid tenantId, string key, CommerceDbContext db, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockKey(db, tenantId, key, ct);
            var operation = await db.Operations.SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.OperationKey == key, ct);
            if (operation is null) return Error(404, "operation_not_found");
            operation.Status = "dispatched";
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(Snapshot(operation));
        });
    }

    private static async Task<IResult> Create(Guid tenantId, string key, ReplacementRequest request,
        CommerceDbContext db, CancellationToken ct)
    {
        if (key.Length > 128 || !Regex.IsMatch(key, "^[A-Za-z0-9._:-]{1,128}$") ||
            string.IsNullOrWhiteSpace(request.OrderReference) || request.OrderReference.Length > 128 ||
            request.OrderReference.Contains('\0') || string.IsNullOrWhiteSpace(request.Sku) ||
            request.Sku.Length > 128 || request.Sku.Contains('\0') || request.Quantity <= 0)
            return Error(400, "invalid_replacement");
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            request with { ExpectedDeliveredAt = request.ExpectedDeliveredAt.ToUniversalTime() })));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Serialize the key independently of the order; changed payloads cannot race on another order.
        await LockKey(db, tenantId, key, ct);
        var existing = await db.Operations.SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.OperationKey == key, ct);
        if (existing is not null)
            return existing.RequestHash == hash ? Results.Ok(Snapshot(existing)) : Error(409, "idempotency_conflict");

        var order = await db.Orders.FromSqlInterpolated(
            $"SELECT * FROM \"Orders\" WHERE \"TenantId\" = {tenantId} AND \"Reference\" = {request.OrderReference} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (order is null) return Error(404, "order_not_found");
        if (order.Sku != request.Sku || order.UnitPriceCents != request.ExpectedUnitPriceCents ||
            order.DeliveredAt != request.ExpectedDeliveredAt)
            return Error(409, "source_changed");
        if (request.Quantity > order.PurchasedQuantity - order.ReplacedQuantity)
            return Error(409, "remedy_exhausted");
        var stock = await db.Inventory.FromSqlInterpolated(
            $"SELECT * FROM \"Inventory\" WHERE \"TenantId\" = {tenantId} AND \"Sku\" = {order.Sku} FOR UPDATE")
            .SingleAsync(ct);
        if (stock.AvailableQuantity < request.Quantity) return Error(409, "insufficient_stock");

        stock.AvailableQuantity -= request.Quantity;
        order.ReplacedQuantity += request.Quantity;
        var operation = new ReplacementOperation
        {
            TenantId = tenantId,
            OperationKey = key,
            Id = Guid.NewGuid(),
            RequestHash = hash,
            OrderReference = request.OrderReference,
            Sku = request.Sku,
            Quantity = request.Quantity
        };
        db.Operations.Add(operation);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/tenants/{tenantId}/operations/{key}", Snapshot(operation));
    }

    private static Task<int> LockKey(CommerceDbContext db, Guid tenantId, string key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({tenantId.ToString() + ":" + key}, 0))", ct);

    private static OperationSnapshot Snapshot(ReplacementOperation operation) => new(operation.Id,
        operation.OperationKey, operation.OrderReference, operation.Sku, operation.Quantity, operation.Status);

    private static IResult Error(int status, string code) => Results.Problem(statusCode: status,
        title: code.Replace('_', ' '), extensions: new Dictionary<string, object?> { ["code"] = code });
}
