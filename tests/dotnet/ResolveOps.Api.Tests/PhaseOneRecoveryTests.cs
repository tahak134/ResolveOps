using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ResolveOps.Api.Persistence;
using ResolveOps.Commerce.Contracts;
using ResolveOps.Simulator;

namespace ResolveOps.Api.Tests;

public sealed class PhaseOneRecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expired_execution_lease_recovers_the_same_intent_after_core_restart(bool sourceCommitted)
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var reference = ReplacementTests.SeedOrder(simulator);
        var order = (await source.GetFromJsonAsync<OrderSnapshot>($"{SimulatorTests.Root}/orders/{reference}"))!;
        var intentId = Guid.NewGuid();
        var attemptId = Guid.NewGuid();
        var key = $"replacement:{intentId:N}";
        string path;
        await using (var first = new ReplacementApiFactory(simulator))
        {
            using var client = first.CreateClient();
            path = await ReplacementTests.CreateCase(client, reference);
            using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
            proposed.EnsureSuccessStatusCode();
            var proposalId = (await proposed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            using var scope = first.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CaseDbContext>();
            var proposal = await db.Proposals.SingleAsync(x => x.Id == proposalId);
            var customerCase = await db.Cases.SingleAsync(x => x.Id == proposal.CaseId);
            // Persist the exact crash cut: claim committed, but no definitive core result was saved.
            db.ActionIntents.Add(new ActionIntent
            {
                Id = intentId,
                TenantId = proposal.TenantId,
                ProposalId = proposalId,
                OperationKey = key,
                State = "executing",
                CurrentAttemptId = attemptId,
                AttemptCount = 1,
                LeaseUntil = FixedClock.Now.AddSeconds(30)
            });
            db.ActionAttempts.Add(new ActionAttempt
            {
                Id = attemptId,
                TenantId = proposal.TenantId,
                IntentId = intentId,
                Number = 1,
                StartedAt = FixedClock.Now
            });
            customerCase.Status = "executing";
            db.AuditEvents.Add(new CaseAuditEvent
            {
                Id = Guid.NewGuid(),
                TenantId = proposal.TenantId,
                CaseId = customerCase.Id,
                Sequence = ++customerCase.Version,
                EventType = "replacement.execution_started",
                OccurredAt = FixedClock.Now
            });
            await db.SaveChangesAsync();
            if (sourceCommitted)
            {
                using var committed = await source.PostAsJsonAsync($"{SimulatorTests.Root}/operations/{key}",
                    new ReplacementRequest(reference, order.Sku, 1, order.UnitPriceCents, order.DeliveredAt));
                Assert.Equal(HttpStatusCode.Created, committed.StatusCode);
            }
            using var active = await client.PostAsync($"{path}/replacement/execute", null);
            Assert.Equal(HttpStatusCode.Accepted, active.StatusCode);
            Assert.Equal(1, (await active.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("attemptCount").GetInt32());
        }
        var clock = new FixedClock { Current = FixedClock.Now.AddSeconds(31) };
        await using var restarted = new ReplacementApiFactory(simulator, clock: clock);
        using var recovered = restarted.CreateClient();
        using var response = await recovered.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var action = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(intentId, action.GetProperty("id").GetGuid());
        Assert.Equal(key, action.GetProperty("operationKey").GetString());
        Assert.Equal(2, action.GetProperty("attemptCount").GetInt32());
        var after = (await source.GetFromJsonAsync<OrderSnapshot>($"{SimulatorTests.Root}/orders/{reference}"))!;
        Assert.Equal(2, after.AvailableStock);
        Assert.Equal(1, after.ReplacedQuantity);
        using var restartedScope = restarted.Services.CreateScope();
        var persisted = restartedScope.ServiceProvider.GetRequiredService<CaseDbContext>();
        var attempts = await persisted.ActionAttempts.AsNoTracking().Where(x => x.IntentId == intentId).OrderBy(x => x.Number).ToListAsync();
        Assert.Equal(2, attempts.Count);
        Assert.Equal("unknown", attempts[0].Outcome);
        Assert.Equal("lease_expired", attempts[0].ErrorCode);
        Assert.Equal("succeeded", attempts[1].Outcome);
        Assert.All(attempts, x => Assert.NotNull(x.FinishedAt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changed_price_or_delivery_snapshot_rejects_the_proposal_without_a_source_effect(bool changeDelivery)
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var reference = ReplacementTests.SeedOrder(simulator);
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, reference);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        proposed.EnsureSuccessStatusCode();
        using (var scope = simulator.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
            var order = await db.Orders.SingleAsync(x => x.Reference == reference);
            if (changeDelivery) order.DeliveredAt = order.DeliveredAt.AddMinutes(1);
            else order.UnitPriceCents = 3501;
            await db.SaveChangesAsync();
        }
        using var rejected = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        var action = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("source_changed", action.GetProperty("lastErrorCode").GetString());
        var after = (await source.GetFromJsonAsync<OrderSnapshot>($"{SimulatorTests.Root}/orders/{reference}"))!;
        Assert.Equal(3, after.AvailableStock);
        Assert.Equal(0, after.ReplacedQuantity);
        using var absent = await source.GetAsync($"{SimulatorTests.Root}/operations/{action.GetProperty("operationKey").GetString()}");
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
    }

    [Fact]
    public async Task Approval_for_a_different_hash_cannot_authorize_execution()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var reference = ReplacementTests.SeedOrder(simulator, price: 12500);
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, reference);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        proposed.EnsureSuccessStatusCode();
        var proposalId = (await proposed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var approved = await client.PostAsJsonAsync($"{path}/replacement/approve", new { approver = "local-approver" });
        approved.EnsureSuccessStatusCode();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CaseDbContext>();
        var approval = await db.Approvals.SingleAsync(x => x.ProposalId == proposalId);
        approval.CanonicalHash = new string('0', 64); // Fault fixture, not an exposed mutation endpoint.
        await db.SaveChangesAsync();
        using var blocked = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.False(await db.ActionIntents.AnyAsync(x => x.ProposalId == proposalId));
        var after = (await source.GetFromJsonAsync<OrderSnapshot>($"{SimulatorTests.Root}/orders/{reference}"))!;
        Assert.Equal(3, after.AvailableStock);
        Assert.Equal(0, after.ReplacedQuantity);
    }

    [Theory]
    [InlineData(2, 5000, 10000, "ready")]
    [InlineData(3, 3500, 10500, "awaiting_approval")]
    public async Task Proposal_recomputes_covered_quantity_value_in_integer_cents(int quantity, int price, long total, string state)
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var reference = ReplacementTests.SeedOrder(simulator, quantity: quantity, price: price);
        await using var factory = new ReplacementApiFactory(simulator);
        using var client = factory.CreateClient();
        var path = await ReplacementTests.CreateCase(client, reference);
        using var response = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity });
        response.EnsureSuccessStatusCode();
        var proposal = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(total, proposal.GetProperty("totalCents").GetInt64());
        Assert.Equal(state, proposal.GetProperty("state").GetString());
    }
}
