using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ResolveOps.Api.Tests;

public sealed class RefundAccountingTests
{
    [Fact]
    public async Task Partial_refund_settles_one_paid_unit_without_touching_stock()
    {
        await using var factory = new SimulatorFactory();
        using var client = factory.CreateClient();
        var reference = ReplacementTests.SeedOrder(factory, quantity: 2);
        var key = $"refund:{Guid.NewGuid():N}";
        using var created = await client.PostAsJsonAsync($"{SimulatorTests.Root}/operations/{key}/refund", new
        {
            orderReference = reference,
            lineReference = "primary",
            quantity = 1,
            amountCents = 1200,
            expectedRevision = 1
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var result = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("refund", result.GetProperty("kind").GetString());
        Assert.Equal("refunded", result.GetProperty("status").GetString());
        Assert.Equal(1200, result.GetProperty("amountCents").GetInt64());
        var after = await client.GetFromJsonAsync<JsonElement>($"{SimulatorTests.Root}/purchases/{reference}");
        Assert.Equal(2, after.GetProperty("revision").GetInt64());
        var line = after.GetProperty("lines")[0];
        Assert.Equal(1, line.GetProperty("refundedQuantity").GetInt32());
        Assert.Equal(1200, line.GetProperty("refundedCents").GetInt64());
        Assert.Equal(3500, line.GetProperty("remainingRefundableCents").GetInt64());
        Assert.Equal(3, line.GetProperty("availableStock").GetInt32());
    }
}
