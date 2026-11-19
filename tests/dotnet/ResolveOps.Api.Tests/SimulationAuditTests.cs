using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ResolveOps.Commerce.Contracts;

namespace ResolveOps.Api.Tests;

public sealed class SimulationAuditTests
{
    [Fact]
    public async Task Fault_audit_distinguishes_applied_rollback_from_a_selected_but_rejected_command()
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = SimulationClockTests.Evaluator(factory);
        foreach (var validRevision in new[] { false, true })
        {
            var id = Guid.NewGuid();
            var root = SimulationClockTests.Root(id);
            using var seed = await client.PutAsJsonAsync(root, SimulationClockTests.Definition(faults:
                [new { point = "refund.before_commit", occurrence = 1, effect = "fail" }]));
            Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
            using var response = await client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/audit-{id:N}/refund",
                new RefundRequest($"eval-{id:N}", "primary", 1, 1200, validRevision ? 1 : 99));
            Assert.Equal(validRevision ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Conflict, response.StatusCode);
            using var auditResponse = await client.GetAsync(root + "/faults");
            Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
            var audit = await auditResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(validRevision ? 1 : 0, audit.GetProperty("appliedFaults").GetArrayLength());
            using var ordinary = factory.CreateClient();
            using var denied = await ordinary.GetAsync(root + "/faults");
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }
    }
}
