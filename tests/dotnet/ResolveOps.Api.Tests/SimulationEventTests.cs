using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ResolveOps.Commerce.Contracts;

namespace ResolveOps.Api.Tests;

public sealed class SimulationEventTests
{
    [Theory]
    [InlineData("drop_event", 0)]
    [InlineData("duplicate_event", 2)]
    public async Task Delivery_faults_do_not_change_canonical_events_or_refund_truth(string effect, int deliveredCount)
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = SimulationClockTests.Evaluator(factory);
        var id = Guid.NewGuid();
        using var seed = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(faults:
            [new { point = "refund.updated", occurrence = 1, effect }]));
        Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
        using var created = await client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/refund:delivery-{id:N}/refund",
            new RefundRequest($"eval-{id:N}", "primary", 1, 1200, 1));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var canonical = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/events");
        var delivery = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/deliveries");
        Assert.Equal(1, canonical.GetProperty("events").GetArrayLength());
        Assert.Equal(deliveredCount, delivery.GetProperty("events").GetArrayLength());
        var expected = canonical.GetProperty("events")[0].GetRawText();
        foreach (var item in delivery.GetProperty("events").EnumerateArray())
        {
            Assert.Equal(expected, item.GetRawText());
            Verify(item);
        }
        var ledger = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/ledger");
        Assert.Equal(1, ledger.GetProperty("count").GetInt32());
        Assert.Equal(1200, ledger.GetProperty("refundedCents").GetInt64());
    }

    [Fact]
    public async Task Delayed_lower_sequence_is_available_on_range_reread_and_page_bounds_are_explicit()
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = SimulationClockTests.Evaluator(factory);
        var id = Guid.NewGuid();
        using var seed = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(faults:
            [new { point = "replacement.updated", occurrence = 1, effect = "delay_event", delaySeconds = 120 }]));
        Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
        using var created = await client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/replacement:delay-{id:N}/replacement",
            new LineReplacementRequest($"eval-{id:N}", "primary", 1, 1));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var early = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/deliveries?fromSequence=1&limit=1");
        Assert.Equal(0, early.GetProperty("events").GetArrayLength());
        Assert.True(early.GetProperty("hasMore").GetBoolean());
        Assert.Equal(2, early.GetProperty("nextFromSequence").GetInt64());
        var second = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/deliveries?fromSequence=2&limit=1");
        Assert.Equal("inventory.updated", Verify(second.GetProperty("events")[0]).GetProperty("type").GetString());
        using var advanced = await SimulationClockTests.Advance(client, id, "release-delay", 1, 120);
        Assert.Equal(HttpStatusCode.OK, advanced.StatusCode);
        var released = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/deliveries?fromSequence=1&limit=1");
        Assert.Equal(1, released.GetProperty("events").GetArrayLength());
        Assert.Equal(1, Verify(released.GetProperty("events")[0]).GetProperty("sequence").GetInt64());
        using var invalid = await client.GetAsync($"{SimulationClockTests.Root(id)}/events?limit=101");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Reversed_deliveries_preserve_signed_source_revisions_and_repeat_clock_commands_do_not_reemit_dispatch()
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = SimulationClockTests.Evaluator(factory);
        var id = Guid.NewGuid();
        using var seed = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(reverse: true));
        Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
        using var created = await client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/replacement:reverse-{id:N}/replacement",
            new LineReplacementRequest($"eval-{id:N}", "primary", 1, 1));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var first = await SimulationClockTests.Advance(client, id, "dispatch", 1, 60);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var replay = await SimulationClockTests.Advance(client, id, "dispatch", 1, 60);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var later = await SimulationClockTests.Advance(client, id, "later", 2, 60);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        var events = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/deliveries");
        Assert.Equal(new long[] { 3, 2, 1 }, events.GetProperty("events").EnumerateArray().Select(x => Verify(x).GetProperty("sequence").GetInt64()));
        var ledger = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/ledger");
        Assert.Equal(1, ledger.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Virtual_clock_dispatches_a_due_replacement_and_emits_signed_versioned_events()
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = SimulationClockTests.Evaluator(factory);
        var id = Guid.NewGuid();
        using var seeded = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition());
        Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
        var reference = $"eval-{id:N}";
        var key = $"replacement:clock-{id:N}";
        using var created = await client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/{key}/replacement",
            new LineReplacementRequest(reference, "primary", 1, 1));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var advanced = await SimulationClockTests.Advance(client, id, "dispatch-1", 1, 60);
        Assert.Equal(HttpStatusCode.OK, advanced.StatusCode);
        var operation = (await client.GetFromJsonAsync<OperationSnapshot>($"{SimulatorTests.Root}/operations/{key}"))!;
        Assert.Equal("dispatched", operation.Status);
        var events = await client.GetFromJsonAsync<JsonElement>($"{SimulationClockTests.Root(id)}/deliveries");
        var entries = events.GetProperty("events").EnumerateArray().ToArray();
        Assert.Equal(3, entries.Length);
        var payloads = entries.Select(Verify).ToArray();
        Assert.Equal(new[] { "replacement.updated", "inventory.updated", "shipment.updated" }, payloads.Select(x => x.GetProperty("type").GetString()));
        Assert.Equal(2, payloads[2].GetProperty("sourceRevision").GetInt64());
        Assert.Equal("2026-10-20T10:01:00+00:00", payloads[2].GetProperty("occurredAt").GetString());
    }

    internal static JsonElement Verify(JsonElement envelope)
    {
        var raw = envelope.GetProperty("payload").GetString()!;
        var expected = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(SimulationClockTests.SigningKey), Encoding.UTF8.GetBytes(raw)));
        Assert.Equal(expected, envelope.GetProperty("signature").GetString());
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }
}
