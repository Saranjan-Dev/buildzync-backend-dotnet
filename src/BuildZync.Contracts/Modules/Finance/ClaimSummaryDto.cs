using BuildZync.Contracts.Common;

namespace BuildZync.Contracts.Modules.Finance;

/// <summary>
/// Provisional claim summary. External remittance proof != PM bank verification.
/// </summary>
public sealed record ClaimSummaryDto(
    Guid ClaimId,
    Guid ProjectId,
    string Status,
    MoneyAmountDto BaseAmount,
    MoneyAmountDto VariationAmount,
    MoneyAmountDto UnforeseenAmount);
