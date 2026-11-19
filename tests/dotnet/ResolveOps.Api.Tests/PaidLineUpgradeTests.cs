using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ResolveOps.Commerce.Contracts;
using ResolveOps.Simulator;

namespace ResolveOps.Api.Tests;

public sealed class PaidLineUpgradeTests
{
    [Fact]
    public async Task Additive_upgrade_preserves_paid_balances_and_the_original_Phase_1_operation_hash_and_identity()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("RESOLVEOPS_TEST_CONNECTION"));
        if (connection.Database != "resolveops_tests") throw new InvalidOperationException("Use isolated test databases.");
        connection.Database = "resolveops_sim_tests";
        var schema = $"phase2_upgrade_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(connection.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", admin);
            await create.ExecuteNonQueryAsync();
        }
        connection.SearchPath = schema;
        await using var db = new CommerceDbContext(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connection.ConnectionString).Options);
        await db.GetService<IMigrator>().MigrateAsync("20261028145110_CommerceOperations");
        var tenant = Guid.Parse(SimulatorTests.Tenant);
        var id = Guid.NewGuid();
        var key = "replacement:prior-operation";
        var delivered = FixedClock.Now.AddDays(-2);
        var request = new ReplacementRequest("prior-order", "prior-sku", 1, 3500, delivered);
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
        await using (var old = new NpgsqlConnection(connection.ConnectionString))
        {
            await old.OpenAsync();
            await using var seed = new NpgsqlCommand("""
                INSERT INTO "Inventory" ("TenantId", "Sku", "AvailableQuantity") VALUES (@tenant, 'prior-sku', 2);
                INSERT INTO "Orders" ("TenantId", "Reference", "Sku", "PurchasedQuantity", "ReplacedQuantity", "UnitPriceCents", "DeliveredAt")
                    VALUES (@tenant, 'prior-order', 'prior-sku', 1, 1, 3500, @delivered);
                INSERT INTO "Operations" ("TenantId", "OperationKey", "Id", "RequestHash", "OrderReference", "Sku", "Quantity", "Status")
                    VALUES (@tenant, @key, @id, @hash, 'prior-order', 'prior-sku', 1, 'dispatched');
                """, old);
            seed.Parameters.AddWithValue("tenant", tenant);
            seed.Parameters.AddWithValue("delivered", delivered);
            seed.Parameters.AddWithValue("key", key);
            seed.Parameters.AddWithValue("id", id);
            seed.Parameters.AddWithValue("hash", hash);
            await seed.ExecuteNonQueryAsync();
        }
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        await using var factory = new UpgradedSimulatorFactory(connection.ConnectionString);
        using var client = factory.CreateClient();
        using var replay = await client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/{key}", request);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var result = (await replay.Content.ReadFromJsonAsync<OperationSnapshot>())!;
        Assert.Equal(id, result.Id);
        Assert.Equal("dispatched", result.Status);
        Assert.Equal("replacement", result.Kind);
        var purchase = (await client.GetFromJsonAsync<PurchaseSnapshot>($"{SimulatorTests.Root}/purchases/prior-order"))!;
        Assert.Equal(1, purchase.Revision);
        Assert.Equal(2, purchase.Lines[0].AvailableStock);
        Assert.Equal(1, purchase.Lines[0].ReplacedQuantity);
        Assert.Equal(0, purchase.Lines[0].RefundedQuantity);
        Assert.Equal(hash, (await db.Operations.SingleAsync(x => x.Id == id)).RequestHash);
        Assert.Single(await db.Operations.Where(x => x.OrderReference == "prior-order").ToListAsync());
        // Preserve this unique test namespace; never reset/drop an application schema.
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Database_constraints_reject_overlapping_remedies_even_outside_HTTP(bool additional)
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory);
        if (additional) PaidLineAccountingTests.AddLine(factory, reference, false, quantity: 1);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
        var tenant = Guid.Parse(SimulatorTests.Tenant);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => additional
            ? db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"OrderLines\" SET \"RefundedQuantity\" = 1, \"ReplacedQuantity\" = 1 WHERE \"TenantId\" = {tenant} AND \"OrderReference\" = {reference}")
            : db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Orders\" SET \"RefundedQuantity\" = 1, \"ReplacedQuantity\" = 1 WHERE \"TenantId\" = {tenant} AND \"Reference\" = {reference}"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.Equal(additional ? "CK_Line_Remedy" : "CK_Order_Remedy", exception.ConstraintName);
    }

    [Theory]
    [InlineData("{\"orderReference\":\"missing\",\"lineReference\":\"primary\",\"quantity\":1,\"amountCents\":1,\"expectedRevision\":1,\"extra\":true}")]
    [InlineData("{\"orderReference\":\"missing\",\"lineReference\":\"primary\",\"quantity\":1,\"amountCents\":1.5,\"expectedRevision\":1}")]
    [InlineData("{\"orderReference\":\"missing\",\"lineReference\":null,\"quantity\":1,\"amountCents\":1,\"expectedRevision\":1}")]
    [InlineData("{\"orderReference\":\"missing\",\"lineReference\":\"primary\",\"quantity\":1,\"amountCents\":1}")]
    public async Task Invalid_refund_contracts_are_client_errors(string json)
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        using var body = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var result = await client.PostAsync($"{SimulatorTests.Root}/operations/{Guid.NewGuid():N}/refund", body);
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
    }

    private sealed class UpgradedSimulatorFactory(string connection) : WebApplicationFactory<SimulatorProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Commerce"] = connection,
                ["Database:MigrateOnStartup"] = "true"
            }));
        }
    }
}
