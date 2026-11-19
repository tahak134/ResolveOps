namespace ResolveOps.Commerce.Contracts;

public sealed record OrderSnapshot(string Reference, string Sku, int PurchasedQuantity,
    int ReplacedQuantity, int UnitPriceCents, DateTimeOffset DeliveredAt, int AvailableStock,
    int RefundedQuantity = 0);

public sealed record ReplacementRequest(string OrderReference, string Sku, int Quantity,
    int ExpectedUnitPriceCents, DateTimeOffset ExpectedDeliveredAt);

public sealed record OperationSnapshot(Guid Id, string OperationKey, string OrderReference,
    string Sku, int Quantity, string Status, string Kind = "replacement",
    string LineReference = "primary", long AmountCents = 0);

public sealed record RefundRequest(string OrderReference, string LineReference, int Quantity,
    long AmountCents, long ExpectedRevision);

public sealed record LineReplacementRequest(string OrderReference, string LineReference,
    int Quantity, long ExpectedRevision);

public sealed record PurchaseSnapshot(string Reference, long Revision, string Currency,
    DateTimeOffset DeliveredAt, IReadOnlyList<PaidLineSnapshot> Lines);

public sealed record PaidLineSnapshot(string Reference, string Sku, int PurchasedQuantity,
    int UnitPriceCents, int ReplacedQuantity, int RefundedQuantity, long RefundedCents,
    long RemainingRefundableCents, int AvailableStock);
