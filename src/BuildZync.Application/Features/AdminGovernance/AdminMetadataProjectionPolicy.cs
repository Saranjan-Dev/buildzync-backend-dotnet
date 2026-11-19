using BuildZync.Contracts.Modules.AdminGovernance;
using BuildZync.Domain.Common;

namespace BuildZync.Application.Features.AdminGovernance;

/// <summary>
/// Enforces metadata-only Admin projections for M0-09 / M7 skeletons.
/// Commercial and private operational fields are denied by default.
/// </summary>
public sealed class AdminMetadataProjectionPolicy
{
    private static readonly HashSet<string> ForbiddenCommercialFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "contractSum",
        "contractValue",
        "revisedContractValue",
        "financialProgress",
        "bankSlip",
        "wage",
        "wages",
        "margin",
        "companyAiVault",
        "vault",
        "ownerContact",
        "ownerPhone",
        "ownerEmail",
        "fullSiteAddress",
        "privateChat",
        "unpublishedEvidence"
    };

    public bool CanAccessGovernance(ActorContext actor) =>
        actor.IsPlatformAdminWithMfa;

    public bool IsForbiddenCommercialField(string fieldName) =>
        ForbiddenCommercialFields.Contains(fieldName);

    public AdminDashboardMetadataDto CreateSafeDashboard(
        ActorContext actor,
        int totalNonAdminUsers,
        int projectPortfolioCount,
        int pendingVerificationCases,
        string reportingPeriod)
    {
        if (!CanAccessGovernance(actor))
        {
            throw new UnauthorizedAccessException(
                "Platform Admin MFA context is required for governance dashboard access.");
        }

        return new AdminDashboardMetadataDto(
            totalNonAdminUsers,
            projectPortfolioCount,
            pendingVerificationCases,
            reportingPeriod);
    }

    public AdminProjectRegistryItemDto CreateSafeRegistryItem(
        ActorContext actor,
        Guid projectId,
        string lifecycleStatus,
        string district,
        DateTimeOffset createdAtUtc)
    {
        if (!CanAccessGovernance(actor))
        {
            throw new UnauthorizedAccessException(
                "Platform Admin MFA context is required for project registry access.");
        }

        return new AdminProjectRegistryItemDto(
            projectId,
            lifecycleStatus,
            district,
            createdAtUtc);
    }
}
