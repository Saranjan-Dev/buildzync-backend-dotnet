namespace BuildZync.Domain.Modules.Procurement;

/// <summary>Supervisor-attested physical GRN (DB v3.2 T32). PM cannot impersonate attestation.</summary>
public sealed record MaterialReceipt(
    Guid Id,
    Guid PurchaseOrderId,
    Guid ProjectId,
    Guid GateKeeperSupervisorUserId,
    string GrnNumber,
    DateOnly ReceivedDate,
    string DeliveryNoteNo,
    string VehicleNo,
    ReceiptConditionStatus ConditionStatus,
    GrnReviewStatus ReviewStatus,
    DateTimeOffset CreatedAt,
    IReadOnlyList<MaterialReceiptLine> Lines,
    string? DiscrepanciesNote = null,
    bool PublishedToOwner = false);
