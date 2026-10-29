using Microsoft.EntityFrameworkCore;
using ResolveOps.Api.Persistence;

namespace ResolveOps.Api.Cases;

internal static class CaseMutations
{
    // Call inside a short database transaction; all case writers share this lock and sequence.
    internal static Task<CustomerCase?> LockCase(CaseDbContext db, Guid tenantId, Guid caseId, CancellationToken ct) =>
        db.Cases.FromSqlInterpolated(
            $"SELECT * FROM \"Cases\" WHERE \"TenantId\" = {tenantId} AND \"Id\" = {caseId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);

    internal static void Audit(CaseDbContext db, CustomerCase customerCase, string eventType,
        DateTimeOffset now, string? reason = null, Guid? referenceId = null)
    {
        db.AuditEvents.Add(new CaseAuditEvent
        {
            Id = Guid.NewGuid(),
            TenantId = customerCase.TenantId,
            CaseId = customerCase.Id,
            Sequence = ++customerCase.Version,
            EventType = eventType,
            OccurredAt = now,
            Reason = reason,
            ReferenceId = referenceId
        });
    }
}
