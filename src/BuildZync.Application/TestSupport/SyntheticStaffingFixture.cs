using BuildZync.Domain.Modules.Staffing;

namespace BuildZync.Application.TestSupport;

/// <summary>Synthetic supervisor project grants for HTTP integration (Testing only).</summary>
public static class SyntheticStaffingFixture
{
    public static readonly Guid SeedSupervisorAssignmentId =
        Guid.Parse("e1111111-1111-4111-8111-111111111111");

    public static readonly DateTimeOffset SeedAssignedAt =
        DateTimeOffset.Parse("2026-11-01T06:00:00Z");

    public static IReadOnlyList<StaffAssignment> SeedAssignments { get; } =
    [
        new(
            SeedSupervisorAssignmentId,
            SyntheticFixtureIds.OrganisationId,
            SyntheticFixtureIds.SupervisorUserId,
            SyntheticFixtureIds.ProjectId,
            StaffAssignedRole.SiteSupervisor,
            SyntheticFixtureIds.ContractorPmUserId,
            IsActive: true,
            SeedAssignedAt)
    ];
}
