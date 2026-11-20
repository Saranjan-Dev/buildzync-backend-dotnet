namespace BuildZync.Domain.Modules.Procurement;

public sealed record PurchaseOrderIssueResult(
    ExternalPurchaseOrder PurchaseOrder,
    MaterialRequest MaterialRequest);
