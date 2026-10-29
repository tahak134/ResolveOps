using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ResolveOps.Api.Tests;

public sealed class CaseApiTests
{
    private const string Tenant = "11111111-1111-1111-1111-111111111111";

    [Fact]
    public async Task Create_case_returns_a_persisted_open_case_and_its_location()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        using var created = await client.PostAsJsonAsync($"/api/v1/tenants/{Tenant}/cases", new
        {
            goal = "Replace the damaged item.",
            orderReference = "order-demo-104",
            workflowKind = "damaged_item_replacement"
        });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.NotNull(created.Headers.Location);
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.Equal("open", body.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, body.RootElement.GetProperty("version").GetInt64());
        Assert.Equal(Tenant, body.RootElement.GetProperty("tenantId").GetString());

        using var read = await client.GetAsync(created.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using var persisted = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
        Assert.Equal(body.RootElement.GetProperty("id").GetGuid(), persisted.RootElement.GetProperty("id").GetGuid());

        using var timeline = await client.GetAsync($"{created.Headers.Location}/timeline");
        timeline.EnsureSuccessStatusCode();
        var events = await timeline.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, events.GetArrayLength());
        Assert.Equal("case.created", events[0].GetProperty("eventType").GetString());
        Assert.Equal(1, events[0].GetProperty("sequence").GetInt64());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("replace\u0000item")]
    public async Task Missing_goal_is_rejected(string? goal)
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        using var response = await Create(client, Guid.NewGuid().ToString(), goal);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_case", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Missing_idempotency_key_is_rejected()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        using var response = await Create(client, null);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Replaying_a_case_request_does_not_duplicate_case_or_audit()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        using var first = await Create(client, key);
        using var replay = await Create(client, key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var original = await first.Content.ReadFromJsonAsync<JsonElement>();
        var duplicate = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(original.GetProperty("id").GetGuid(), duplicate.GetProperty("id").GetGuid());
        var timeline = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/tenants/{Tenant}/cases/{original.GetProperty("id").GetGuid()}/timeline");
        Assert.Equal(1, timeline.GetArrayLength());
    }

    [Fact]
    public async Task Reusing_a_key_for_a_changed_goal_is_a_conflict()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        using var first = await Create(client, key);
        first.EnsureSuccessStatusCode();
        using var conflict = await Create(client, key, "A different request.");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var problem = await conflict.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("idempotency_conflict", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Parallel_identical_requests_create_one_case_and_one_audit_event()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Create(client, key)));
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
            Assert.All(responses, x => Assert.True(x.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK));
            var bodies = await Task.WhenAll(responses.Select(x => x.Content.ReadFromJsonAsync<JsonElement>()));
            var caseId = Assert.Single(bodies.Select(x => x.GetProperty("id").GetGuid()).Distinct());
            var timeline = await client.GetFromJsonAsync<JsonElement>(
                $"/api/v1/tenants/{Tenant}/cases/{caseId}/timeline");
            Assert.Equal(1, timeline.GetArrayLength());
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }
    }

    [Fact]
    public async Task A_case_remains_available_after_the_application_restarts()
    {
        Uri location;
        await using (var firstHost = new CaseApiFactory())
        {
            using var client = firstHost.CreateClient();
            using var created = await Create(client, Guid.NewGuid().ToString());
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            location = Assert.IsType<Uri>(created.Headers.Location);
        }
        await using var restartedHost = new CaseApiFactory();
        using var restartedClient = restartedHost.CreateClient();
        using var read = await restartedClient.GetAsync(location);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task A_different_tenant_path_cannot_read_a_case_or_its_timeline()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        using var created = await Create(client, Guid.NewGuid().ToString());
        created.EnsureSuccessStatusCode();
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var path = $"/api/v1/tenants/22222222-2222-2222-2222-222222222222/cases/{body.GetProperty("id").GetGuid()}";
        using var read = await client.GetAsync(path);
        using var timeline = await client.GetAsync($"{path}/timeline");
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, timeline.StatusCode);
    }

    [Fact]
    public async Task Caller_cannot_set_case_status_through_extra_request_fields()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.PostAsJsonAsync($"/api/v1/tenants/{Tenant}/cases", new
        {
            goal = "Replace an item",
            orderReference = "order-demo-104",
            workflowKind = "damaged_item_replacement",
            status = "resolved"
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Unsupported_workflow_is_rejected()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.PostAsJsonAsync($"/api/v1/tenants/{Tenant}/cases", new
        {
            goal = "Unsupported action",
            orderReference = "order-demo-104",
            workflowKind = "arbitrary_action"
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Nul_in_order_reference_is_rejected_before_persistence()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.PostAsJsonAsync($"/api/v1/tenants/{Tenant}/cases", new
        {
            goal = "Replace an item",
            orderReference = "order\u0000104",
            workflowKind = "damaged_item_replacement"
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Malformed_json_returns_a_stable_problem_response()
    {
        await using var factory = new CaseApiFactory();
        using var client = factory.CreateClient();
        using var content = new StringContent("{not-json", System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"/api/v1/tenants/{Tenant}/cases", content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_request", problem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("trace_id").GetString()));
    }

    [Fact]
    public async Task Readiness_requires_an_applied_schema_not_just_connectivity()
    {
        await using var factory = new CaseApiFactory(migrateOnStartup: false);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> Create(
        HttpClient client, string? key, string? goal = "Replace the damaged item.")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tenants/{Tenant}/cases")
        {
            Content = JsonContent.Create(new
            {
                goal,
                orderReference = "order-demo-104",
                workflowKind = "damaged_item_replacement"
            })
        };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }
}
