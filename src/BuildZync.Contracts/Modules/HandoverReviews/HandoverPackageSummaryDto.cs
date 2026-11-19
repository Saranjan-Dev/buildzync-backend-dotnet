namespace BuildZync.Contracts.Modules.HandoverReviews;

/// <summary>Provisional handover package summary. Upload alone does not complete a project.</summary>
public sealed record HandoverPackageSummaryDto(
    Guid HandoverId,
    Guid ProjectId,
    string Status,
    int Version,
    bool PublishedToOwner);
