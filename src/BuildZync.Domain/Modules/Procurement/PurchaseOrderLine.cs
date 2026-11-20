namespace BuildZync.Domain.Modules.Procurement;

/// <summary>DB v3.2 T67 <c>purchase_order_lines</c>. Unit rates stay PM-private at projection time.</summary>
public sealed record PurchaseOrderLine(
    Guid Id,
    Guid PurchaseOrderId,
    string ItemCode,
    string ItemDescription,
    string Unit,
    decimal OrderedQty);
