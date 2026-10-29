using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using ResolveOps.Simulator;

namespace ResolveOps.Api.Tests;

public sealed class ReplacementApiFactory(SimulatorFactory simulator,
    Func<HttpMessageHandler, HttpMessageHandler>? decorate = null, FixedClock? clock = null) : CaseApiFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(services =>
        {
            services.AddHttpClient("commerce", client => client.BaseAddress = new Uri("http://simulator"))
                .ConfigurePrimaryHttpMessageHandler(() => decorate?.Invoke(simulator.Server.CreateHandler()) ?? simulator.Server.CreateHandler());
            services.AddSingleton<TimeProvider>(clock ?? new FixedClock());
        });
    }
}

public sealed class FixedClock : TimeProvider
{
    public static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-28T12:00:00Z");
    public DateTimeOffset Current { get; set; } = Now;
    public override DateTimeOffset GetUtcNow() => Current;
}

public sealed class ReplacementTests
{
    [Fact]
    public async Task A_delayed_original_commit_between_lookup_and_revalidation_is_recovered()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = SeedOrder(simulator);
        await using var factory = new ReplacementApiFactory(simulator, inner => new DelayedCommitHandler(inner));
        using var client = factory.CreateClient();
        var path = await CreateCase(client, order);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        proposed.EnsureSuccessStatusCode();
        using var first = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        using var retry = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var action = await retry.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("succeeded", action.GetProperty("state").GetString());
        var after = (await source.GetFromJsonAsync<ResolveOps.Commerce.Contracts.OrderSnapshot>(
            $"{SimulatorTests.Root}/orders/{order}"))!;
        Assert.Equal(2, after.AvailableStock);
        Assert.Equal(1, after.ReplacedQuantity);
    }

    [Fact]
    public async Task Lost_source_response_is_recovered_after_core_restart_without_second_stock_decrement()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = SeedOrder(simulator);
        string path;
        Guid intentId;
        string key;
        await using (var firstHost = new ReplacementApiFactory(simulator, inner => new LostResponseHandler(inner)))
        {
            using var client = firstHost.CreateClient();
            path = await CreateCase(client, order);
            using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
            proposed.EnsureSuccessStatusCode();
            using var uncertain = await client.PostAsync($"{path}/replacement/execute", null);
            Assert.Equal(HttpStatusCode.Accepted, uncertain.StatusCode);
            var action = await uncertain.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("unknown", action.GetProperty("state").GetString());
            intentId = action.GetProperty("id").GetGuid();
            key = action.GetProperty("operationKey").GetString()!;
        }
        var sourceOperation = await source.GetFromJsonAsync<ResolveOps.Commerce.Contracts.OperationSnapshot>(
            $"{SimulatorTests.Root}/operations/{key}");
        Assert.NotNull(sourceOperation);
        await using var restarted = new ReplacementApiFactory(simulator);
        using var recovered = restarted.CreateClient();
        using var retry = await recovered.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var result = await retry.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(intentId, result.GetProperty("id").GetGuid());
        Assert.Equal(sourceOperation.Id, result.GetProperty("externalId").GetGuid());
        Assert.Equal(2, result.GetProperty("attemptCount").GetInt32());
        var after = (await source.GetFromJsonAsync<ResolveOps.Commerce.Contracts.OrderSnapshot>(
            $"{SimulatorTests.Root}/orders/{order}"))!;
        Assert.Equal(2, after.AvailableStock);
        Assert.Equal(1, after.ReplacedQuantity);
    }

    [Fact]
    public async Task High_value_replacement_requires_approval_and_resolves_only_after_verified_dispatch()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = SeedOrder(simulator, price: 12500);
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await CreateCase(client, order);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        proposed.EnsureSuccessStatusCode();
        using var blocked = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var problem = await blocked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("approval_required", problem.GetProperty("code").GetString());
        using var approved = await client.PostAsJsonAsync($"{path}/replacement/approve", new { approver = "local-approver" });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        using var executed = await client.PostAsync($"{path}/replacement/execute", null);
        executed.EnsureSuccessStatusCode();
        var action = await executed.Content.ReadFromJsonAsync<JsonElement>();
        using var beforeDispatch = await client.PostAsync($"{path}/replacement/reconcile", null);
        beforeDispatch.EnsureSuccessStatusCode();
        var waiting = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("awaiting_external", waiting.GetProperty("status").GetString());
        var key = action.GetProperty("operationKey").GetString();
        using var dispatch = await source.PostAsync($"{SimulatorTests.Root}/operations/{key}/dispatch", null);
        dispatch.EnsureSuccessStatusCode();
        using var reconciled = await client.PostAsync($"{path}/replacement/reconcile", null);
        Assert.Equal(HttpStatusCode.OK, reconciled.StatusCode);
        var resolved = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("resolved", resolved.GetProperty("status").GetString());
        var timeline = await client.GetFromJsonAsync<JsonElement>($"{path}/timeline");
        Assert.Single(timeline.EnumerateArray(), x => x.GetProperty("eventType").GetString() == "replacement.approved");
        Assert.Single(timeline.EnumerateArray(), x => x.GetProperty("eventType").GetString() == "replacement.dispatched");
    }

    [Fact]
    public async Task Canonical_proposal_uses_source_price_and_remains_open_until_dispatch()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var order = SeedOrder(simulator);
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await CreateCase(client, order);

        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.Created, proposed.StatusCode);
        var proposal = await proposed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3500, proposal.GetProperty("totalCents").GetInt64());
        Assert.Equal("ready", proposal.GetProperty("state").GetString());

        using var executed = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.OK, executed.StatusCode);
        var action = await executed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("succeeded", action.GetProperty("state").GetString());
        Assert.NotEqual(Guid.Empty, action.GetProperty("externalId").GetGuid());
        var customerCase = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("awaiting_external", customerCase.GetProperty("status").GetString());

        var after = await source.GetFromJsonAsync<ResolveOps.Commerce.Contracts.OrderSnapshot>(
            $"{SimulatorTests.Root}/orders/{order}");
        Assert.NotNull(after);
        Assert.Equal(2, after.AvailableStock);
        Assert.Equal(1, after.ReplacedQuantity);
    }

    internal static string SeedOrder(SimulatorFactory factory, int stock = 3, int quantity = 1,
        int price = 3500, DateTimeOffset? deliveredAt = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
        var reference = Guid.NewGuid().ToString("N");
        var sku = $"sku-{reference}";
        db.Inventory.Add(new InventoryItem
        {
            TenantId = Guid.Parse(SimulatorTests.Tenant),
            Sku = sku,
            AvailableQuantity = stock
        });
        db.Orders.Add(new CommerceOrder
        {
            TenantId = Guid.Parse(SimulatorTests.Tenant),
            Reference = reference,
            Sku = sku,
            PurchasedQuantity = quantity,
            UnitPriceCents = price,
            DeliveredAt = deliveredAt ?? FixedClock.Now.AddDays(-2)
        });
        db.SaveChanges();
        return reference;
    }

    internal static async Task<string> CreateCase(HttpClient client, string order)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{SimulatorTests.Root}/cases")
        {
            Content = JsonContent.Create(new
            {
                goal = "Replace the damaged item",
                orderReference = order,
                workflowKind = "damaged_item_replacement"
            })
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var created = await client.SendAsync(request);
        created.EnsureSuccessStatusCode();
        return created.Headers.Location!.ToString();
    }
}

public sealed class LostResponseHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private int lost;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var response = await base.SendAsync(request, ct);
        if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.Contains("/operations/", StringComparison.Ordinal)
            && Interlocked.Exchange(ref lost, 1) == 0)
        {
            response.Dispose();
            throw new HttpRequestException("Injected: source committed, response lost.");
        }
        return response;
    }
}

public sealed class DelayedCommitHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private HttpRequestMessage? delayed;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method == HttpMethod.Post && delayed is null)
        {
            delayed = new HttpRequestMessage(request.Method, request.RequestUri)
            {
                Content = new StringContent(await request.Content!.ReadAsStringAsync(ct), System.Text.Encoding.UTF8, "application/json")
            };
            throw new HttpRequestException("Injected: original request still queued after timeout.");
        }
        var response = await base.SendAsync(request, ct);
        if (request.Method == HttpMethod.Get && response.StatusCode == HttpStatusCode.NotFound && delayed is not null)
        {
            using var queued = delayed;
            delayed = null;
            using var committed = await base.SendAsync(queued, ct);
            committed.EnsureSuccessStatusCode();
        }
        return response;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) delayed?.Dispose();
        base.Dispose(disposing);
    }
}
