using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ResolveOps.Api.Tests;

public sealed class CaseInteractionSafetyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("bad\u0000message")]
    public async Task Invalid_message_text_does_not_change_case(string? body)
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "invalid-message-order");
        using var response = await CaseInteractionTests.Message(client, path, Guid.NewGuid().ToString(), 1, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertVersion(client, path, 1);
    }

    [Fact]
    public async Task Message_fields_are_bounded_and_actor_is_not_caller_controlled()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "bounded-message-order");
        using var oversized = await CaseInteractionTests.Message(client, path, Guid.NewGuid().ToString(), 1, new string('x', 8001));
        Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);
        using var invalidOrigin = await CaseInteractionTests.Message(client, path, Guid.NewGuid().ToString(), 1, origin: "system");
        Assert.Equal(HttpStatusCode.BadRequest, invalidOrigin.StatusCode);
        using var missingVersion = await CaseInteractionTests.Message(client, path, Guid.NewGuid().ToString(), 0);
        Assert.Equal(HttpStatusCode.BadRequest, missingVersion.StatusCode);
        using var missingKey = await client.PostAsJsonAsync($"{path}/messages", new { body = "Note", origin = "operator_note", expectedVersion = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
        using var forged = await CaseInteractionTests.Send(client, $"{path}/messages", Guid.NewGuid().ToString(),
            new { body = "Note", origin = "operator_note", expectedVersion = 1, actor = "administrator" });
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        await AssertVersion(client, path, 1);
    }

    [Fact]
    public async Task A_message_key_cannot_be_reused_for_changed_content_or_origin()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "message-conflict-order");
        var key = Guid.NewGuid().ToString();
        using var original = await CaseInteractionTests.Message(client, path, key, 1);
        original.EnsureSuccessStatusCode();
        using var changed = await CaseInteractionTests.Message(client, path, key, 1, "Changed content");
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        using var origin = await CaseInteractionTests.Message(client, path, key, 1, origin: "operator_note");
        Assert.Equal(HttpStatusCode.Conflict, origin.StatusCode);
        using var replay = await CaseInteractionTests.Message(client, path, key, 2);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        await AssertVersion(client, path, 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_messages_are_atomic_and_version_checked(bool sameKey)
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "concurrent-message-order");
        var key = Guid.NewGuid().ToString();
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            CaseInteractionTests.Message(client, path, sameKey ? key : key + i, 1)));
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
            Assert.All(responses, x => Assert.True(x.StatusCode == HttpStatusCode.Created ||
                x.StatusCode == (sameKey ? HttpStatusCode.OK : HttpStatusCode.Conflict)));
            await AssertVersion(client, path, 2);
            var timeline = await client.GetFromJsonAsync<JsonElement>($"{path}/timeline");
            Assert.Equal(2, timeline.GetArrayLength());
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task A_message_and_command_share_the_same_case_concurrency_guard()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "mixed-write-order");
        var responses = await Task.WhenAll(
            CaseInteractionTests.Message(client, path, Guid.NewGuid().ToString(), 1),
            CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 1, "start_investigation"));
        try
        {
            Assert.Single(responses, x => x.IsSuccessStatusCode);
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
            await AssertVersion(client, path, 2);
            var timeline = await client.GetFromJsonAsync<JsonElement>($"{path}/timeline");
            Assert.Equal(2, timeline.GetArrayLength());
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task Messages_commands_and_replays_survive_a_new_application_host()
    {
        string path;
        var messageKey = Guid.NewGuid().ToString();
        var commandKey = Guid.NewGuid().ToString();
        Guid messageId;
        Guid commandId;
        await using (var first = new CaseApiFactory())
        {
            using var client = first.CreateClient();
            path = await ReplacementTests.CreateCase(client, "restart-interactions-order");
            using var message = await CaseInteractionTests.Message(client, path, messageKey, 1);
            message.EnsureSuccessStatusCode();
            messageId = (await message.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            using var command = await CaseInteractionTests.Command(client, path, commandKey, 2, "start_investigation");
            command.EnsureSuccessStatusCode();
            commandId = (await command.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }
        await using var restarted = new CaseApiFactory();
        using var recovered = restarted.CreateClient();
        using var replayMessage = await CaseInteractionTests.Message(recovered, path, messageKey, 1);
        Assert.Equal(HttpStatusCode.OK, replayMessage.StatusCode);
        Assert.Equal(messageId, (await replayMessage.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        using var replayCommand = await CaseInteractionTests.Command(recovered, path, commandKey, 2, "start_investigation");
        replayCommand.EnsureSuccessStatusCode();
        Assert.Equal(commandId, (await replayCommand.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        await AssertVersion(recovered, path, 3);
    }

    [Fact]
    public async Task Invalid_transitions_reasons_and_command_reuse_do_not_mutate_history()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "invalid-transition-order");
        using var invalid = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 1, "request_information");
        Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
        var invalidBody = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_transition", invalidBody.GetProperty("code").GetString());
        using var resolve = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 1, "resolve");
        Assert.Equal(HttpStatusCode.BadRequest, resolve.StatusCode);
        using var noReason = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 1, "escalate", " ");
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        using var badReason = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 1, "escalate", "bad\0reason");
        Assert.Equal(HttpStatusCode.BadRequest, badReason.StatusCode);
        using var longReason = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 1, "escalate", new string('x', 1001));
        Assert.Equal(HttpStatusCode.BadRequest, longReason.StatusCode);
        await AssertVersion(client, path, 1);
        var key = Guid.NewGuid().ToString();
        using var escalated = await CaseInteractionTests.Command(client, path, key, 1, "escalate");
        escalated.EnsureSuccessStatusCode();
        using var conflict = await CaseInteractionTests.Command(client, path, key, 1, "start_investigation");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var reopen = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 2, "start_investigation");
        Assert.Equal(HttpStatusCode.Conflict, reopen.StatusCode);
        await AssertVersion(client, path, 2);
    }

    [Fact]
    public async Task Interaction_records_are_scoped_by_both_tenant_and_case()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "scoped-interactions-order");
        using var message = await CaseInteractionTests.Message(client, path, Guid.NewGuid().ToString(), 1);
        message.EnsureSuccessStatusCode();
        var messageId = (await message.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var command = await CaseInteractionTests.Command(client, path, Guid.NewGuid().ToString(), 2, "start_investigation");
        command.EnsureSuccessStatusCode();
        var commandId = (await command.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var wrongTenant = path.Replace(SimulatorTests.Tenant, "22222222-2222-2222-2222-222222222222", StringComparison.Ordinal);
        var otherCase = await ReplacementTests.CreateCase(client, "other-interactions-order");
        foreach (var scopedPath in new[] { wrongTenant, otherCase })
        {
            using var readMessage = await client.GetAsync($"{scopedPath}/messages/{messageId}");
            Assert.Equal(HttpStatusCode.NotFound, readMessage.StatusCode);
            using var readCommand = await client.GetAsync($"{scopedPath}/workflow/commands/{commandId}");
            Assert.Equal(HttpStatusCode.NotFound, readCommand.StatusCode);
        }
        using var wrongWrite = await CaseInteractionTests.Message(client, wrongTenant, Guid.NewGuid().ToString(), 3);
        Assert.Equal(HttpStatusCode.NotFound, wrongWrite.StatusCode);
        using var wrongCommand = await CaseInteractionTests.Command(client, wrongTenant, Guid.NewGuid().ToString(), 3, "request_information");
        Assert.Equal(HttpStatusCode.NotFound, wrongCommand.StatusCode);
        await AssertVersion(client, path, 3);
    }

    private static async Task AssertVersion(HttpClient client, string path, long expected)
    {
        var customerCase = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(expected, customerCase.GetProperty("version").GetInt64());
    }
}
