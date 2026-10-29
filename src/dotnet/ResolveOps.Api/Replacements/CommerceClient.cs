using System.Net;
using System.Text.Json;
using ResolveOps.Commerce.Contracts;

namespace ResolveOps.Api.Replacements;

public sealed class CommerceClient(IHttpClientFactory clients)
{
    public Task<OrderSnapshot?> GetOrder(Guid tenantId, string reference, CancellationToken ct) =>
        Read<OrderSnapshot>($"{Root(tenantId)}/orders/{Uri.EscapeDataString(reference)}", ct);

    public Task<OperationSnapshot?> GetOperation(Guid tenantId, string key, CancellationToken ct) =>
        Read<OperationSnapshot>($"{Root(tenantId)}/operations/{Uri.EscapeDataString(key)}", ct);

    public async Task<OperationSnapshot> Create(Guid tenantId, string key, ReplacementRequest request, CancellationToken ct)
    {
        using var response = await clients.CreateClient("commerce").PostAsJsonAsync(
            $"{Root(tenantId)}/operations/{Uri.EscapeDataString(key)}", request, ct);
        await EnsureSuccess(response, ct);
        return await response.Content.ReadFromJsonAsync<OperationSnapshot>(ct)
            ?? throw new JsonException("Missing commerce result.");
    }

    private async Task<T?> Read<T>(string path, CancellationToken ct)
    {
        using var response = await clients.CreateClient("commerce").GetAsync(path, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return default;
        await EnsureSuccess(response, ct);
        return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new JsonException("Missing commerce result.");
    }

    private static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        // Only known source rejections establish a definitive non-effect. Everything else is uncertain.
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (problem.TryGetProperty("code", out var code) && code.GetString() is
                "invalid_replacement" or "order_not_found" or "source_changed" or "remedy_exhausted" or "insufficient_stock")
                throw new CommerceRejection(code.GetString()!);
        }
        throw new HttpRequestException("Commerce dependency did not return a definitive result.");
    }

    private static string Root(Guid tenantId) => $"/api/v1/tenants/{tenantId}";
}

public sealed class CommerceRejection(string code) : Exception(code)
{
    public string Code { get; } = code;
}
