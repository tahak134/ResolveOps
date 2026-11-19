using System.Diagnostics;
using System.Data.Common;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ResolveOps.Commerce.Contracts;

namespace ResolveOps.Simulator;

public sealed class SimulatorProgram
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
            throw new InvalidOperationException("The synthetic simulator is local-only.");
        builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
            context.ProblemDetails.Extensions.TryAdd("trace_id", Activity.Current?.Id ?? context.HttpContext.TraceIdentifier));
        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow);
        builder.Services.AddDbContext<CommerceDbContext>((services, options) => options.UseNpgsql(
            services.GetRequiredService<IConfiguration>().GetConnectionString("Commerce")
            ?? throw new InvalidOperationException("ConnectionStrings__Commerce is required.")));
        var app = builder.Build();
        app.UseExceptionHandler();
        app.Use(async (context, next) =>
        {
            try { await next(context); }
            catch (BadHttpRequestException exception)
            {
                await Results.Problem(statusCode: exception.StatusCode, title: "Invalid request",
                    extensions: new Dictionary<string, object?> { ["code"] = "invalid_request" }).ExecuteAsync(context);
            }
        });
        app.UseStatusCodePages();
        app.MapEvaluator();
        if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
            db.Database.Migrate();
            SeedDemo(db);
        }
        app.MapGet("/health/live", () => Results.Ok());
        app.MapCommerceOperations();
        app.MapGet("/health/ready", async Task<IResult> (CommerceDbContext db, CancellationToken ct) =>
        {
            try
            {
                if (await db.Database.CanConnectAsync(ct) && !(await db.Database.GetPendingMigrationsAsync(ct)).Any())
                    return Results.Ok(new { status = "ready" });
            }
            catch (DbException) { }
            return Results.Problem(statusCode: 503, title: "Commerce schema unavailable");
        });
        app.MapGet("/api/v1/tenants/{tenantId:guid}/orders/{reference}", async Task<IResult> (
            Guid tenantId, string reference, CommerceDbContext db, CancellationToken ct) =>
        {
            var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.Reference == reference, ct);
            if (order is null) return Results.NotFound();
            var stock = await db.Inventory.AsNoTracking().SingleAsync(
                x => x.TenantId == tenantId && x.Sku == order.Sku, ct);
            return Results.Ok(new OrderSnapshot(order.Reference, order.Sku, order.PurchasedQuantity,
                order.ReplacedQuantity, order.UnitPriceCents, order.DeliveredAt, stock.AvailableQuantity, order.RefundedQuantity));
        });
        app.Run();
    }

    private static void SeedDemo(CommerceDbContext db)
    {
        using var transaction = db.Database.BeginTransaction();
        db.Database.ExecuteSqlRaw("SELECT pg_advisory_xact_lock(74639201)");
        // Fixed identities, inserted once. Never refill stock or alter previously seeded orders.
        var tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
        foreach (var item in new[] { ("order-demo-104", "MUG-BLUE", 3500), ("order-demo-200", "KETTLE", 12500) })
        {
            if (db.Orders.Any(x => x.TenantId == tenant && x.Reference == item.Item1)) continue;
            db.Inventory.Add(new InventoryItem { TenantId = tenant, Sku = item.Item2, AvailableQuantity = 10 });
            db.Orders.Add(new CommerceOrder
            {
                TenantId = tenant,
                Reference = item.Item1,
                Sku = item.Item2,
                PurchasedQuantity = 1,
                UnitPriceCents = item.Item3,
                DeliveredAt = DateTimeOffset.UtcNow.AddDays(-2)
            });
        }
        db.SaveChanges();
        transaction.Commit();
    }
}
