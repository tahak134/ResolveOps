using ResolveOps.Api.Persistence;
using ResolveOps.Commerce.Contracts;

namespace ResolveOps.Api.Replacements;

public static class ReplacementPolicy
{
    public const string Version = "northstar-replacement-local-v1";

    public static string? Validate(Guid tenantId, OrderSnapshot order, int quantity, DateTimeOffset now)
    {
        if (tenantId != CaseDbContext.NorthstarTenantId) return "unsupported_policy";
        if (quantity <= 0 || quantity > order.PurchasedQuantity - order.ReplacedQuantity - order.RefundedQuantity) return "invalid_quantity";
        if (order.DeliveredAt > now || now - order.DeliveredAt > TimeSpan.FromDays(30)) return "outside_damage_window";
        if (order.UnitPriceCents <= 0) return "source_changed";
        if (quantity > order.AvailableStock) return "insufficient_stock";
        return null;
    }

    public static bool NeedsApproval(long totalCents) => totalCents > 10000;
}
