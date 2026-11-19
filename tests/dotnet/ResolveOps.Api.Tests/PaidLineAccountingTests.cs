using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ResolveOps.Commerce.Contracts;
using ResolveOps.Simulator;

namespace ResolveOps.Api.Tests;

public sealed class PaidLineAccountingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Multiple_paid_lines_keep_their_own_balances_even_when_the_SKU_is_shared(bool sameSku)
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory, quantity: 2);
        AddLine(factory, reference, sameSku);
        var before = await Read(client, reference);
        Assert.Equal(2, before.Lines.Count);
        Assert.Equal("USD", before.Currency);
        Assert.Equal(7000, before.Lines[0].RemainingRefundableCents);
        Assert.Equal(6000, before.Lines[1].RemainingRefundableCents);
        using var refund = await client.PostAsJsonAsync(Path(Key(), "refund"), new RefundRequest(reference, "line-2", 1, 1000, 1));
        Assert.Equal(HttpStatusCode.Created, refund.StatusCode);
        var primary = (await client.GetFromJsonAsync<OrderSnapshot>($"{SimulatorTests.Root}/orders/{reference}"))!;
        using var legacy = await client.PostAsJsonAsync(Path(Key()), new ReplacementRequest(reference, primary.Sku, 1, 3500, primary.DeliveredAt));
        Assert.Equal(HttpStatusCode.Created, legacy.StatusCode);
        using var replacement = await client.PostAsJsonAsync(Path(Key(), "replacement"), new LineReplacementRequest(reference, "line-2", 1, 3));
        Assert.Equal(HttpStatusCode.Created, replacement.StatusCode);
        using var final = await client.PostAsJsonAsync(Path(Key(), "refund"), new RefundRequest(reference, "line-2", 1, 2000, 4));
        Assert.Equal(HttpStatusCode.Created, final.StatusCode);
        var after = await Read(client, reference);
        Assert.Equal(5, after.Revision);
        Assert.Equal(1, after.Lines[0].ReplacedQuantity);
        Assert.Equal(0, after.Lines[0].RefundedQuantity);
        Assert.Equal(3500, after.Lines[0].RemainingRefundableCents);
        Assert.Equal(2, after.Lines[1].RefundedQuantity);
        Assert.Equal(3000, after.Lines[1].RefundedCents);
        Assert.Equal(1, after.Lines[1].ReplacedQuantity);
        Assert.Equal(0, after.Lines[1].RemainingRefundableCents);
        Assert.Equal(sameSku ? 1 : 2, after.Lines[1].AvailableStock);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
        Assert.Equal(4, await db.Operations.CountAsync(x => x.OrderReference == reference));
        Assert.Equal(3000, await db.Operations.Where(x => x.OrderReference == reference && x.Kind == "refund").SumAsync(x => x.AmountCents));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_refunds_commit_one_effect_for_same_or_different_keys(bool sameKey)
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory);
        var key = Key();
        var request = new RefundRequest(reference, "primary", 1, 3500, 1);
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => client.PostAsJsonAsync(
            Path(sameKey ? key : key + i, "refund"), request)));
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
            Assert.All(responses, x => Assert.True(x.StatusCode == HttpStatusCode.Created ||
                x.StatusCode == (sameKey ? HttpStatusCode.OK : HttpStatusCode.Conflict)));
            var after = await Read(client, reference);
            Assert.Equal(2, after.Revision);
            Assert.Equal(1, after.Lines[0].RefundedQuantity);
            Assert.Equal(3500, after.Lines[0].RefundedCents);
            Assert.Equal(3, after.Lines[0].AvailableStock);
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
            Assert.Single(await db.Operations.Where(x => x.OrderReference == reference).ToListAsync());
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refund_and_replacement_cannot_remedy_the_same_unit_even_through_legacy_routes(bool legacy)
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory);
        if (!legacy) AddLine(factory, reference, false, quantity: 1);
        var order = (await client.GetFromJsonAsync<OrderSnapshot>($"{SimulatorTests.Root}/orders/{reference}"))!;
        var replacement = legacy
            ? client.PostAsJsonAsync(Path(Key()), new ReplacementRequest(reference, order.Sku, 1, 3500, order.DeliveredAt))
            : client.PostAsJsonAsync(Path(Key(), "replacement"), new LineReplacementRequest(reference, "line-2", 1, 1));
        var refund = client.PostAsJsonAsync(Path(Key(), "refund"), new RefundRequest(reference, legacy ? "primary" : "line-2", 1, legacy ? 3500 : 2000, 1));
        var responses = await Task.WhenAll(replacement, refund);
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
            var line = (await Read(client, reference)).Lines[legacy ? 0 : 1];
            Assert.Equal(1, line.RefundedQuantity + line.ReplacedQuantity);
            Assert.Equal(0, line.RemainingRefundableCents);
            Assert.Equal(line.ReplacedQuantity == 1 ? 2 : 3, line.AvailableStock);
            using var scope = factory.Services.CreateScope();
            Assert.Single(await scope.ServiceProvider.GetRequiredService<CommerceDbContext>().Operations
                .Where(x => x.OrderReference == reference).ToListAsync());
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Theory]
    [InlineData(0, 1, 1, HttpStatusCode.BadRequest)]
    [InlineData(-1, 1, 1, HttpStatusCode.BadRequest)]
    [InlineData(3501, 1, 1, HttpStatusCode.Conflict)]
    [InlineData(long.MaxValue, 1, 1, HttpStatusCode.Conflict)]
    [InlineData(1, 0, 1, HttpStatusCode.BadRequest)]
    [InlineData(1, int.MaxValue, 1, HttpStatusCode.Conflict)]
    [InlineData(1, 1, 0, HttpStatusCode.BadRequest)]
    [InlineData(1, 1, 2, HttpStatusCode.Conflict)]
    public async Task Rejected_refunds_leave_balances_revision_stock_and_ledger_unchanged(long amount, int quantity, long revision, HttpStatusCode expected)
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory);
        var key = Key();
        using var response = await client.PostAsJsonAsync(Path(key, "refund"), new RefundRequest(reference, "primary", quantity, amount, revision));
        Assert.Equal(expected, response.StatusCode);
        var after = await Read(client, reference);
        Assert.Equal(1, after.Revision);
        Assert.Equal(0, after.Lines[0].RefundedCents);
        Assert.Equal(0, after.Lines[0].RefundedQuantity);
        Assert.Equal(3, after.Lines[0].AvailableStock);
        using var absent = await client.GetAsync(Path(key));
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
    }

    [Fact]
    public async Task A_key_cannot_be_reused_for_changed_amount_line_order_or_kind_and_refunds_cannot_be_dispatched()
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory, quantity: 2);
        AddLine(factory, reference, false);
        var key = Key();
        var payload = new RefundRequest(reference, "primary", 1, 1200, 1);
        using var first = await client.PostAsJsonAsync(Path(key, "refund"), payload);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        foreach (var changed in new[] { payload with { AmountCents = 1000 }, payload with { LineReference = "line-2" }, payload with { OrderReference = "missing" } })
        {
            using var conflict = await client.PostAsJsonAsync(Path(key, "refund"), changed);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }
        using var kind = await client.PostAsJsonAsync(Path(key, "replacement"), new LineReplacementRequest(reference, "primary", 1, 1));
        Assert.Equal(HttpStatusCode.Conflict, kind.StatusCode);
        using var dispatch = await client.PostAsync(Path(key, "dispatch"), null);
        Assert.Equal(HttpStatusCode.Conflict, dispatch.StatusCode);
        var operation = (await client.GetFromJsonAsync<OperationSnapshot>(Path(key)))!;
        Assert.Equal("refunded", operation.Status);
        Assert.Equal(1200, operation.AmountCents);
        Assert.Equal(2, (await Read(client, reference)).Revision);
    }

    [Fact]
    public async Task Refund_replay_after_restart_ignores_later_source_revision_and_retains_original_identity()
    {
        string reference;
        var key = Key();
        OperationSnapshot original;
        await using (var firstHost = new SimulatorFactory())
        {
            using var client = firstHost.CreateClient();
            reference = ReplacementTests.SeedOrder(firstHost, quantity: 2);
            using var first = await client.PostAsJsonAsync(Path(key, "refund"), new RefundRequest(reference, "primary", 1, 1200, 1));
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            original = (await first.Content.ReadFromJsonAsync<OperationSnapshot>())!;
            using var second = await client.PostAsJsonAsync(Path(Key(), "refund"), new RefundRequest(reference, "primary", 1, 3500, 2));
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        }
        await using var restarted = new SimulatorFactory();
        using var replayClient = restarted.CreateClient();
        using var replay = await replayClient.PostAsJsonAsync(Path(key, "refund"), new RefundRequest(reference, "primary", 1, 1200, 1));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(original, await replay.Content.ReadFromJsonAsync<OperationSnapshot>());
        var after = await Read(replayClient, reference);
        Assert.Equal(3, after.Revision);
        Assert.Equal(4700, after.Lines[0].RefundedCents);
        Assert.Equal(2, after.Lines[0].RefundedQuantity);
        Assert.Equal(0, after.Lines[0].RemainingRefundableCents);
        Assert.Equal(3, after.Lines[0].AvailableStock);
    }

    [Fact]
    public async Task Wrong_tenant_line_stale_replacement_and_no_stock_have_no_effect()
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory, stock: 0);
        using var tenant = await client.PostAsJsonAsync(Path(Key(), "refund").Replace(SimulatorTests.Tenant, "22222222-2222-2222-2222-222222222222"), new RefundRequest(reference, "primary", 1, 3500, 1));
        Assert.Equal(HttpStatusCode.NotFound, tenant.StatusCode);
        using var line = await client.PostAsJsonAsync(Path(Key(), "refund"), new RefundRequest(reference, "other", 1, 3500, 1));
        Assert.Equal(HttpStatusCode.NotFound, line.StatusCode);
        using var stock = await client.PostAsJsonAsync(Path(Key(), "replacement"), new LineReplacementRequest(reference, "primary", 1, 1));
        Assert.Equal(HttpStatusCode.Conflict, stock.StatusCode);
        using var stale = await client.PostAsJsonAsync(Path(Key(), "replacement"), new LineReplacementRequest(reference, "primary", 1, 2));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(1, (await Read(client, reference)).Revision);
        using var refund = await client.PostAsJsonAsync(Path(Key(), "refund"), new RefundRequest(reference, "primary", 1, 3500, 1));
        Assert.Equal(HttpStatusCode.Created, refund.StatusCode);
        Assert.Equal(0, (await Read(client, reference)).Lines[0].AvailableStock);
    }

    [Fact]
    public async Task Refund_amount_arithmetic_uses_64_bit_integer_cents()
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory, quantity: 2, price: int.MaxValue);
        using var refund = await client.PostAsJsonAsync(Path(Key(), "refund"), new RefundRequest(reference, "primary", 2, 4294967294L, 1));
        Assert.Equal(HttpStatusCode.Created, refund.StatusCode);
        Assert.Equal(4294967294L, (await Read(client, reference)).Lines[0].RefundedCents);
    }

    [Fact]
    public async Task Core_replacement_proposal_cannot_reuse_a_refunded_unit()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var reference = ReplacementTests.SeedOrder(simulator);
        using var refund = await source.PostAsJsonAsync(Path(Key(), "refund"), new RefundRequest(reference, "primary", 1, 1200, 1));
        Assert.Equal(HttpStatusCode.Created, refund.StatusCode);
        await using var core = new ReplacementApiFactory(simulator);
        using var client = core.CreateClient();
        var path = await ReplacementTests.CreateCase(client, reference);
        using var proposal = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.Conflict, proposal.StatusCode);
        Assert.Equal(2, (await Read(source, reference)).Revision);
    }

    [Theory]
    [InlineData(99, HttpStatusCode.OK)]
    [InlineData(100, HttpStatusCode.Conflict)]
    public async Task Purchase_reads_are_bounded_without_silently_truncating_lines(int additional, HttpStatusCode expected)
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
            var order = await db.Orders.SingleAsync(x => x.Reference == reference);
            db.OrderLines.AddRange(Enumerable.Range(0, additional).Select(i => new CommerceOrderLine
            {
                TenantId = order.TenantId,
                OrderReference = reference,
                Reference = $"line-{i:D3}",
                Sku = order.Sku,
                PurchasedQuantity = 1,
                UnitPriceCents = 100
            }));
            await db.SaveChangesAsync();
        }
        using var response = await client.GetAsync($"{SimulatorTests.Root}/purchases/{reference}");
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.OK)
            Assert.Equal(100, (await response.Content.ReadFromJsonAsync<PurchaseSnapshot>())!.Lines.Count);
    }

    [Fact]
    public async Task Different_orders_sharing_one_stock_unit_cannot_both_replace_it()
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var first = ReplacementTests.SeedOrder(factory, stock: 1);
        var second = ReplacementTests.SeedOrder(factory, stock: 1);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
            var firstOrder = await db.Orders.SingleAsync(x => x.Reference == first);
            var secondOrder = await db.Orders.SingleAsync(x => x.Reference == second);
            secondOrder.Sku = firstOrder.Sku;
            await db.SaveChangesAsync();
        }
        var responses = await Task.WhenAll(new[] { first, second }.Select(reference =>
            client.PostAsJsonAsync(Path(Key(), "replacement"), new LineReplacementRequest(reference, "primary", 1, 1))));
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal(0, (await Read(client, first)).Lines[0].AvailableStock);
            Assert.Equal(0, (await Read(client, second)).Lines[0].AvailableStock);
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
            Assert.Equal(1, await db.Operations.CountAsync(x => x.OrderReference == first || x.OrderReference == second));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    internal static void AddLine(SimulatorFactory factory, string reference, bool sameSku, int quantity = 3)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
        var order = db.Orders.Single(x => x.Reference == reference);
        var sku = sameSku ? order.Sku : $"extra-{reference}";
        if (!sameSku) db.Inventory.Add(new InventoryItem { TenantId = order.TenantId, Sku = sku, AvailableQuantity = 3 });
        db.OrderLines.Add(new CommerceOrderLine
        {
            TenantId = order.TenantId,
            OrderReference = reference,
            Reference = "line-2",
            Sku = sku,
            PurchasedQuantity = quantity,
            UnitPriceCents = 2000
        });
        db.SaveChanges();
    }

    private static string Key() => $"op:{Guid.NewGuid():N}";
    private static string Path(string key, string? suffix = null) => $"{SimulatorTests.Root}/operations/{key}" + (suffix is null ? "" : $"/{suffix}");
    private static async Task<PurchaseSnapshot> Read(HttpClient client, string reference) =>
        (await client.GetFromJsonAsync<PurchaseSnapshot>($"{SimulatorTests.Root}/purchases/{reference}"))!;
}
