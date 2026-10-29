using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ResolveOps.Api.Tests;

public sealed class CaseInteractionTests
{
    [Fact]
    public async Task Intake_commands_are_version_checked_and_replay_their_original_result()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "workflow-test-order");
        var key = Guid.NewGuid().ToString();
        using var started = await Command(client, path, key, 1, "start_investigation");
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var first = await started.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("investigating", first.GetProperty("status").GetString());
        Assert.Equal(2, first.GetProperty("version").GetInt64());
        using var replay = await Command(client, path, key, 1, "start_investigation");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var repeated = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(first.GetProperty("id").GetGuid(), repeated.GetProperty("id").GetGuid());
        using var stale = await Command(client, path, Guid.NewGuid().ToString(), 1, "request_information");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var problem = await stale.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("version_conflict", problem.GetProperty("code").GetString());
        using var waiting = await Command(client, path, Guid.NewGuid().ToString(), 2, "request_information");
        Assert.Equal(HttpStatusCode.OK, waiting.StatusCode);
        using var resumed = await Command(client, path, Guid.NewGuid().ToString(), 3, "resume_investigation");
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        var current = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("investigating", current.GetProperty("status").GetString());
        Assert.Equal(4, current.GetProperty("version").GetInt64());
        var timeline = await client.GetFromJsonAsync<JsonElement>($"{path}/timeline");
        Assert.Equal(4, timeline.GetArrayLength());
        Assert.Equal("Follow the documented intake workflow.", timeline[1].GetProperty("reason").GetString());
        using var recorded = await client.GetAsync($"{path}/workflow/commands/{first.GetProperty("id").GetGuid()}");
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
    }

    [Fact]
    public async Task A_message_is_persisted_with_origin_actor_and_one_audit_event()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "message-test-order");
        var key = Guid.NewGuid().ToString();
        using var created = await Message(client, path, key, 1);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var message = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Customer reports a cracked handle.", message.GetProperty("body").GetString());
        Assert.Equal("customer_reply", message.GetProperty("origin").GetString());
        Assert.Equal("local-operator", message.GetProperty("actor").GetString());
        Assert.Equal(2, message.GetProperty("sequence").GetInt64());
        using var read = await client.GetAsync(created.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using var replay = await Message(client, path, key, 1);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var duplicate = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(message.GetProperty("id").GetGuid(), duplicate.GetProperty("id").GetGuid());
        var persistedCase = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(2, persistedCase.GetProperty("version").GetInt64());
        Assert.Equal("open", persistedCase.GetProperty("status").GetString());
        var timeline = await client.GetFromJsonAsync<JsonElement>($"{path}/timeline");
        Assert.Equal(2, timeline.GetArrayLength());
        Assert.Equal("case.message_recorded", timeline[1].GetProperty("eventType").GetString());
        Assert.Equal(message.GetProperty("id").GetGuid(), timeline[1].GetProperty("referenceId").GetGuid());
    }

    internal static Task<HttpResponseMessage> Message(HttpClient client, string path, string key,
        long version, string? body = "Customer reports a cracked handle.", string? origin = "customer_reply") =>
        Send(client, $"{path}/messages", key, new { body, origin, expectedVersion = version });

    internal static Task<HttpResponseMessage> Command(HttpClient client, string path, string key,
        long version, string action, string? reason = "Follow the documented intake workflow.") =>
        Send(client, $"{path}/workflow/commands", key, new { action, reason, expectedVersion = version });

    internal static async Task<HttpResponseMessage> Send(HttpClient client, string path, string key, object payload)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }
}
