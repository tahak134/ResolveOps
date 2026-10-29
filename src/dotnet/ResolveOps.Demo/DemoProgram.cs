using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ResolveOps.Api.Persistence;
using ResolveOps.Simulator;

namespace ResolveOps.Demo;

public static class DemoProgram
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length > 1 || args.Length == 1 && args[0] != "--seed-only")
                throw new InvalidOperationException("Usage: ResolveOps.Demo [--seed-only]");
            if (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") is not ("Development" or "Testing"))
                throw new InvalidOperationException("The synthetic demo is Development/Testing-only.");
            var coreConnection = new NpgsqlConnectionStringBuilder(Required("ConnectionStrings__Core"));
            var sourceConnection = new NpgsqlConnectionStringBuilder(Required("ConnectionStrings__Commerce"));
            if (coreConnection.Database != "resolveops_core" || sourceConnection.Database != "resolveops_sim" ||
                coreConnection.Host != "postgres" || sourceConnection.Host != "postgres")
                throw new InvalidOperationException("The CLI demo requires the Compose development databases on postgres; tests use the runner with isolated hosts.");
            await using var core = new CaseDbContext(new DbContextOptionsBuilder<CaseDbContext>().UseNpgsql(coreConnection.ConnectionString).Options);
            await using var source = new CommerceDbContext(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(sourceConnection.ConnectionString).Options);
            using var api = new HttpClient { BaseAddress = new Uri("http://api:8080"), Timeout = TimeSpan.FromSeconds(30) };
            using var commerce = new HttpClient { BaseAddress = new Uri("http://simulator:8080"), Timeout = TimeSpan.FromSeconds(30) };
            var report = await new DemoRunner(source, core, api, commerce, TimeProvider.System).RunAsync(seedOnly: args.Length == 1);
            report = report with { CaseUrl = $"http://localhost:18180/api/v1/tenants/{CaseDbContext.NorthstarTenantId}/cases/{report.CaseId}" };
            Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Demo failed: {exception.Message}");
            return 1;
        }
    }

    private static string Required(string name) => Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"{name} is required; run through Docker Compose.");
}
