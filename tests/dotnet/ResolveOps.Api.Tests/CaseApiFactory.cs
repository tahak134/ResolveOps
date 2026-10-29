using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace ResolveOps.Api.Tests;

public class CaseApiFactory(bool migrateOnStartup = true) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var connection = Environment.GetEnvironmentVariable("RESOLVEOPS_TEST_CONNECTION")
            ?? throw new InvalidOperationException("Run tests with docker compose run --rm tools.");
        var database = new NpgsqlConnectionStringBuilder(connection).Database;
        if (database != "resolveops_tests")
            throw new InvalidOperationException("Integration tests require the isolated resolveops_tests database.");

        if (!migrateOnStartup)
        {
            connection = new NpgsqlConnectionStringBuilder(connection)
            {
                Database = "resolveops_empty_tests"
            }.ConnectionString;
        }

        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Core"] = connection,
                ["Database:MigrateOnStartup"] = migrateOnStartup.ToString()
            }));
    }
}
