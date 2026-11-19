using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ResolveOps.Commerce.Contracts;

namespace ResolveOps.Api.Tests;

public sealed class SimulationFaultTests
{
    [Fact]
    public async Task Rollback_does_not_consume_the_response_drop_reserved_for_the_first_real_commit()
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = SimulationClockTests.Evaluator(factory);
        var id = Guid.NewGuid();
        using var seeded = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(faults:
            [new { point = "refund.before_commit", occurrence = 1, effect = "fail" },
             new { point = "refund.after_commit_before_response", occurrence = 1, effect = "connection_drop" }]));
        Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
        var path = $"{SimulatorTests.Root}/operations/refund:combined-{id:N}/refund";
        var request = new RefundRequest($"eval-{id:N}", "primary", 1, 1200, 1);
        using var rollback = await client.PostAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, rollback.StatusCode);
        await Assert.ThrowsAnyAsync<Exception>(() => client.PostAsJsonAsync(path, request));
        using var replay = await client.PostAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var ledger = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/ledger");
        Assert.Equal(1, ledger.GetProperty("count").GetInt32());
        var events = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/events");
        Assert.Equal(1, events.GetProperty("events").GetArrayLength());
    }

    [Theory]
    [InlineData("refund")]
    [InlineData("replacement")]
    public async Task Actual_connection_loss_after_commit_recovers_the_original_operation_without_second_effect(string kind)
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = SimulationClockTests.Evaluator(factory);
        var id = Guid.NewGuid();
        using var seeded = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(faults:
            [new { point = kind + ".after_commit_before_response", occurrence = 1, effect = "connection_drop" }]));
        Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
        var key = $"{kind}:lost-{id:N}";
        var path = $"{SimulatorTests.Root}/operations/{key}/{kind}";
        object request = kind == "refund" ? new RefundRequest($"eval-{id:N}", "primary", 1, 1200, 1)
            : new LineReplacementRequest($"eval-{id:N}", "primary", 1, 1);
        await Assert.ThrowsAnyAsync<Exception>(() => client.PostAsJsonAsync(path, request));
        var original = (await client.GetFromJsonAsync<OperationSnapshot>($"{SimulatorTests.Root}/operations/{key}"))!;
        using var replay = await client.PostAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(original, await replay.Content.ReadFromJsonAsync<OperationSnapshot>());
        var ledger = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/ledger");
        Assert.Equal(1, ledger.GetProperty("count").GetInt32());
        var order = (await client.GetFromJsonAsync<PurchaseSnapshot>($"{SimulatorTests.Root}/purchases/eval-{id:N}"))!;
        Assert.Equal(kind == "refund" ? 3 : 2, order.Lines[0].AvailableStock);
        Assert.Equal(kind == "refund" ? 1 : 0, order.Lines[0].RefundedQuantity);
        Assert.Equal(kind == "refund" ? 0 : 1, order.Lines[0].ReplacedQuantity);
    }

    [Fact]
    public async Task Seed_and_canonical_checksum_reproduce_429_503_success_and_key_replay_in_isolated_scenarios()
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = SimulationClockTests.Evaluator(factory);
        string? firstChecksum = null;
        for (var run = 0; run < 2; run++)
        {
            var id = Guid.NewGuid();
            using var seeded = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(faults:
                [new { point = "refund.request", occurrence = 1, effect = "http_429" },
                 new { point = "refund.request", occurrence = 2, effect = "http_503" }]));
            Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
            var summary = await seeded.Content.ReadFromJsonAsync<JsonElement>();
            var checksum = summary.GetProperty("checksum").GetString();
            Assert.Equal(64, checksum!.Length);
            if (run == 0) firstChecksum = checksum;
            else Assert.Equal(firstChecksum, checksum);
            var key = $"refund:scheduled-{id:N}";
            var request = new RefundRequest($"eval-{id:N}", "primary", 1, 1200, 1);
            foreach (var status in new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable, HttpStatusCode.Created, HttpStatusCode.OK })
            {
                using var result = await client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/{key}/refund", request);
                Assert.Equal(status, result.StatusCode);
                if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                    Assert.Equal(TimeSpan.FromSeconds(1), result.Headers.RetryAfter!.Delta);
            }
            var ledger = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/ledger");
            Assert.Equal(1, ledger.GetProperty("count").GetInt32());
            Assert.Equal(1200, ledger.GetProperty("refundedCents").GetInt64());
        }
    }

    [Fact]
    public async Task Stale_stock_is_an_independent_source_change_not_a_successful_replacement()
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = SimulationClockTests.Evaluator(factory);
        var id = Guid.NewGuid();
        using var seeded = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(faults:
            [new { point = "replacement.stock", occurrence = 1, effect = "stale_stock" }]));
        Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
        var key = $"replacement:stock-{id:N}";
        using var failed = await client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/{key}/replacement",
            new LineReplacementRequest($"eval-{id:N}", "primary", 1, 1));
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        var order = (await client.GetFromJsonAsync<PurchaseSnapshot>($"{SimulatorTests.Root}/purchases/eval-{id:N}"))!;
        Assert.Equal(0, order.Lines[0].AvailableStock);
        Assert.Equal(0, order.Lines[0].ReplacedQuantity);
        Assert.Equal(1, order.Revision);
        var ledger = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/ledger");
        Assert.Equal(0, ledger.GetProperty("count").GetInt32());
        var events = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/events");
        var payload = SimulationEventTests.Verify(events.GetProperty("events")[0]);
        Assert.Equal("inventory.updated", payload.GetProperty("type").GetString());
        Assert.Equal(0, payload.GetProperty("data").GetProperty("availableStock").GetInt32());
    }

    [Theory]
    [InlineData("refund")]
    [InlineData("replacement")]
    public async Task Before_commit_failure_rolls_back_money_stock_operation_and_events_but_is_consumed_after_restart(string kind)
    {
        var id = Guid.NewGuid();
        var key = $"{kind}:rollback-{id:N}";
        var reference = $"eval-{id:N}";
        object request = kind == "refund" ? new RefundRequest(reference, "primary", 1, 1200, 1)
            : new LineReplacementRequest(reference, "primary", 1, 1);
        await using (var factory = new SimulatorFactory(evaluatorEnabled: true))
        {
            using var client = SimulationClockTests.Evaluator(factory);
            using var seed = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(faults:
                [new { point = kind + ".before_commit", occurrence = 1, effect = "fail" }]));
            Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
            using var failed = await client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/{key}/{kind}", request);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            var order = (await client.GetFromJsonAsync<PurchaseSnapshot>($"{SimulatorTests.Root}/purchases/{reference}"))!;
            Assert.Equal(1, order.Revision);
            Assert.Equal(0, order.Lines[0].RefundedCents);
            Assert.Equal(0, order.Lines[0].RefundedQuantity);
            Assert.Equal(0, order.Lines[0].ReplacedQuantity);
            Assert.Equal(3, order.Lines[0].AvailableStock);
            using var missing = await client.GetAsync($"{SimulatorTests.Root}/operations/{key}");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        await using var restarted = new SimulatorFactory(evaluatorEnabled: true);
        using var retryClient = SimulationClockTests.Evaluator(restarted);
        using var retry = await retryClient.PostAsJsonAsync($"{SimulatorTests.Root}/operations/{key}/{kind}", request);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        var events = await retryClient.GetFromJsonAsync<System.Text.Json.JsonElement>($"{SimulationClockTests.Root(id)}/events");
        Assert.Equal(kind == "refund" ? 1 : 2, events.GetProperty("events").GetArrayLength());
    }

    [Fact]
    public async Task Core_recovers_real_source_response_loss_then_resolves_after_virtual_clock_dispatch()
    {
        await using var simulator = new SimulatorFactory(evaluatorEnabled: true);
        using var source = SimulationClockTests.Evaluator(simulator);
        var id = Guid.NewGuid();
        using var seed = await source.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(faults:
            [new { point = "replacement.after_commit_before_response", occurrence = 1, effect = "connection_drop" }]));
        Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
        await using var core = new ReplacementApiFactory(simulator);
        using var client = core.CreateClient();
        var path = await ReplacementTests.CreateCase(client, $"eval-{id:N}");
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.Created, proposed.StatusCode);
        using var unknown = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        var first = await unknown.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unknown", first.GetProperty("state").GetString());
        using var recovered = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        var confirmed = await recovered.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(first.GetProperty("id").GetGuid(), confirmed.GetProperty("id").GetGuid());
        using var advanced = await SimulationClockTests.Advance(source, id, "dispatch", 1, 60);
        Assert.Equal(HttpStatusCode.OK, advanced.StatusCode);
        using var reconciled = await client.PostAsync($"{path}/replacement/reconcile", null);
        Assert.Equal(HttpStatusCode.OK, reconciled.StatusCode);
        var customerCase = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("resolved", customerCase.GetProperty("status").GetString());
        var ledger = await source.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/ledger");
        Assert.Equal(1, ledger.GetProperty("count").GetInt32());
    }
}
