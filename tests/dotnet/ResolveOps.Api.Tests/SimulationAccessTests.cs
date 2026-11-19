using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace ResolveOps.Api.Tests;

public sealed class SimulationAccessTests
{
    [Theory]
    [InlineData("")]
    [InlineData("/events")]
    [InlineData("/deliveries")]
    [InlineData("/ledger")]
    public async Task Every_evaluator_read_is_disabled_by_default_and_requires_a_distinct_key_when_enabled(string suffix)
    {
        var id = Guid.NewGuid();
        await using (var disabled = new SimulatorFactory())
        {
            using var client = disabled.CreateClient();
            using var missing = await client.GetAsync(SimulationClockTests.Root(id) + suffix);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        await using var enabled = new SimulatorFactory(evaluatorEnabled: true);
        using var normal = enabled.CreateClient();
        using var denied = await normal.GetAsync(SimulationClockTests.Root(id) + suffix);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        normal.DefaultRequestHeaders.Add("X-Evaluator-Key", "incorrect");
        using var wrong = await normal.GetAsync(SimulationClockTests.Root(id) + suffix);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_seed_and_clock_do_not_change_state_and_normal_commerce_hides_the_plan()
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var normal = factory.CreateClient();
        var id = Guid.NewGuid();
        using var denied = await normal.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition());
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var control = SimulationClockTests.Evaluator(factory);
        using var absent = await control.GetAsync(SimulationClockTests.Root(id));
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        using var seeded = await control.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition());
        Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
        using var clock = await SimulationClockTests.Advance(normal, id, "unauthorized", 1, 60);
        Assert.Equal(HttpStatusCode.Unauthorized, clock.StatusCode);
        var summary = await control.GetFromJsonAsync<JsonElement>(SimulationClockTests.Root(id));
        Assert.Equal(1, summary.GetProperty("clockVersion").GetInt64());
        var order = await normal.GetFromJsonAsync<JsonElement>($"{SimulatorTests.Root}/purchases/eval-{id:N}");
        Assert.False(order.TryGetProperty("faults", out _));
        Assert.False(order.TryGetProperty("seed", out _));
        Assert.False(order.TryGetProperty("checksum", out _));
        Assert.False(order.TryGetProperty("definitionJson", out _));
        using var otherTenant = await control.GetAsync(SimulationClockTests.Root(id).Replace(SimulatorTests.Tenant, "22222222-2222-2222-2222-222222222222"));
        Assert.Equal(HttpStatusCode.NotFound, otherTenant.StatusCode);
    }

    [Theory]
    [InlineData("short", "test-only-source-event-signing-32-plus")]
    [InlineData("test-only-evaluator-credentials-32-plus", "short")]
    [InlineData("test-only-evaluator-credentials-32-plus", "test-only-evaluator-credentials-32-plus")]
    public async Task Enabled_controls_fail_closed_for_missing_weak_or_reused_keys(string apiKey, string signingKey)
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        await using var invalid = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Evaluator:ApiKey"] = apiKey, ["Evaluator:SigningKey"] = signingKey })));
        var error = Assert.Throws<InvalidOperationException>(() => invalid.CreateClient());
        Assert.Contains("Evaluator requires", error.Message);
    }
}
