using BuildZync.Application.Features.AdminGovernance;
using BuildZync.Application.TestSupport;

namespace BuildZync.Application.Tests;

public class AdminMetadataProjectionPolicyTests
{
    private readonly AdminMetadataProjectionPolicy _policy = new();

    [Fact]
    public void Admin_With_Mfa_Can_Receive_Metadata_Only_Dashboard()
    {
        var dto = _policy.CreateSafeDashboard(
            ActiveProjectSyntheticFixture.PlatformAdminWithMfa(),
            totalNonAdminUsers: 120,
            projectPortfolioCount: 45,
            pendingVerificationCases: 7,
            reportingPeriod: "30d");

        Assert.Equal(120, dto.TotalNonAdminUsers);
        Assert.Equal(45, dto.ProjectPortfolioCount);
        Assert.Equal(7, dto.PendingVerificationCases);
    }

    [Fact]
    public void Admin_Without_Mfa_Is_Denied()
    {
        Assert.Throws<UnauthorizedAccessException>(() =>
            _policy.CreateSafeDashboard(
                ActiveProjectSyntheticFixture.PlatformAdminWithoutMfa(),
                1,
                1,
                1,
                "30d"));
    }

    [Fact]
    public void ContractorPm_Cannot_Access_Governance_Projection()
    {
        Assert.Throws<UnauthorizedAccessException>(() =>
            _policy.CreateSafeRegistryItem(
                ActiveProjectSyntheticFixture.ContractorPm(),
                SyntheticFixtureIds.ProjectId,
                "Active",
                "Colombo",
                DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData("contractSum")]
    [InlineData("wage")]
    [InlineData("companyAiVault")]
    [InlineData("bankSlip")]
    [InlineData("ownerEmail")]
    [InlineData("fullSiteAddress")]
    public void Forbidden_Commercial_Fields_Are_Blocked(string fieldName)
    {
        Assert.True(_policy.IsForbiddenCommercialField(fieldName));
    }

    [Fact]
    public void Metadata_Fields_Are_Not_Forbidden()
    {
        Assert.False(_policy.IsForbiddenCommercialField("district"));
        Assert.False(_policy.IsForbiddenCommercialField("lifecycleStatus"));
    }
}
