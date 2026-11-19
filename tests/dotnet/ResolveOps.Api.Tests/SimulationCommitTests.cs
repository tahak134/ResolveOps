using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ResolveOps.Commerce.Contracts;
using ResolveOps.Simulator;

namespace ResolveOps.Api.Tests;

public sealed class SimulationCommitTests
{
    [Fact]
    public async Task Response_fault_occurrence_is_already_durable_at_the_business_commit_boundary()
    {
        var id = Guid.NewGuid();
        var probe = new CommitProbe(id);
        await using var baseFactory = new SimulatorFactory(evaluatorEnabled: true);
        await using var factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<CommerceDbContext>(options => options.AddInterceptors(probe))));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Evaluator-Key", SimulationClockTests.EvaluatorKey);
        using var seeded = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(faults:
            [new { point = "refund.after_commit_before_response", occurrence = 1, effect = "connection_drop" }]));
        Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
        await Assert.ThrowsAnyAsync<Exception>(() => client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/refund:atomic-{id:N}/refund",
            new RefundRequest($"eval-{id:N}", "primary", 1, 1200, 1)));
        Assert.Equal(1, probe.FirstCommittedOccurrence);
        using var lookup = await client.GetAsync($"{SimulatorTests.Root}/operations/refund:atomic-{id:N}");
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        var publicResult = await lookup.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(publicResult.TryGetProperty("responseFault", out _));
        using var scope = factory.Services.CreateScope();
        var operation = await scope.ServiceProvider.GetRequiredService<CommerceDbContext>().Operations
            .SingleAsync(x => x.OrderReference == $"eval-{id:N}");
        Assert.Equal("connection_drop", operation.ResponseFault);
        Assert.Equal(1, operation.ResponseFaultOccurrence);
    }

    private sealed class CommitProbe(Guid id) : DbTransactionInterceptor
    {
        private long first = -1;
        public long FirstCommittedOccurrence => Interlocked.Read(ref first);

        public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (FirstCommittedOccurrence != -1) return;
            var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("RESOLVEOPS_TEST_CONNECTION"));
            if (connection.Database != "resolveops_tests") throw new InvalidOperationException("Use isolated test databases.");
            connection.Database = "resolveops_sim_tests";
            await using var observer = new NpgsqlConnection(connection.ConnectionString);
            await observer.OpenAsync(CancellationToken.None);
            // A separate connection observes committed truth before the request continuation runs.
            await using var command = new NpgsqlCommand("""
                SELECT "VisitsJson" FROM "Scenarios" s WHERE "TenantId" = @tenant AND "Id" = @id
                AND EXISTS (SELECT 1 FROM "Operations" o WHERE o."TenantId" = s."TenantId" AND o."OrderReference" = @reference)
                """, observer);
            command.Parameters.AddWithValue("tenant", Guid.Parse(SimulatorTests.Tenant));
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("reference", $"eval-{id:N}");
            if (await command.ExecuteScalarAsync(CancellationToken.None) is string raw)
            {
                using var document = JsonDocument.Parse(raw);
                var occurrence = document.RootElement.TryGetProperty("refund.after_commit_before_response", out var value) ? value.GetInt64() : 0;
                Interlocked.CompareExchange(ref first, occurrence, -1);
            }
        }
    }
}
