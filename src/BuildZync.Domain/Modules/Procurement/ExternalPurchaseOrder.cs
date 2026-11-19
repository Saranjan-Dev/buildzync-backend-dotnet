namespace BuildZync.Domain.Modules.Procurement;

/// <summary>PM-issued PO to an external vendor record (DB v3.2 T31). Confidential totals are PM-scoped.</summary>
public sealed record ExternalPurchaseOrder(
    Guid Id,
    Guid ProjectId,
    Guid OrganisationId,
    Guid VendorId,
    string PoNumber,
    Guid MaterialRequestId,
    long TotalAmountMinorUnits,
    PurchaseOrderStatus Status,
    DateOnly ExpectedDeliveryDate,
    Guid IssuedByUserId,
    DateTimeOffset IssuedAt,
    long RowVersion = 1);
