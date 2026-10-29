using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ResolveOps.Api.Persistence;
using ResolveOps.Demo;
using ResolveOps.Simulator;

namespace ResolveOps.Api.Tests;

public sealed class PhaseOneAcceptanceTests
{
    [Fact]
    public async Task Repeated_demos_preserve_prior_stock_and_results_survive_recreated_hosts()
    {
        DemoReport original;
        await using (var simulator = new SimulatorFactory())
        {
            using var commerce = simulator.CreateClient();
            await using var factory = new ReplacementApiFactory(simulator);
            using var api = factory.CreateClient();
            using var sourceScope = simulator.Services.CreateScope();
            using var coreScope = factory.Services.CreateScope();
            var source = sourceScope.ServiceProvider.GetRequiredService<CommerceDbContext>();
            var core = coreScope.ServiceProvider.GetRequiredService<CaseDbContext>();
            var runner = new DemoRunner(source, core, api, commerce, new FixedClock());
            original = await runner.RunAsync(seedOnly: false);
            var next = await runner.RunAsync(seedOnly: false);
            Assert.NotEqual(original.CaseId, next.CaseId);
            Assert.NotEqual(original.OrderReference, next.OrderReference);
            Assert.Equal(2, (await source.Inventory.AsNoTracking().SingleAsync(x => x.Sku == original.OrderReference)).AvailableQuantity);
        }
        await using var restartedSource = new SimulatorFactory();
        using var sourceClient = restartedSource.CreateClient();
        await using var restartedCore = new ReplacementApiFactory(restartedSource);
        using var client = restartedCore.CreateClient();
        var path = $"{SimulatorTests.Root}/cases/{original.CaseId}";
        var persisted = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(path);
        Assert.Equal("resolved", persisted.GetProperty("status").GetString());
        var operation = await sourceClient.GetFromJsonAsync<ResolveOps.Commerce.Contracts.OperationSnapshot>(
            $"{SimulatorTests.Root}/operations/{original.OperationKey}");
        Assert.NotNull(operation);
        Assert.Equal(original.ExternalId, operation.Id);
        Assert.Equal("dispatched", operation.Status);
    }

    [Fact]
    public async Task Full_demo_verifies_approval_binding_dispatch_and_the_persisted_external_result()
    {
        await using var simulator = new SimulatorFactory();
        using var commerce = simulator.CreateClient();
        await using var factory = new ReplacementApiFactory(simulator);
        using var api = factory.CreateClient();
        using var sourceScope = simulator.Services.CreateScope();
        using var coreScope = factory.Services.CreateScope();
        var source = sourceScope.ServiceProvider.GetRequiredService<CommerceDbContext>();
        var core = coreScope.ServiceProvider.GetRequiredService<CaseDbContext>();
        var report = await new DemoRunner(source, core, api, commerce, new FixedClock()).RunAsync(seedOnly: false);

        Assert.Equal("resolved", report.Status);
        Assert.Equal(3, report.InitialStock);
        Assert.Equal(2, report.FinalStock);
        Assert.Equal(1, report.ReplacedQuantity);
        Assert.Equal(1, report.AttemptCount);
        var intent = await core.ActionIntents.AsNoTracking().SingleAsync(x => x.Id == report.IntentId);
        Assert.Equal(report.ExternalId, intent.ExternalId);
        var approval = await core.Approvals.AsNoTracking().SingleAsync(x => x.ProposalId == report.ProposalId);
        Assert.Equal(report.CanonicalHash, approval.CanonicalHash);
        var attempt = await core.ActionAttempts.AsNoTracking().SingleAsync(x => x.IntentId == report.IntentId);
        Assert.Equal("succeeded", attempt.Outcome);
        Assert.NotNull(attempt.FinishedAt);
        Assert.Single(await core.AuditEvents.Where(x => x.CaseId == report.CaseId && x.EventType == "replacement.dispatched").ToListAsync());
    }

    [Fact]
    public async Task Seed_command_creates_a_real_approval_required_proposal_without_an_action_or_stock_effect()
    {
        await using var simulator = new SimulatorFactory();
        using var commerce = simulator.CreateClient();
        await using var factory = new ReplacementApiFactory(simulator);
        using var api = factory.CreateClient();
        using var sourceScope = simulator.Services.CreateScope();
        using var coreScope = factory.Services.CreateScope();
        var source = sourceScope.ServiceProvider.GetRequiredService<CommerceDbContext>();
        var core = coreScope.ServiceProvider.GetRequiredService<CaseDbContext>();
        var report = await new DemoRunner(source, core, api, commerce, new FixedClock()).RunAsync(seedOnly: true);

        Assert.Equal("awaiting_approval", report.Status);
        Assert.Null(report.IntentId);
        Assert.Equal(3, report.FinalStock);
        var proposal = await core.Proposals.AsNoTracking().SingleAsync(x => x.Id == report.ProposalId);
        Assert.Equal(12500, proposal.TotalCents);
        Assert.Equal("awaiting_approval", proposal.State);
        Assert.Equal(report.CanonicalHash, proposal.CanonicalHash);
        Assert.False(await core.ActionIntents.AnyAsync(x => x.ProposalId == report.ProposalId));
        Assert.True(await core.Messages.AnyAsync(x => x.CaseId == report.CaseId));
    }
}
