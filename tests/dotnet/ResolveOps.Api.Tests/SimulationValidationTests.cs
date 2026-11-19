using System.Net;
using System.Net.Http.Json;
using ResolveOps.Commerce.Contracts;

namespace ResolveOps.Api.Tests;

public sealed class SimulationValidationTests
{
    [Theory]
    [InlineData("quantity", "before_commit")]
    [InlineData("amount", "before_commit")]
    [InlineData("revision", "before_commit")]
    [InlineData("line", "before_commit")]
    [InlineData("quantity", "request")]
    public async Task Malformed_commands_do_not_consume_the_next_scheduled_fault(string invalidField, string point)
    {
        await using var factory = new SimulatorFactory(evaluatorEnabled: true);
        using var client = SimulationClockTests.Evaluator(factory);
        var id = Guid.NewGuid();
        using var seeded = await client.PutAsJsonAsync(SimulationClockTests.Root(id), SimulationClockTests.Definition(faults:
            [new { point = "refund." + point, occurrence = 1, effect = point == "request" ? "http_429" : "fail" }]));
        Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
        var valid = new RefundRequest($"eval-{id:N}", "primary", 1, 1200, 1);
        var invalid = invalidField switch
        {
            "quantity" => valid with { Quantity = 0 },
            "amount" => valid with { AmountCents = 0 },
            "revision" => valid with { ExpectedRevision = 0 },
            _ => valid with { LineReference = "" }
        };
        var path = $"{SimulatorTests.Root}/operations/refund:validation-{id:N}/refund";
        using var rejected = await client.PostAsJsonAsync(path, invalid);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        using var scheduled = await client.PostAsJsonAsync(path, valid);
        Assert.Equal(point == "request" ? HttpStatusCode.TooManyRequests : HttpStatusCode.ServiceUnavailable, scheduled.StatusCode);
        using var committed = await client.PostAsJsonAsync(path, valid);
        Assert.Equal(HttpStatusCode.Created, committed.StatusCode);
    }
}
