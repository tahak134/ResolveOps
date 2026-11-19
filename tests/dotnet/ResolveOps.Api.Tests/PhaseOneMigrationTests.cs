using Microsoft.EntityFrameworkCore;
using Npgsql;
using ResolveOps.Api.Persistence;
using ResolveOps.Simulator;

namespace ResolveOps.Api.Tests;

public sealed class PhaseOneMigrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Complete_migration_chain_applies_and_reapplies_in_a_fresh_PostgreSQL_namespace(bool commerce)
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("RESOLVEOPS_TEST_CONNECTION"));
        if (connection.Database != "resolveops_tests")
            throw new InvalidOperationException("Migration acceptance requires the isolated test databases.");
        if (commerce) connection.Database = "resolveops_sim_tests";
        var schema = $"phase1_{(commerce ? "sim" : "core")}_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(connection.ConnectionString))
        {
            await admin.OpenAsync();
            // Identifier consists solely of a fixed prefix and a generated hexadecimal GUID.
            await using var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", admin);
            await create.ExecuteNonQueryAsync();
        }
        connection.SearchPath = schema;
        await using DbContext db = commerce
            ? new CommerceDbContext(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connection.ConnectionString).Options)
            : new CaseDbContext(new DbContextOptionsBuilder<CaseDbContext>().UseNpgsql(connection.ConnectionString).Options);
        Assert.NotEmpty(await db.Database.GetPendingMigrationsAsync());
        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(commerce ? 6 : 3, (await db.Database.GetAppliedMigrationsAsync()).Count());
        await db.Database.MigrateAsync();
        await using var verify = new NpgsqlConnection(connection.ConnectionString);
        await verify.OpenAsync();
        await using var tables = new NpgsqlCommand("SELECT table_name FROM information_schema.tables WHERE table_schema = @schema", verify);
        tables.Parameters.AddWithValue("schema", schema);
        await using var reader = await tables.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        var expected = commerce
            ? new[] { "Inventory", "Orders", "OrderLines", "Operations", "Scenarios", "ClockCommands", "SourceEvents", "__EFMigrationsHistory" }
            : new[] { "Tenants", "Cases", "Messages", "WorkflowCommands", "Proposals", "Approvals", "ActionIntents", "ActionAttempts", "AuditEvents", "__EFMigrationsHistory" };
        Assert.All(expected, name => Assert.Contains(name, names));
        if (db is CaseDbContext core)
            Assert.Equal(CaseDbContext.NorthstarTenantId, (await core.Tenants.SingleAsync()).Id);
        // Keep the uniquely named test-only schema as evidence; no application schema is reset/dropped.
    }
}
