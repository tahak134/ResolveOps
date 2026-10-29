using System.Data.Common;
using System.Diagnostics;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ResolveOps.Api.Cases;
using ResolveOps.Api.Persistence;
using ResolveOps.Api.Replacements;

var builder = WebApplication.CreateBuilder(args);

if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
{
    throw new InvalidOperationException(
        "This Phase 1 slice is local-only. Production authentication is not implemented yet.");
}

builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    context.ProblemDetails.Extensions.TryAdd("trace_id", Activity.Current?.Id ?? context.HttpContext.TraceIdentifier);
    context.ProblemDetails.Extensions.TryAdd("code",
        context.ProblemDetails.Status >= 500 ? "internal_error" : "invalid_request");
});
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient("commerce", (services, client) =>
{
    client.BaseAddress = new Uri(services.GetRequiredService<IConfiguration>()["Commerce:BaseUrl"] ?? "http://simulator:8080");
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddScoped<CommerceClient>();
builder.Services.AddDbContext<CaseDbContext>((services, options) =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    var connection = configuration.GetConnectionString("Core")
        ?? throw new InvalidOperationException("ConnectionStrings__Core must be configured.");
    options.UseNpgsql(connection);
});

var app = builder.Build();
app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (BadHttpRequestException exception)
    {
        await Results.Problem(statusCode: exception.StatusCode, title: "Invalid request",
            extensions: new Dictionary<string, object?> { ["code"] = "invalid_request" })
            .ExecuteAsync(context);
    }
});
app.UseStatusCodePages();

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<CaseDbContext>().Database.MigrateAsync();
}

app.MapGet("/health/live", () => Results.Ok(new { status = "ok", service = "resolveops-api" }));
app.MapGet("/health/ready", async Task<IResult> (CaseDbContext db, CancellationToken cancellationToken) =>
{
    try
    {
        if (await db.Database.CanConnectAsync(cancellationToken) &&
            !(await db.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
            return Results.Ok(new { status = "ready" });
    }
    catch (DbException)
    {
        // Connectivity alone is insufficient: the required schema must be available.
    }
    return Results.Problem(statusCode: 503, title: "Database or required schema unavailable",
        extensions: new Dictionary<string, object?> { ["code"] = "dependency_unavailable" });
});
app.MapCaseEndpoints();
app.MapCaseInteractionEndpoints();
app.MapReplacementEndpoints();
app.Run();

public partial class Program;
