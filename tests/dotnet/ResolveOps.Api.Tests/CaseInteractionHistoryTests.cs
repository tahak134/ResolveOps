using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ResolveOps.Api.Tests;

public sealed class CaseInteractionHistoryTests
{
    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=101")]
    [InlineData("afterSequence=-1")]
    [InlineData("limit=bad")]
    public async Task History_rejects_invalid_page_bounds(string query)
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "invalid-page-order");
        foreach (var resource in new[] { "messages", "timeline" })
        {
            using var response = await client.GetAsync($"{path}/{resource}?{query}");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task Messages_and_timeline_can_be_read_in_bounded_cursor_pages()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, "paged-case-order");
        for (var version = 1; version <= 3; version++)
        {
            using var added = await CaseInteractionTests.Message(client, path, Guid.NewGuid().ToString(), version,
                $"Synthetic message {version}");
            added.EnsureSuccessStatusCode();
        }
        using var first = await client.GetAsync($"{path}/messages?limit=2");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstMessages = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, firstMessages.GetArrayLength());
        Assert.Equal("Synthetic message 1", firstMessages[0].GetProperty("body").GetString());
        Assert.Equal("true", Assert.Single(first.Headers.GetValues("X-Has-More")));
        Assert.Equal("3", Assert.Single(first.Headers.GetValues("X-Next-After-Sequence")));
        using var second = await client.GetAsync($"{path}/messages?limit=2&afterSequence=3");
        second.EnsureSuccessStatusCode();
        var lastMessages = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, lastMessages.GetArrayLength());
        Assert.Equal("Synthetic message 3", lastMessages[0].GetProperty("body").GetString());
        Assert.Equal("false", Assert.Single(second.Headers.GetValues("X-Has-More")));
        Assert.False(second.Headers.Contains("X-Next-After-Sequence"));
        using var timeline = await client.GetAsync($"{path}/timeline?limit=2");
        timeline.EnsureSuccessStatusCode();
        var events = await timeline.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, events.GetArrayLength());
        Assert.Equal("2", Assert.Single(timeline.Headers.GetValues("X-Next-After-Sequence")));
        var tail = await client.GetFromJsonAsync<JsonElement>($"{path}/timeline?limit=2&afterSequence=2");
        Assert.Equal(2, tail.GetArrayLength());
        Assert.Equal(3, tail[0].GetProperty("sequence").GetInt64());
        Assert.Equal(4, tail[1].GetProperty("sequence").GetInt64());
    }
}
