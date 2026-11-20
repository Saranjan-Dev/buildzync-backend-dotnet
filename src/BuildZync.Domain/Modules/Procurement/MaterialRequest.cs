namespace BuildZync.Domain.Modules.Procurement;

/// <summary>Site material requisition (DB v3.2 T28).</summary>
public sealed record MaterialRequest(
    Guid Id,
    Guid ProjectId,
    Guid TaskId,
    Guid RequestedByUserId,
    string MaterialName,
    string Specification,
    string Unit,
    decimal RequestedQty,
    DateOnly NeedByDate,
    MaterialRequestStatus Status,
    DateTimeOffset CreatedAt,
    Guid? ReviewedByPmUserId = null,
    string? RejectionReason = null);
