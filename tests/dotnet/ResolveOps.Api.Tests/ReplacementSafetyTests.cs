using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ResolveOps.Api.Replacements;
using ResolveOps.Commerce.Contracts;
using ResolveOps.Simulator;

namespace ResolveOps.Api.Tests;

public sealed class ReplacementSafetyTests
{
    [Theory]
    [InlineData(0, HttpStatusCode.BadRequest)]
    [InlineData(-1, HttpStatusCode.BadRequest)]
    [InlineData(2, HttpStatusCode.Conflict)]
    public async Task Invalid_proposal_quantity_has_no_commerce_effect(int quantity, HttpStatusCode expected)
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = ReplacementTests.SeedOrder(simulator);
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, order);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity });
        Assert.Equal(expected, proposed.StatusCode);
        using var missing = await client.GetAsync($"{path}/replacement");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await AssertUnchanged(source, order);
    }

    [Theory]
    [InlineData(-31)]
    [InlineData(1)]
    public async Task Outside_window_or_not_delivered_orders_cannot_be_proposed(int days)
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = ReplacementTests.SeedOrder(simulator, deliveredAt: FixedClock.Now.AddDays(days));
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, order);
        using var response = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("outside_damage_window", problem.GetProperty("code").GetString());
        await AssertUnchanged(source, order);
    }

    [Fact]
    public async Task Expired_approved_proposal_cannot_execute()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = ReplacementTests.SeedOrder(simulator, price: 12500);
        var clock = new FixedClock();
        await using var factory = new ReplacementApiFactory(simulator, clock: clock);
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, order);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        proposed.EnsureSuccessStatusCode();
        using var approved = await client.PostAsJsonAsync($"{path}/replacement/approve", new { approver = "local-approver" });
        approved.EnsureSuccessStatusCode();
        clock.Current = FixedClock.Now.AddMinutes(15);
        using var executed = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.Conflict, executed.StatusCode);
        var problem = await executed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("proposal_expired", problem.GetProperty("code").GetString());
        await AssertUnchanged(source, order);
    }

    [Fact]
    public async Task Concurrent_manual_triggers_share_one_durable_intent()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = ReplacementTests.SeedOrder(simulator);
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, order);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        proposed.EnsureSuccessStatusCode();
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            client.PostAsync($"{path}/replacement/execute", null)));
        try
        {
            Assert.All(responses, x => Assert.True(x.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted));
            var actions = await Task.WhenAll(responses.Select(x => x.Content.ReadFromJsonAsync<JsonElement>()));
            Assert.Single(actions.Select(x => x.GetProperty("id").GetGuid()).Distinct());
            using var replay = await client.PostAsync($"{path}/replacement/execute", null);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            var action = await replay.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, action.GetProperty("attemptCount").GetInt32());
            var after = (await source.GetFromJsonAsync<OrderSnapshot>($"{SimulatorTests.Root}/orders/{order}"))!;
            Assert.Equal(2, after.AvailableStock);
            Assert.Equal(1, after.ReplacedQuantity);
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task Stock_changed_after_proposal_rejects_execution_without_creating_an_operation()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = ReplacementTests.SeedOrder(simulator);
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, order);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        proposed.EnsureSuccessStatusCode();
        using (var scope = simulator.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
            var sku = db.Orders.Single(x => x.Reference == order).Sku;
            db.Inventory.Single(x => x.Sku == sku).AvailableQuantity = 0;
            db.SaveChanges();
        }
        using var executed = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.Conflict, executed.StatusCode);
        var action = await executed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("rejected", action.GetProperty("state").GetString());
        Assert.Equal("insufficient_stock", action.GetProperty("lastErrorCode").GetString());
        using var absent = await source.GetAsync($"{SimulatorTests.Root}/operations/{action.GetProperty("operationKey").GetString()}");
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        var after = (await source.GetFromJsonAsync<OrderSnapshot>($"{SimulatorTests.Root}/orders/{order}"))!;
        Assert.Equal(0, after.AvailableStock);
        Assert.Equal(0, after.ReplacedQuantity);
    }

    [Fact]
    public async Task An_unavailable_operation_lookup_never_authorizes_a_source_write()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = ReplacementTests.SeedOrder(simulator);
        await using var factory = new ReplacementApiFactory(simulator, inner => new UnavailableLookupHandler(inner));
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, order);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        proposed.EnsureSuccessStatusCode();
        using var executed = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.Accepted, executed.StatusCode);
        var action = await executed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unknown", action.GetProperty("state").GetString());
        await AssertUnchanged(source, order);
    }

    [Fact]
    public async Task A_canonical_proposal_cannot_be_changed_or_accessed_through_another_tenant()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = ReplacementTests.SeedOrder(simulator, quantity: 2);
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, order);
        using var first = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        using var replay = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var changed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 2 });
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        using var tampered = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1, totalCents = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);
        var other = path.Replace(SimulatorTests.Tenant, "22222222-2222-2222-2222-222222222222", StringComparison.Ordinal);
        foreach (var suffix in new[] { "execute", "reconcile" })
        {
            using var denied = await client.PostAsync($"{other}/replacement/{suffix}", null);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        }
        using var read = await client.GetAsync($"{other}/replacement");
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        await AssertUnchanged(source, order);
    }

    [Theory]
    [InlineData(10000, false)]
    [InlineData(10001, true)]
    public void Approval_threshold_is_in_integer_cents(long cents, bool expected) =>
        Assert.Equal(expected, ReplacementPolicy.NeedsApproval(cents));

    [Fact]
    public void Damage_window_boundary_is_inclusive()
    {
        var order = new OrderSnapshot("test", "sku", 1, 0, 3500, FixedClock.Now.AddDays(-30), 3);
        Assert.Null(ReplacementPolicy.Validate(Guid.Parse(SimulatorTests.Tenant), order, 1, FixedClock.Now));
        Assert.Equal("outside_damage_window", ReplacementPolicy.Validate(Guid.Parse(SimulatorTests.Tenant),
            order, 1, FixedClock.Now.AddTicks(1)));
    }

    private static async Task AssertUnchanged(HttpClient source, string order)
    {
        var actual = (await source.GetFromJsonAsync<OrderSnapshot>($"{SimulatorTests.Root}/orders/{order}"))!;
        Assert.Equal(3, actual.AvailableStock);
        Assert.Equal(0, actual.ReplacedQuantity);
    }
}

public sealed class UnavailableLookupHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.Contains("/operations/", StringComparison.Ordinal)
            ? throw new HttpRequestException("Injected lookup outage.") : base.SendAsync(request, ct);
}
