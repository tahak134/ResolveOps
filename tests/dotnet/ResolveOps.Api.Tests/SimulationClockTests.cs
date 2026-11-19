using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ResolveOps.Api.Tests;

public sealed class SimulationClockTests
{
    internal const string EvaluatorKey = "test-only-evaluator-credentials-32-plus";
    internal const string SigningKey = "test-only-source-event-signing-32-plus";
    internal static string Root(Guid id) => $"/internal/evaluator/v1/tenants/{SimulatorTests.Tenant}/scenarios/{id}";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_clock_commands_cannot_double_advance_one_version(bool sameKey)
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = Evaluator(factory);
        var id = Guid.NewGuid();
        using var seeded = await client.PutAsJsonAsync(Root(id), Definition());
        Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Advance(client, id, sameKey ? "same" : "key-" + i, 1, 60)));
        try
        {
            Assert.Equal(sameKey ? 4 : 1, responses.Count(x => x.StatusCode == HttpStatusCode.OK));
            Assert.All(responses, x => Assert.True(x.StatusCode == HttpStatusCode.OK || x.StatusCode == HttpStatusCode.Conflict));
            var result = await client.GetFromJsonAsync<JsonElement>(Root(id));
            Assert.Equal(2, result.GetProperty("clockVersion").GetInt64());
            Assert.Equal("2026-10-20T10:01:00+00:00", result.GetProperty("businessTime").GetString());
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2592001)]
    public async Task Invalid_advances_never_change_business_time(int seconds)
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = Evaluator(factory);
        var id = Guid.NewGuid();
        using var seeded = await client.PutAsJsonAsync(Root(id), Definition());
        Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
        using var rejected = await Advance(client, id, "invalid", 1, seconds);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var result = await client.GetFromJsonAsync<JsonElement>(Root(id));
        Assert.Equal(1, result.GetProperty("clockVersion").GetInt64());
    }

    [Fact]
    public async Task Clock_advance_is_durable_idempotent_and_never_resets_existing_scenarios()
    {
        var id = Guid.NewGuid();
        await using (var factory = new SimulatorFactory(evaluatorEnabled: true))
        {
            using var client = Evaluator(factory);
            using var created = await client.PutAsJsonAsync(Root(id), Definition());
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var advance = await Advance(client, id, "advance-1", 1, 60);
            Assert.Equal(HttpStatusCode.OK, advance.StatusCode);
            var result = await advance.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("2026-10-20T10:01:00+00:00", result.GetProperty("businessTime").GetString());
        }
        await using var restarted = new SimulatorFactory(evaluatorEnabled: true);
        using var replayClient = Evaluator(restarted);
        using var replay = await Advance(replayClient, id, "advance-1", 1, 60);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var repeated = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, repeated.GetProperty("clockVersion").GetInt64());
        Assert.Equal("2026-10-20T10:01:00+00:00", repeated.GetProperty("businessTime").GetString());
        using var conflict = await replayClient.PutAsJsonAsync(Root(id), Definition(seed: 2));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
    }

    internal static object Definition(int seed = 104, object[]? faults = null, bool reverse = false) => new
    {
        seed,
        businessTime = "2026-10-20T10:00:00Z",
        dispatchAfterSeconds = 60,
        reverseEvents = reverse,
        lines = new[] { new { reference = "primary", sku = "MUG", quantity = 2, unitPriceCents = 3500, stock = 3 } },
        faults = faults ?? []
    };

    internal static HttpClient Evaluator(SimulatorFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Evaluator-Key", EvaluatorKey);
        return client;
    }

    internal static Task<HttpResponseMessage> Advance(HttpClient client, Guid id, string key, long version, int seconds)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Root(id)}/clock")
        {
            Content = JsonContent.Create(new { expectedVersion = version, seconds })
        };
        request.Headers.Add("Idempotency-Key", key);
        return Send(client, request);
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpRequestMessage request)
    {
        using (request) return await client.SendAsync(request);
    }
}
