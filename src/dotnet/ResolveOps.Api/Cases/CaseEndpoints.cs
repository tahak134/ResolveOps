using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ResolveOps.Api.Persistence;

namespace ResolveOps.Api.Cases;

public static class CaseEndpoints
{
    public static void MapCaseEndpoints(this WebApplication app)
    {
        var cases = app.MapGroup("/api/v1/tenants/{tenantId:guid}/cases");
        cases.MapPost("", CreateCase);
        cases.MapGet("/{caseId:guid}", GetCase);
        cases.MapGet("/{caseId:guid}/timeline", GetTimeline);
    }

    private static async Task<IResult> CreateCase(
        Guid tenantId, CreateCaseRequest request, HttpRequest http,
        CaseDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!await db.Tenants.AnyAsync(x => x.Id == tenantId, cancellationToken))
            return Error(404, "tenant_not_found", "Tenant not found");
        var key = http.Headers["Idempotency-Key"].ToString();
        if (!Regex.IsMatch(key, "^[A-Za-z0-9._:-]{1,128}$"))
            return Error(400, "invalid_idempotency_key", "Supply a valid Idempotency-Key header");

        var goal = request.Goal?.Trim();
        var order = request.OrderReference?.Trim();
        if (string.IsNullOrWhiteSpace(goal) || goal.Length > 4000 || goal.Contains('\0') ||
            string.IsNullOrWhiteSpace(order) || order.Length > 128 || order.Contains('\0'))
            return Error(400, "invalid_case", "Goal and order reference must be within their length limits");
        if (request.WorkflowKind != "damaged_item_replacement")
            return Error(400, "unsupported_workflow", "This slice supports damaged_item_replacement only");

        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { Goal = goal, OrderReference = order, request.WorkflowKind })));
        var existing = await db.Cases.AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.CreationKey == key, cancellationToken);
        if (existing is not null)
            return Replay(existing, hash);

        var customerCase = new CustomerCase
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Goal = goal,
            OrderReference = order,
            WorkflowKind = request.WorkflowKind,
            CreatedAt = clock.GetUtcNow(),
            CreationKey = key,
            CreationHash = hash
        };
        db.Cases.Add(customerCase);
        db.AuditEvents.Add(new CaseAuditEvent
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CaseId = customerCase.Id,
            Sequence = 1,
            EventType = "case.created",
            OccurredAt = customerCase.CreatedAt
        });
        try
        {
            // EF commits the case and its audit event in one transaction.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "IX_Cases_TenantId_CreationKey"
            })
        {
            // A concurrent request won; its whole case/audit transaction is authoritative.
            db.ChangeTracker.Clear();
            existing = await db.Cases.AsNoTracking().SingleAsync(
                x => x.TenantId == tenantId && x.CreationKey == key, cancellationToken);
            return Replay(existing, hash);
        }
        return Results.Created($"/api/v1/tenants/{tenantId}/cases/{customerCase.Id}", CaseResponse.From(customerCase));
    }

    private static async Task<IResult> GetCase(
        Guid tenantId, Guid caseId, CaseDbContext db, CancellationToken cancellationToken)
    {
        var customerCase = await db.Cases.AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.Id == caseId, cancellationToken);
        return customerCase is null
            ? Error(404, "case_not_found", "Case not found")
            : Results.Ok(CaseResponse.From(customerCase));
    }

    private static async Task<IResult> GetTimeline(
        Guid tenantId, Guid caseId, long? afterSequence, int? limit,
        HttpResponse response, CaseDbContext db, CancellationToken cancellationToken)
    {
        if (!CaseHistoryPaging.Valid(afterSequence, limit)) return Error(400, "invalid_page", "Invalid history page bounds");
        if (!await db.Cases.AnyAsync(x => x.TenantId == tenantId && x.Id == caseId, cancellationToken))
            return Error(404, "case_not_found", "Case not found");
        var pageSize = limit ?? 100;
        var after = afterSequence ?? 0;
        var events = await db.AuditEvents.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CaseId == caseId && x.Sequence > after)
            .OrderBy(x => x.Sequence).Take(pageSize + 1)
            .Select(x => new { x.Id, x.Sequence, x.EventType, x.OccurredAt, x.Reason, x.ReferenceId })
            .ToListAsync(cancellationToken);
        var hasMore = events.Count > pageSize;
        if (hasMore) events.RemoveAt(events.Count - 1);
        CaseHistoryPaging.SetHeaders(response, hasMore, events.LastOrDefault()?.Sequence ?? 0);
        return Results.Ok(events);
    }

    private static IResult Replay(CustomerCase existing, string hash) => existing.CreationHash == hash
        ? Results.Ok(CaseResponse.From(existing))
        : Error(409, "idempotency_conflict", "The key was already used for a different case request");

    private static IResult Error(int status, string code, string title) =>
        Results.Problem(statusCode: status, title: title,
            extensions: new Dictionary<string, object?> { ["code"] = code });
}

public sealed record CreateCaseRequest(string? Goal, string? OrderReference, string? WorkflowKind);

public sealed record CaseResponse(
    Guid Id, Guid TenantId, string Goal, string OrderReference, string WorkflowKind,
    string Status, long Version, DateTimeOffset CreatedAt)
{
    public static CaseResponse From(CustomerCase customerCase) => new(
        customerCase.Id, customerCase.TenantId, customerCase.Goal, customerCase.OrderReference,
        customerCase.WorkflowKind, customerCase.Status, customerCase.Version, customerCase.CreatedAt);
}
