using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ResolveOps.Api.Persistence;
using ResolveOps.Commerce.Contracts;
using static ResolveOps.Api.Cases.CaseMutations;

namespace ResolveOps.Api.Replacements;

public static class ReplacementEndpoints
{
    public static void MapReplacementEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/tenants/{tenantId:guid}/cases/{caseId:guid}/replacement");
        group.MapPost("/propose", Propose);
        group.MapPost("/execute", Execute);
        group.MapPost("/approve", Approve);
        group.MapPost("/reconcile", Reconcile);
        group.MapGet("", async Task<IResult> (Guid tenantId, Guid caseId, CaseDbContext db, CancellationToken ct) =>
        {
            var proposal = await db.Proposals.AsNoTracking().SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.CaseId == caseId, ct);
            if (proposal is null) return Error(404, "proposal_not_found");
            var action = await db.ActionIntents.AsNoTracking().SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ProposalId == proposal.Id, ct);
            var approval = await db.Approvals.AsNoTracking().SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ProposalId == proposal.Id, ct);
            return Results.Ok(new { proposal = ProposalResponse(proposal), approval, action = action is null ? null : ActionView(action) });
        });
    }

    private static async Task<IResult> Approve(Guid tenantId, Guid caseId, ApproveReplacement request,
        CaseDbContext db, TimeProvider clock, CancellationToken ct)
    {
        // The whole application refuses hosted environments. Replace this shortcut with P03 sessions/RBAC.
        if (request.Approver != "local-approver") return Error(403, "invalid_local_approver");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var customerCase = await LockCase(db, tenantId, caseId, ct);
        if (customerCase is null) return Error(404, "case_not_found");
        var proposal = await db.Proposals.SingleOrDefaultAsync(x => x.TenantId == tenantId && x.CaseId == caseId, ct);
        if (proposal is null) return Error(404, "proposal_not_found");
        if (clock.GetUtcNow() >= proposal.ExpiresAt) return Error(409, "proposal_expired");
        var existing = await db.Approvals.SingleOrDefaultAsync(x => x.TenantId == tenantId && x.ProposalId == proposal.Id, ct);
        if (existing is not null) return Results.Ok(existing);
        if (proposal.State != "awaiting_approval" || customerCase.Status != "awaiting_approval")
            return Error(409, "invalid_transition");
        var approval = new ReplacementApproval
        {
            TenantId = tenantId,
            ProposalId = proposal.Id,
            CanonicalHash = proposal.CanonicalHash,
            Approver = request.Approver,
            ApprovedAt = clock.GetUtcNow(),
            ExpiresAt = proposal.ExpiresAt
        };
        db.Approvals.Add(approval);
        proposal.State = "ready";
        customerCase.Status = "open";
        Audit(db, customerCase, "replacement.approved", clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(approval);
    }

    private static async Task<IResult> Reconcile(Guid tenantId, Guid caseId,
        CaseDbContext db, CommerceClient commerce, TimeProvider clock, CancellationToken ct)
    {
        var proposal = await db.Proposals.AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.CaseId == caseId, ct);
        if (proposal is null) return Error(404, "proposal_not_found");
        var intent = await db.ActionIntents.AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.ProposalId == proposal.Id, ct);
        if (intent is null) return Error(404, "action_not_found");
        if (intent.State == "executing") return ActionResponse(intent);
        OperationSnapshot? operation;
        try
        {
            operation = await commerce.GetOperation(tenantId, intent.OperationKey, ct);
            if (operation is null) return Error(503, "source_operation_unconfirmed");
            ValidateOperation(proposal, intent, operation);
        }
        catch (Exception exception) when (IsTransportError(exception)) { return Error(503, "dependency_unavailable"); }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var customerCase = (await LockCase(db, tenantId, caseId, ct))!;
        intent = await db.ActionIntents.SingleAsync(x => x.TenantId == tenantId && x.Id == intent.Id, ct);
        if (intent.State == "executing") return ActionResponse(intent);
        // Never regress a verified dispatched result because an older status read completed later.
        if (intent.SourceStatus != "dispatched" && (intent.State != "succeeded" || intent.SourceStatus != operation.Status))
        {
            intent.State = "succeeded";
            intent.ExternalId = operation.Id;
            intent.SourceStatus = operation.Status;
            intent.LastErrorCode = null;
            customerCase.Status = operation.Status == "dispatched" ? "resolved" : "awaiting_external";
            Audit(db, customerCase, operation.Status == "dispatched" ? "replacement.dispatched" : "replacement.reconciled", clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return ActionResponse(intent);
    }

    private static async Task<IResult> Propose(Guid tenantId, Guid caseId, ProposeReplacement request,
        CaseDbContext db, CommerceClient commerce, TimeProvider clock, CancellationToken ct)
    {
        var customerCase = await db.Cases.AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.Id == caseId, ct);
        if (customerCase is null) return Error(404, "case_not_found");
        if (request.Quantity <= 0) return Error(400, "invalid_quantity");
        var existing = await db.Proposals.AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.CaseId == caseId, ct);
        if (existing is not null) return ReplayProposal(existing, request.Quantity);

        OrderSnapshot? order;
        try { order = await commerce.GetOrder(tenantId, customerCase.OrderReference, ct); }
        catch (Exception exception) when (IsTransportError(exception)) { return Error(503, "dependency_unavailable"); }
        if (order is null) return Error(404, "order_not_found");
        var now = clock.GetUtcNow();
        var error = ReplacementPolicy.Validate(tenantId, order, request.Quantity, now);
        if (error is not null) return Error(409, error);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        customerCase = await LockCase(db, tenantId, caseId, ct);
        if (customerCase is null) return Error(404, "case_not_found");
        existing = await db.Proposals.SingleOrDefaultAsync(x => x.TenantId == tenantId && x.CaseId == caseId, ct);
        if (existing is not null) return ReplayProposal(existing, request.Quantity);
        if (customerCase.Status is not ("open" or "investigating")) return Error(409, "invalid_transition");
        var total = (long)order.UnitPriceCents * request.Quantity;
        var proposal = new ReplacementProposal
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CaseId = caseId,
            OrderReference = customerCase.OrderReference,
            Sku = order.Sku,
            Quantity = request.Quantity,
            UnitPriceCents = order.UnitPriceCents,
            TotalCents = total,
            DeliveredAt = order.DeliveredAt,
            PolicyVersion = ReplacementPolicy.Version,
            ExpiresAt = now.AddMinutes(15),
            State = ReplacementPolicy.NeedsApproval(total) ? "awaiting_approval" : "ready"
        };
        proposal.CanonicalHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            tenantId,
            caseId,
            proposal.OrderReference,
            proposal.Sku,
            proposal.Quantity,
            proposal.UnitPriceCents,
            proposal.DeliveredAt,
            proposal.PolicyVersion
        })));
        db.Proposals.Add(proposal);
        if (proposal.State == "awaiting_approval") customerCase.Status = "awaiting_approval";
        Audit(db, customerCase, "replacement.proposed", now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/tenants/{tenantId}/cases/{caseId}/replacement", ProposalResponse(proposal));
    }

    private static async Task<IResult> Execute(Guid tenantId, Guid caseId,
        CaseDbContext db, CommerceClient commerce, TimeProvider clock, CancellationToken ct)
    {
        ReplacementProposal proposal;
        ActionIntent intent;
        ActionAttempt attempt;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var customerCase = await LockCase(db, tenantId, caseId, ct);
            if (customerCase is null) return Error(404, "case_not_found");
            proposal = (await db.Proposals.SingleOrDefaultAsync(x => x.TenantId == tenantId && x.CaseId == caseId, ct))!;
            if (proposal is null) return Error(404, "proposal_not_found");
            var existing = await db.ActionIntents.SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ProposalId == proposal.Id, ct);
            var now = clock.GetUtcNow();
            if (existing is not null)
            {
                if (existing.State is "succeeded" or "rejected") return ActionResponse(existing);
                if (existing.LeaseUntil > now) return ActionResponse(existing);
                // A crashed trigger may have committed at the source. Reclaim only with the original key.
                if (existing.CurrentAttemptId is Guid priorId)
                {
                    var prior = await db.ActionAttempts.SingleAsync(x => x.TenantId == tenantId && x.Id == priorId, ct);
                    prior.Outcome = "unknown";
                    prior.ErrorCode = "lease_expired";
                    prior.FinishedAt = now;
                }
                intent = existing;
            }
            else
            {
                var error = await AuthorityError(db, proposal, now, ct);
                if (error is not null) return Error(409, error);
                if (customerCase.Status is not ("open" or "investigating")) return Error(409, "invalid_transition");
                var id = Guid.NewGuid();
                intent = new ActionIntent
                {
                    Id = id,
                    TenantId = tenantId,
                    ProposalId = proposal.Id,
                    OperationKey = $"replacement:{id:N}"
                };
                db.ActionIntents.Add(intent);
            }
            attempt = new ActionAttempt
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                IntentId = intent.Id,
                Number = ++intent.AttemptCount,
                StartedAt = now
            };
            intent.State = "executing";
            intent.CurrentAttemptId = attempt.Id;
            intent.LeaseUntil = now.AddSeconds(30);
            db.ActionAttempts.Add(attempt);
            customerCase.Status = "executing";
            Audit(db, customerCase, "replacement.execution_started", now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        // No core transaction is open during HTTP. Finish durably even if the caller disconnects.
        OperationSnapshot? operation = null;
        string? failure = null;
        var state = "succeeded";
        try
        {
            operation = await commerce.GetOperation(tenantId, intent.OperationKey, CancellationToken.None);
            if (operation is null)
            {
                var authorityError = await AuthorityError(db, proposal, clock.GetUtcNow(), CancellationToken.None);
                if (authorityError is not null) throw new CommerceRejection(authorityError);
                var order = await commerce.GetOrder(tenantId, proposal.OrderReference, CancellationToken.None)
                    ?? throw new CommerceRejection("order_not_found");
                var error = ReplacementPolicy.Validate(tenantId, order, proposal.Quantity, clock.GetUtcNow());
                if (error is not null) throw new CommerceRejection(error);
                if (order.Sku != proposal.Sku || order.UnitPriceCents != proposal.UnitPriceCents || order.DeliveredAt != proposal.DeliveredAt)
                    throw new CommerceRejection("source_changed");
                operation = await commerce.Create(tenantId, intent.OperationKey, new ReplacementRequest(
                    proposal.OrderReference, proposal.Sku, proposal.Quantity, proposal.UnitPriceCents, proposal.DeliveredAt), CancellationToken.None);
            }
            ValidateOperation(proposal, intent, operation);
        }
        catch (CommerceRejection exception)
        {
            state = "rejected";
            failure = exception.Code;
            if (attempt.Number > 1)
            {
                // A prior request can commit after the first not-found read. Its effect may itself
                // explain failed revalidation. Never turn that uncertainty into a terminal rejection.
                state = "unknown";
                failure = "action_outcome_unknown";
                try
                {
                    var confirmed = await commerce.GetOperation(tenantId, intent.OperationKey, CancellationToken.None);
                    if (confirmed is not null)
                    {
                        ValidateOperation(proposal, intent, confirmed);
                        operation = confirmed;
                        state = "succeeded";
                        failure = null;
                    }
                }
                catch (Exception lookupError) when (IsTransportError(lookupError) || lookupError is CommerceRejection)
                {
                    // No definitive source result yet; retain the original intent for reconciliation.
                }
            }
        }
        catch (Exception exception) when (IsTransportError(exception)) { state = "unknown"; failure = "action_outcome_unknown"; }

        db.ChangeTracker.Clear();
        await using var completion = await db.Database.BeginTransactionAsync();
        var lockedCase = (await LockCase(db, tenantId, caseId, CancellationToken.None))!;
        intent = await db.ActionIntents.SingleAsync(x => x.TenantId == tenantId && x.Id == intent.Id);
        if (intent.CurrentAttemptId != attempt.Id) return ActionResponse(intent);
        attempt = await db.ActionAttempts.SingleAsync(x => x.TenantId == tenantId && x.Id == attempt.Id);
        intent.State = state;
        intent.LastErrorCode = failure;
        intent.LeaseUntil = null;
        intent.CurrentAttemptId = null;
        if (state == "succeeded")
        {
            intent.ExternalId = operation!.Id;
            intent.SourceStatus = operation.Status;
        }
        attempt.Outcome = state;
        attempt.ErrorCode = failure;
        attempt.FinishedAt = clock.GetUtcNow();
        lockedCase.Status = state == "rejected" ? "escalated" :
            intent.SourceStatus == "dispatched" ? "resolved" : "awaiting_external";
        Audit(db, lockedCase, $"replacement.{(state == "succeeded" ? intent.SourceStatus : state)}", clock.GetUtcNow());
        await db.SaveChangesAsync();
        await completion.CommitAsync();
        return ActionResponse(intent);
    }

    private static async Task<string?> AuthorityError(CaseDbContext db, ReplacementProposal proposal,
        DateTimeOffset now, CancellationToken ct)
    {
        if (proposal.PolicyVersion != ReplacementPolicy.Version) return "stale_policy";
        if (now >= proposal.ExpiresAt) return "proposal_expired";
        if (!ReplacementPolicy.NeedsApproval(proposal.TotalCents)) return null;
        var approval = await db.Approvals.AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == proposal.TenantId && x.ProposalId == proposal.Id, ct);
        if (approval is null) return "approval_required";
        return approval.ExpiresAt <= now || approval.CanonicalHash != proposal.CanonicalHash ? "approval_expired" : null;
    }

    private static void ValidateOperation(ReplacementProposal proposal, ActionIntent intent, OperationSnapshot operation)
    {
        if (operation.Id == Guid.Empty || operation.OperationKey != intent.OperationKey ||
            operation.Kind != "replacement" || operation.LineReference != "primary" ||
            (intent.ExternalId is Guid externalId && externalId != operation.Id) ||
            operation.OrderReference != proposal.OrderReference || operation.Sku != proposal.Sku ||
            operation.Quantity != proposal.Quantity || operation.Status is not ("created" or "dispatched"))
            throw new JsonException("Commerce result does not match the durable intent.");
    }

    private static bool IsTransportError(Exception exception) =>
        exception is HttpRequestException or OperationCanceledException or JsonException;

    private static object ProposalResponse(ReplacementProposal proposal) => new
    {
        proposal.Id,
        proposal.CaseId,
        proposal.OrderReference,
        proposal.Sku,
        proposal.Quantity,
        proposal.UnitPriceCents,
        proposal.TotalCents,
        currency = "USD",
        proposal.CanonicalHash,
        proposal.PolicyVersion,
        proposal.State,
        proposal.ExpiresAt
    };

    private static IResult ReplayProposal(ReplacementProposal proposal, int quantity) => proposal.Quantity == quantity
        ? Results.Ok(ProposalResponse(proposal)) : Error(409, "proposal_conflict");

    private static object ActionView(ActionIntent intent) => new
    {
        intent.Id,
        intent.ProposalId,
        intent.OperationKey,
        intent.State,
        intent.ExternalId,
        intent.SourceStatus,
        intent.LastErrorCode,
        intent.AttemptCount
    };

    private static IResult ActionResponse(ActionIntent intent) => Results.Json(ActionView(intent),
        statusCode: intent.State == "rejected" ? 409 : intent.State is "executing" or "unknown" ? 202 : 200);

    private static IResult Error(int status, string code) => Results.Problem(statusCode: status,
        title: code.Replace('_', ' '), extensions: new Dictionary<string, object?> { ["code"] = code });
}

public sealed record ProposeReplacement(int Quantity);
public sealed record ApproveReplacement(string? Approver);
