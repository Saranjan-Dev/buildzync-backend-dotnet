using BuildZync.Contracts.Common;

namespace BuildZync.Contracts.Modules.DecisionsVariations;

/// <summary>Provisional variation summary. Approved delta applies to baseline once only.</summary>
public sealed record VariationSummaryDto(
    Guid VariationId,
    Guid ProjectId,
    string Title,
    string Status,
    int Version,
    MoneyAmountDto? AssessedCostImpact,
    int? AssessedDayImpact);
