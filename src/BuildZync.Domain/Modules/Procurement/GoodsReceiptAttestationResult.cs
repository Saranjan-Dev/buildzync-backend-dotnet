namespace BuildZync.Domain.Modules.Procurement;

public sealed record GoodsReceiptAttestationResult(
    MaterialReceipt Receipt,
    IReadOnlyList<QuantityException> Exceptions,
    PurchaseOrderStatus SuggestedPoStatus,
    bool HasQuantityException);
