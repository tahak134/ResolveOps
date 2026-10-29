using System.Net.Http.Json;
using System.Text.Json;

namespace ResolveOps.Api.Tests;

public sealed class PhaseOneExecutionTests
{
    [Fact]
    public async Task Case_reports_executing_while_a_claimed_provider_write_is_in_flight()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var reference = ReplacementTests.SeedOrder(simulator);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var factory = new ReplacementApiFactory(simulator, inner => new PausedWriteHandler(inner, entered, release));
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, reference);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        proposed.EnsureSuccessStatusCode();
        var pending = client.PostAsync($"{path}/replacement/execute", null);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var current = await client.GetFromJsonAsync<JsonElement>(path);
            Assert.Equal("executing", current.GetProperty("status").GetString());
        }
        finally
        {
            release.TrySetResult();
            using var completed = await pending;
            completed.EnsureSuccessStatusCode();
        }
    }
}

public sealed class PausedWriteHandler(HttpMessageHandler inner, TaskCompletionSource entered, TaskCompletionSource release) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.Contains("/operations/", StringComparison.Ordinal))
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
        }
        return await base.SendAsync(request, ct);
    }
}
