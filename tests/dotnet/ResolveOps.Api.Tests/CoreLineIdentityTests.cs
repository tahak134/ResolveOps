using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ResolveOps.Commerce.Contracts;

namespace ResolveOps.Api.Tests;

public sealed class CoreLineIdentityTests
{
    [Fact]
    public async Task Same_SKU_secondary_line_result_cannot_satisfy_a_primary_line_intent()
    {
        await using var simulator = new SimulatorFactory();
        using var source = simulator.CreateClient();
        var reference = ReplacementTests.SeedOrder(simulator);
        PaidLineAccountingTests.AddLine(simulator, reference, sameSku: true, quantity: 1);
        await using var core = new ReplacementApiFactory(simulator, inner => new NoInitialCommitHandler(inner));
        using var client = core.CreateClient();
        var path = await ReplacementTests.CreateCase(client, reference);
        using var proposed = await client.PostAsJsonAsync($"{path}/replacement/propose", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.Created, proposed.StatusCode);
        using var unknown = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        var action = await unknown.Content.ReadFromJsonAsync<JsonElement>();
        var key = action.GetProperty("operationKey").GetString();
        // Construct a real source operation under the known key, but for the wrong paid line.
        using var wrongLine = await source.PostAsJsonAsync($"{SimulatorTests.Root}/operations/{key}/replacement",
            new LineReplacementRequest(reference, "line-2", 1, 1));
        Assert.Equal(HttpStatusCode.Created, wrongLine.StatusCode);
        using var dispatched = await source.PostAsync($"{SimulatorTests.Root}/operations/{key}/dispatch", null);
        Assert.Equal(HttpStatusCode.OK, dispatched.StatusCode);
        using var retry = await client.PostAsync($"{path}/replacement/execute", null);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        using var reconcile = await client.PostAsync($"{path}/replacement/reconcile", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, reconcile.StatusCode);
        var customerCase = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.NotEqual("resolved", customerCase.GetProperty("status").GetString());
        var purchase = (await source.GetFromJsonAsync<PurchaseSnapshot>($"{SimulatorTests.Root}/purchases/{reference}"))!;
        Assert.Equal(0, purchase.Lines[0].ReplacedQuantity);
        Assert.Equal(1, purchase.Lines[1].ReplacedQuantity);
        Assert.Equal(2, purchase.Lines[0].AvailableStock);
    }

    private sealed class NoInitialCommitHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private int failed;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.Contains("/operations/", StringComparison.Ordinal) &&
                Interlocked.Exchange(ref failed, 1) == 0)
                throw new HttpRequestException("Injected: request did not reach source commit.");
            return base.SendAsync(request, ct);
        }
    }
}
