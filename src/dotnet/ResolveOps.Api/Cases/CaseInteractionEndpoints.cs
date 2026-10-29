using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ResolveOps.Api.Persistence;
using static ResolveOps.Api.Cases.CaseMutations;

namespace ResolveOps.Api.Cases;

public static class CaseInteractionEndpoints
{
    public static void MapCaseInteractionEndpoints(this WebApplication app)
    {
        var cases = app.MapGroup("/api/v1/tenants/{tenantId:guid}/cases/{caseId:guid}");
        cases.MapPost("/messages", RecordMessage);
        cases.MapGet("/messages", GetMessages);
        cases.MapGet("/messages/{messageId:guid}", async Task<IResult> (
            Guid tenantId, Guid caseId, Guid messageId, CaseDbContext db, CancellationToken ct) =>
        {
            var message = await db.Messages.AsNoTracking().SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.CaseId == caseId && x.Id == messageId, ct);
            return message is null ? Error(404, "message_not_found") : Results.Ok(MessageView(message));
        });
        cases.MapPost("/workflow/commands", ApplyCommand);
        cases.MapGet("/workflow/commands/{commandId:guid}", async Task<IResult> (
            Guid tenantId, Guid caseId, Guid commandId, CaseDbContext db, CancellationToken ct) =>
        {
            var command = await db.WorkflowCommands.AsNoTracking().SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.CaseId == caseId && x.Id == commandId, ct);
            return command is null ? Error(404, "command_not_found") : Results.Ok(CommandView(command));
        });
    }

    private static async Task<IResult> GetMessages(Guid tenantId, Guid caseId, long? afterSequence, int? limit,
        HttpResponse response, CaseDbContext db, CancellationToken ct)
    {
        if (!CaseHistoryPaging.Valid(afterSequence, limit)) return Error(400, "invalid_page");
        if (!await db.Cases.AnyAsync(x => x.TenantId == tenantId && x.Id == caseId, ct))
            return Error(404, "case_not_found");
        var pageSize = limit ?? 100;
        var after = afterSequence ?? 0;
        var messages = await db.Messages.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CaseId == caseId && x.Sequence > after)
            .OrderBy(x => x.Sequence).Take(pageSize + 1).ToListAsync(ct);
        var hasMore = messages.Count > pageSize;
        if (hasMore) messages.RemoveAt(messages.Count - 1);
        CaseHistoryPaging.SetHeaders(response, hasMore, messages.LastOrDefault()?.Sequence ?? 0);
        return Results.Ok(messages.Select(MessageView));
    }

    private static async Task<IResult> RecordMessage(Guid tenantId, Guid caseId, RecordCaseMessage request,
        HttpRequest http, CaseDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var body = request.Body?.Trim();
        if (string.IsNullOrWhiteSpace(body) || body.Length > 8000 || body.Contains('\0') ||
            request.Origin is not ("operator_note" or "customer_reply") || request.ExpectedVersion < 1)
            return Error(400, "invalid_message");
        var key = http.Headers["Idempotency-Key"].ToString();
        if (!ValidKey(key)) return Error(400, "invalid_idempotency_key");
        // The version is a precondition, not message content; a stale retry must replay its original result.
        var hash = Hash(new { Body = body, request.Origin });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var customerCase = await LockCase(db, tenantId, caseId, ct);
        if (customerCase is null) return Error(404, "case_not_found");
        var existing = await db.Messages.SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.CaseId == caseId && x.SourceKey == key, ct);
        if (existing is not null)
            return existing.RequestHash == hash ? Results.Ok(MessageView(existing)) : Error(409, "idempotency_conflict");
        if (customerCase.Version != request.ExpectedVersion) return VersionConflict(customerCase.Version);
        var message = new CaseMessage
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CaseId = caseId,
            Body = body,
            Origin = request.Origin,
            SourceKey = key,
            RequestHash = hash,
            CreatedAt = clock.GetUtcNow()
        };
        Audit(db, customerCase, "case.message_recorded", message.CreatedAt, referenceId: message.Id);
        message.Sequence = customerCase.Version;
        db.Messages.Add(message);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/tenants/{tenantId}/cases/{caseId}/messages/{message.Id}", MessageView(message));
    }

    private static async Task<IResult> ApplyCommand(Guid tenantId, Guid caseId, ApplyCaseCommand request,
        HttpRequest http, CaseDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (request.Action is not ("start_investigation" or "request_information" or "resume_investigation" or "escalate"))
            return Error(400, "unsupported_action");
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000 || reason.Contains('\0') || request.ExpectedVersion < 1)
            return Error(400, "invalid_command");
        var key = http.Headers["Idempotency-Key"].ToString();
        if (!ValidKey(key)) return Error(400, "invalid_idempotency_key");
        var hash = Hash(new { request.Action, Reason = reason });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var customerCase = await LockCase(db, tenantId, caseId, ct);
        if (customerCase is null) return Error(404, "case_not_found");
        var existing = await db.WorkflowCommands.SingleOrDefaultAsync(
            x => x.TenantId == tenantId && x.CaseId == caseId && x.RequestKey == key, ct);
        if (existing is not null)
            return existing.RequestHash == hash ? Results.Ok(CommandView(existing)) : Error(409, "idempotency_conflict");
        if (customerCase.Version != request.ExpectedVersion) return VersionConflict(customerCase.Version);
        // Intake commands cannot invalidate or bypass the proposal/action state machine.
        if (await db.Proposals.AnyAsync(x => x.TenantId == tenantId && x.CaseId == caseId, ct))
            return Error(409, "workflow_locked");
        var target = (customerCase.Status, request.Action) switch
        {
            ("open", "start_investigation") => "investigating",
            ("investigating", "request_information") => "awaiting_information",
            ("awaiting_information", "resume_investigation") => "investigating",
            ("open" or "investigating" or "awaiting_information", "escalate") => "escalated",
            _ => null
        };
        if (target is null) return Error(409, "invalid_transition");
        customerCase.Status = target;
        var command = new CaseWorkflowCommand
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CaseId = caseId,
            RequestKey = key,
            RequestHash = hash,
            Action = request.Action,
            Reason = reason,
            ResultStatus = target,
            OccurredAt = clock.GetUtcNow()
        };
        Audit(db, customerCase, $"case.{request.Action}", command.OccurredAt, reason, command.Id);
        command.CaseVersion = customerCase.Version;
        db.WorkflowCommands.Add(command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(CommandView(command));
    }

    private static bool ValidKey(string key) => key.Length <= 128 && Regex.IsMatch(key, "^[A-Za-z0-9._:-]{1,128}$");
    private static string Hash(object content) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(content)));
    private static object MessageView(CaseMessage message) => new
    {
        message.Id,
        message.CaseId,
        message.Body,
        message.Origin,
        message.Actor,
        message.Sequence,
        message.CreatedAt
    };
    private static object CommandView(CaseWorkflowCommand command) => new
    {
        command.Id,
        command.CaseId,
        command.Action,
        command.Reason,
        status = command.ResultStatus,
        version = command.CaseVersion,
        command.OccurredAt
    };
    private static IResult VersionConflict(long current) => Results.Problem(statusCode: 409,
        title: "The case changed; read the current version before issuing a new command",
        extensions: new Dictionary<string, object?> { ["code"] = "version_conflict", ["current_version"] = current });
    private static IResult Error(int status, string code) => Results.Problem(statusCode: status,
        title: code.Replace('_', ' '), extensions: new Dictionary<string, object?> { ["code"] = code });
}

public sealed record RecordCaseMessage(string? Body, string? Origin, long ExpectedVersion);
public sealed record ApplyCaseCommand(string? Action, string? Reason, long ExpectedVersion);
