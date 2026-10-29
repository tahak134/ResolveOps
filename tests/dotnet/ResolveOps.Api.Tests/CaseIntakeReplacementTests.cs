using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ResolveOps.Api.Tests;

public sealed class CaseIntakeReplacementTests
{
    [Fact]
    public async Task Information_intake_resumes_into_replacement_but_cannot_override_a_proposal()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = ReplacementTests.SeedOrder(simulator);
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, order);
        using var start = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 1, "start_investigation");
        start.EnsureSuccessStatusCode();
        using var waiting = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 2, "request_information");
        waiting.EnsureSuccessStatusCode();
        using var blocked = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        using var reply = await CaseInteractionTests.Message(client, path, Guid.NewGuid().ToString(), 3);
        reply.EnsureSuccessStatusCode();
        var stillWaiting = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("awaiting_information", stillWaiting.GetProperty("status").GetString());
        using var resume = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 4, "resume_investigation");
        resume.EnsureSuccessStatusCode();
        using var proposal = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.Created, proposal.StatusCode);
        using var locked = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 6, "escalate");
        Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
        var problem = await locked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("workflow_locked", problem.GetProperty("code").GetString());
        using var execute = await client.PostAsync($"{path}/replacement/execute", null);
        execute.EnsureSuccessStatusCode();
        var customerCase = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("awaiting_external", customerCase.GetProperty("status").GetString());
    }
}
