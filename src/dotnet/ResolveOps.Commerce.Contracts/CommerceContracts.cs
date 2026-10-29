namespace ResolveOps.Commerce.Contracts;

public sealed record OrderSnapshot(string Reference, string Sku, int PurchasedQuantity,
    int ReplacedQuantity, int UnitPriceCents, DateTimeOffset DeliveredAt, int AvailableStock);

public sealed record ReplacementRequest(string OrderReference, string Sku, int Quantity,
    int ExpectedUnitPriceCents, DateTimeOffset ExpectedDeliveredAt);

public sealed record OperationSnapshot(Guid Id, string OperationKey, string OrderReference,
    string Sku, int Quantity, string Status);
