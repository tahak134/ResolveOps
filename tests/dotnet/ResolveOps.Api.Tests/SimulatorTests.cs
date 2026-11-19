using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;
using ResolveOps.Commerce.Contracts;
using ResolveOps.Simulator;

namespace ResolveOps.Api.Tests;

public sealed class SimulatorFactory(bool evaluatorEnabled = false) : WebApplicationFactory<SimulatorProgram>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var connection = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("RESOLVEOPS_TEST_CONNECTION"));
        if (connection.Database != "resolveops_tests")
            throw new InvalidOperationException("Use the isolated test database configuration.");
        connection.Database = "resolveops_sim_tests";
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Commerce"] = connection.ConnectionString,
                ["Database:MigrateOnStartup"] = "true",
                ["Evaluator:Enabled"] = evaluatorEnabled.ToString(),
                ["Evaluator:ApiKey"] = evaluatorEnabled ? "test-only-evaluator-credentials-32-plus" : "",
                ["Evaluator:SigningKey"] = evaluatorEnabled ? "test-only-source-event-signing-32-plus" : ""
            }));
    }
}

public sealed class SimulatorTests
{
    internal const string Tenant = "11111111-1111-1111-1111-111111111111";
    internal static string Root => $"/api/v1/tenants/{Tenant}";

    [Theory]
    [InlineData(0, HttpStatusCode.BadRequest)]
    [InlineData(-1, HttpStatusCode.BadRequest)]
    [InlineData(2, HttpStatusCode.Conflict)]
    public async Task Invalid_quantity_never_changes_stock_or_creates_an_operation(int quantity, HttpStatusCode expected)
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory);
        var order = (await client.GetFromJsonAsync<OrderSnapshot>($"{Root}/orders/{reference}"))!;
        var key = $"replacement:{Guid.NewGuid():N}";
        using var response = await client.PostAsJsonAsync($"{Root}/operations/{key}",
            new ReplacementRequest(reference, order.Sku, quantity, order.UnitPriceCents, order.DeliveredAt));
        Assert.Equal(expected, response.StatusCode);
        var after = (await client.GetFromJsonAsync<OrderSnapshot>($"{Root}/orders/{reference}"))!;
        Assert.Equal(3, after.AvailableStock);
        Assert.Equal(0, after.ReplacedQuantity);
        using var missing = await client.GetAsync($"{Root}/operations/{key}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_source_requests_cannot_oversubscribe_an_order(bool sameKey)
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory);
        var order = (await client.GetFromJsonAsync<OrderSnapshot>($"{Root}/orders/{reference}"))!;
        var key = $"replacement:{Guid.NewGuid():N}";
        var payload = new ReplacementRequest(reference, order.Sku, 1, order.UnitPriceCents, order.DeliveredAt);
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            client.PostAsJsonAsync($"{Root}/operations/{(sameKey ? key : key + i)}", payload)));
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
            Assert.All(responses, x => Assert.True(x.StatusCode == HttpStatusCode.Created ||
                x.StatusCode == (sameKey ? HttpStatusCode.OK : HttpStatusCode.Conflict)));
            var after = (await client.GetFromJsonAsync<OrderSnapshot>($"{Root}/orders/{reference}"))!;
            Assert.Equal(2, after.AvailableStock);
            Assert.Equal(1, after.ReplacedQuantity);
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task Source_preconditions_and_tenant_scope_cannot_be_bypassed()
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory);
        var order = (await client.GetFromJsonAsync<OrderSnapshot>($"{Root}/orders/{reference}"))!;
        var payload = new ReplacementRequest(reference, order.Sku, 1, 1, order.DeliveredAt);
        using var changed = await client.PostAsJsonAsync($"{Root}/operations/{Guid.NewGuid():N}", payload);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        var otherRoot = "/api/v1/tenants/22222222-2222-2222-2222-222222222222";
        using var wrongTenant = await client.PostAsJsonAsync($"{otherRoot}/operations/{Guid.NewGuid():N}",
            payload with { ExpectedUnitPriceCents = 3500 });
        Assert.Equal(HttpStatusCode.NotFound, wrongTenant.StatusCode);
        var after = (await client.GetFromJsonAsync<OrderSnapshot>($"{Root}/orders/{reference}"))!;
        Assert.Equal(3, after.AvailableStock);
    }

    [Fact]
    public async Task Malformed_source_request_is_a_client_error()
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        using var content = new StringContent("{broken", System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"{Root}/operations/{Guid.NewGuid():N}", content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Replacement_decrements_stock_once_and_replays_the_original_operation()
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory);
        var before = (await client.GetFromJsonAsync<OrderSnapshot>($"{Root}/orders/{reference}"))!;
        var key = $"replacement:{Guid.NewGuid():N}";
        var request = new ReplacementRequest(reference, before.Sku, 1, before.UnitPriceCents, before.DeliveredAt);
        using var created = await client.PostAsJsonAsync($"{Root}/operations/{key}", request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var replay = await client.PostAsJsonAsync($"{Root}/operations/{key}", request);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var original = (await created.Content.ReadFromJsonAsync<OperationSnapshot>())!;
        var duplicate = (await replay.Content.ReadFromJsonAsync<OperationSnapshot>())!;
        Assert.Equal(original.Id, duplicate.Id);
        var after = (await client.GetFromJsonAsync<OrderSnapshot>($"{Root}/orders/{reference}"))!;
        Assert.Equal(2, after.AvailableStock);
        Assert.Equal(1, after.ReplacedQuantity);
        using var changed = await client.PostAsJsonAsync($"{Root}/operations/{key}", request with { Quantity = 2 });
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
    }

    [Fact]
    public async Task Simulator_exposes_a_delivered_order_and_its_stock()
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync($"{Root}/orders/order-demo-104");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = await response.Content.ReadFromJsonAsync<OrderSnapshot>();
        Assert.NotNull(order);
        Assert.Equal("MUG-BLUE", order.Sku);
        Assert.Equal(3500, order.UnitPriceCents);
        Assert.Equal(1, order.PurchasedQuantity);
        Assert.True(order.AvailableStock >= 0);
    }
}
