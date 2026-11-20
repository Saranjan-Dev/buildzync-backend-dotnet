namespace BuildZync.Domain.Modules.Procurement;

/// <summary>DB v3.2 T68 <c>material_receipt_lines</c>.</summary>
public sealed record MaterialReceiptLine(
    Guid Id,
    Guid PurchaseOrderLineId,
    decimal ArrivedQty,
    decimal AcceptedQty,
    decimal RejectedQty,
    decimal DamagedQty,
    string? Notes = null);
