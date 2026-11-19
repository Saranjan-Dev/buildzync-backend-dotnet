namespace BuildZync.Contracts.Modules.Documents;

/// <summary>Provisional document revision summary. Upload != PM publication.</summary>
public sealed record DocumentRevisionSummaryDto(
    Guid DocumentId,
    Guid ProjectId,
    string Title,
    string RevisionLabel,
    bool PublishedToOwner);
