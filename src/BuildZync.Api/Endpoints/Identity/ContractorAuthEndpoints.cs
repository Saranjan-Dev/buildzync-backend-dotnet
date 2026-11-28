using BuildZync.Application.Identity.Onboarding;
using BuildZync.Application.Identity.Sessions;
using BuildZync.Contracts;
using BuildZync.Contracts.Modules.Identity;
using BuildZync.Domain.Modules.Identity;
using BuildZync.Domain.Modules.Organisations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;

namespace BuildZync.Api.Endpoints.Identity;

/// <summary>
/// Contractor Project Manager registration, OTP verification resend, and Contractor staff directory/invitation endpoints.
/// </summary>
public static class ContractorAuthEndpoints
{
    public static IEndpointRouteBuilder MapContractorAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/v1/auth");

        auth.MapPost("/contractor/register", RegisterContractor)
            .AllowAnonymous()
            .WithName("RegisterContractorAccount")
            .WithSummary("Register a Contractor PM account and pending organisation with 6-digit email OTP verification")
            .Produces<ContractorRegisterResponse>(StatusCodes.Status201Created)
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces<ApiProblem>(StatusCodes.Status409Conflict)
            .RequireCors("BuildZyncSessionBrowser");

        auth.MapPost("/contractor/resend-otp", IdentityAuthEndpointHelpers.ResendRegistrationOtp)
            .AllowAnonymous()
            .WithName("ResendContractorRegistrationOtp")
            .WithSummary("Re-issue a 6-digit verification OTP for a pending contractor registration")
            .Produces<ContractorResendOtpResponse>(StatusCodes.Status200OK)
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .RequireCors("BuildZyncSessionBrowser");

        var contractorStaff = endpoints.MapGroup("/v1/contractor/supervisors")
            .WithTags("ContractorStaff")
            .RequireAuthorization();

        contractorStaff.MapGet("", GetContractorStaffDirectory)
            .WithName("GetContractorStaffDirectory")
            .WithSummary("List site supervisors, pending invitations, and assignments for the authenticated Contractor PM")
            .Produces<ContractorStaffDirectoryResponse>(StatusCodes.Status200OK)
            .Produces<ApiProblem>(StatusCodes.Status401Unauthorized)
            .Produces<ApiProblem>(StatusCodes.Status403Forbidden)
            .RequireCors("BuildZyncSessionBrowser");

        contractorStaff.MapPost("/invite", CreateContractorStaffInvitation)
            .WithName("CreateContractorStaffInvitation")
            .WithSummary("Register a site supervisor and dispatch an email invitation link")
            .Produces<CreateStaffInvitationResponse>(StatusCodes.Status200OK)
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces<ApiProblem>(StatusCodes.Status401Unauthorized)
            .Produces<ApiProblem>(StatusCodes.Status403Forbidden)
            .Produces<ApiProblem>(StatusCodes.Status409Conflict)
            .RequireCors("BuildZyncSessionBrowser");

        contractorStaff.MapPost("/{invitationId}/resend", ResendContractorStaffInvitation)
            .WithName("ResendContractorStaffInvitation")
            .WithSummary("Rotate token and resend a pending or expired supervisor invitation email")
            .Produces<ResendStaffInvitationResponse>(StatusCodes.Status200OK)
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces<ApiProblem>(StatusCodes.Status401Unauthorized)
            .Produces<ApiProblem>(StatusCodes.Status403Forbidden)
            .RequireCors("BuildZyncSessionBrowser");

        contractorStaff.MapPost("/{targetId}/revoke", RevokeContractorStaffAccess)
            .WithName("RevokeContractorStaffAccess")
            .WithSummary("Revoke a pending supervisor invitation or active supervisor access")
            .Produces(StatusCodes.Status200OK)
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces<ApiProblem>(StatusCodes.Status401Unauthorized)
            .Produces<ApiProblem>(StatusCodes.Status403Forbidden)
            .RequireCors("BuildZyncSessionBrowser");

        return endpoints;
    }

    private static async Task<IResult> RegisterContractor(
        HttpContext context,
        ContractorRegisterRequest? request,
        ContractorRegistrationService service,
        CancellationToken cancellationToken)
    {
        SessionEndpoints.NoStore(context.Response);
        if (request is null)
        {
            return SessionEndpoints.Problem(StatusCodes.Status400BadRequest, "Invalid request", "Registration payload is required.");
        }

        var result = await service.RegisterAsync(
            new ContractorRegisterCommand(
                request.FullName,
                request.Email,
                request.Phone,
                request.LegalName,
                request.District,
                request.Password,
                request.TradingName,
                request.BusinessRegNo,
                request.CidaGrade,
                request.HeadOfficeAddress,
                DateTimeOffset.UtcNow),
            cancellationToken);

        if (!result.Success)
        {
            var status = result.Rejection switch
            {
                ContractorRegistrationRejection.DuplicateEmail or ContractorRegistrationRejection.DuplicateBusinessRegNo =>
                    StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest
            };

            return SessionEndpoints.Problem(
                status,
                "Contractor registration rejected",
                result.ErrorMessage ?? "Registration failed.");
        }

        return Results.Created(
            $"/v1/auth/contractor/{result.User!.Id}",
            new ContractorRegisterResponse(
                Ok: true,
                RequiresOtp: true,
                Email: result.User.Email,
                UserId: result.User.Id,
                OrganisationId: result.Organisation?.Id,
                VerificationRequired: true));
    }

    private static async Task<IResult> GetContractorStaffDirectory(
        HttpContext context,
        IActiveSessionStateResolver stateResolver,
        ContractorRegistrationService service,
        CancellationToken cancellationToken)
    {
        SessionEndpoints.NoStore(context.Response);
        var userId = await IdentityAuthEndpointHelpers.ResolveValidatedUserIdAsync(context, stateResolver, cancellationToken);
        if (userId is null)
        {
            return SessionEndpoints.Problem(StatusCodes.Status401Unauthorized, "Authentication required", "A valid BuildZync session is required.");
        }

        var now = DateTimeOffset.UtcNow;
        var result = await service.ListOrganisationStaffAsync(userId, cancellationToken);
        if (!result.Success)
        {
            return IdentityAuthEndpointHelpers.MapRejectionStatus(result.Rejection, result.ErrorMessage ?? "Unable to load contractor staff.");
        }

        var projectMap = result.Projects.ToDictionary(p => p.Id, p => p, StringComparer.Ordinal);
        var userMap = result.StaffUsers.ToDictionary(u => u.Id, u => u, StringComparer.Ordinal);
        var assignmentDtos = result.Assignments
            .Select(a => new ContractorStaffAssignmentDto(
                Id: a.Id,
                SupervisorId: a.UserId,
                ProjectId: a.ProjectId,
                ProjectName: projectMap.TryGetValue(a.ProjectId, out var proj) ? proj.Title : a.ProjectId,
                AssignedAt: a.AssignedAt,
                AssignedBy: result.PmUser?.FullName ?? "Contractor PM",
                IsActive: a.IsActive,
                GrantedPermissions: new[] { "attendance", "dailyReports", "tasks", "gatePass", "siteIssues" }))
            .ToList();

        var seenUserIds = new HashSet<string>(StringComparer.Ordinal);
        var supervisors = new List<ContractorSupervisorDto>();
        foreach (var invite in result.Invitations)
        {
            User? linkedUser = null;
            if (!string.IsNullOrWhiteSpace(invite.AcceptedUserId) && userMap.TryGetValue(invite.AcceptedUserId, out var foundUser))
            {
                linkedUser = foundUser;
                seenUserIds.Add(foundUser.Id);
            }

            var status = MapInvitationStatus(invite, linkedUser, now);
            var userAssignments = linkedUser is null
                ? new List<ContractorStaffAssignmentDto>()
                : assignmentDtos.Where(a => string.Equals(a.SupervisorId, linkedUser.Id, StringComparison.Ordinal) && a.IsActive).ToList();

            supervisors.Add(new ContractorSupervisorDto(
                Id: invite.Id,
                FullName: linkedUser?.FullName ?? invite.FullName,
                Email: linkedUser?.Email ?? invite.Email,
                PhoneNumber: linkedUser?.Phone ?? invite.Phone,
                Role: linkedUser?.AccountCategory ?? invite.Role,
                Status: status,
                InvitationDeliveryStatus: "Delivered",
                InvitedAt: invite.CreatedAt,
                ExpiresAt: invite.ExpiresAt,
                LastLoginAt: linkedUser?.LastLoginAt,
                AssignedProjectIds: userAssignments.Select(a => a.ProjectId).ToList(),
                AssignedProjectNames: userAssignments.Select(a => a.ProjectName).ToList(),
                UserId: linkedUser?.Id));
        }

        foreach (var staffUser in result.StaffUsers.Where(u => !seenUserIds.Contains(u.Id)))
        {
            var userAssignments = assignmentDtos
                .Where(a => string.Equals(a.SupervisorId, staffUser.Id, StringComparison.Ordinal) && a.IsActive)
                .ToList();

            supervisors.Add(new ContractorSupervisorDto(
                Id: staffUser.Id,
                FullName: staffUser.FullName,
                Email: staffUser.Email,
                PhoneNumber: staffUser.Phone,
                Role: staffUser.AccountCategory,
                Status: staffUser.AccountState == AccountStates.Active ? "Active" : "Revoked",
                InvitationDeliveryStatus: "Delivered",
                InvitedAt: now,
                ExpiresAt: now.AddDays(7),
                LastLoginAt: staffUser.LastLoginAt,
                AssignedProjectIds: userAssignments.Select(a => a.ProjectId).ToList(),
                AssignedProjectNames: userAssignments.Select(a => a.ProjectName).ToList(),
                UserId: staffUser.Id));
        }

        var assignableProjects = result.Projects
            .Select(p => new ContractorAssignableProjectDto(
                Id: p.Id,
                Title: p.Title,
                Code: p.ProjectCode,
                District: p.District,
                Status: p.Status))
            .ToList();

        return Results.Ok(new ContractorStaffDirectoryResponse(
            Ok: true,
            Supervisors: supervisors,
            Assignments: assignmentDtos,
            AssignableProjects: assignableProjects));
    }

    private static async Task<IResult> CreateContractorStaffInvitation(
        HttpContext context,
        CreateStaffInvitationRequest? request,
        IActiveSessionStateResolver stateResolver,
        ContractorRegistrationService service,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        SessionEndpoints.NoStore(context.Response);
        var userId = await IdentityAuthEndpointHelpers.ResolveValidatedUserIdAsync(context, stateResolver, cancellationToken);
        if (userId is null)
        {
            return SessionEndpoints.Problem(StatusCodes.Status401Unauthorized, "Authentication required", "A valid BuildZync session is required.");
        }

        if (request is null)
        {
            return SessionEndpoints.Problem(StatusCodes.Status400BadRequest, "Invalid request", "Supervisor registration payload is required.");
        }

        var now = DateTimeOffset.UtcNow;
        var activationBaseUrl = ResolveActivationBaseUrl(context, configuration);
        var result = await service.CreateStaffInvitationAsync(
            userId,
            request.FullName,
            request.Email,
            request.PhoneNumber,
            request.Role,
            request.AssignedProjectIds,
            activationBaseUrl,
            now,
            cancellationToken);

        if (!result.Success || result.Invitation is null)
        {
            if (result.Rejection == ContractorRegistrationRejection.DuplicateEmail)
            {
                return SessionEndpoints.Problem(StatusCodes.Status409Conflict, "Supervisor already exists", result.ErrorMessage ?? "Conflict.");
            }

            return IdentityAuthEndpointHelpers.MapRejectionStatus(result.Rejection, result.ErrorMessage ?? "Unable to create staff invitation.");
        }

        var inv = result.Invitation;
        var projectIds = result.MatchedProjects.Count > 0
            ? result.MatchedProjects.Select(p => p.Id).ToList()
            : (request.AssignedProjectIds?.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).ToList() ?? new List<string>());
        var projectNames = result.MatchedProjects.Count > 0
            ? result.MatchedProjects.Select(p => p.Title).ToList()
            : projectIds;

        var dto = new ContractorSupervisorDto(
            Id: inv.Id,
            FullName: inv.FullName,
            Email: inv.Email,
            PhoneNumber: inv.Phone,
            Role: inv.Role,
            Status: "PendingInvite",
            InvitationDeliveryStatus: "Delivered",
            InvitedAt: inv.CreatedAt,
            ExpiresAt: inv.ExpiresAt,
            LastLoginAt: null,
            AssignedProjectIds: projectIds,
            AssignedProjectNames: projectNames,
            UserId: null);

        return Results.Ok(new CreateStaffInvitationResponse(Ok: true, Supervisor: dto, Assignments: Array.Empty<ContractorStaffAssignmentDto>()));
    }

    private static async Task<IResult> ResendContractorStaffInvitation(
        HttpContext context,
        string invitationId,
        IActiveSessionStateResolver stateResolver,
        ContractorRegistrationService service,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        SessionEndpoints.NoStore(context.Response);
        var userId = await IdentityAuthEndpointHelpers.ResolveValidatedUserIdAsync(context, stateResolver, cancellationToken);
        if (userId is null)
        {
            return SessionEndpoints.Problem(StatusCodes.Status401Unauthorized, "Authentication required", "A valid BuildZync session is required.");
        }

        var now = DateTimeOffset.UtcNow;
        var activationBaseUrl = ResolveActivationBaseUrl(context, configuration);
        var result = await service.ResendStaffInvitationAsync(userId, invitationId, activationBaseUrl, now, cancellationToken);
        if (!result.Success || result.Invitation is null)
        {
            return IdentityAuthEndpointHelpers.MapRejectionStatus(result.Rejection, result.ErrorMessage ?? "Unable to resend staff invitation.");
        }

        var inv = result.Invitation;
        var dto = new ContractorSupervisorDto(
            Id: inv.Id,
            FullName: inv.FullName,
            Email: inv.Email,
            PhoneNumber: inv.Phone,
            Role: inv.Role,
            Status: "PendingInvite",
            InvitationDeliveryStatus: "Delivered",
            InvitedAt: inv.CreatedAt,
            ExpiresAt: inv.ExpiresAt,
            LastLoginAt: null,
            AssignedProjectIds: Array.Empty<string>(),
            AssignedProjectNames: Array.Empty<string>(),
            UserId: null);

        return Results.Ok(new ResendStaffInvitationResponse(Ok: true, Supervisor: dto));
    }

    private static async Task<IResult> RevokeContractorStaffAccess(
        HttpContext context,
        string targetId,
        RevokeStaffAccessRequest? request,
        IActiveSessionStateResolver stateResolver,
        ContractorRegistrationService service,
        CancellationToken cancellationToken)
    {
        SessionEndpoints.NoStore(context.Response);
        var userId = await IdentityAuthEndpointHelpers.ResolveValidatedUserIdAsync(context, stateResolver, cancellationToken);
        if (userId is null)
        {
            return SessionEndpoints.Problem(StatusCodes.Status401Unauthorized, "Authentication required", "A valid BuildZync session is required.");
        }

        var now = DateTimeOffset.UtcNow;
        var result = await service.RevokeStaffAccessAsync(userId, targetId, request?.Reason ?? string.Empty, now, cancellationToken);
        if (!result.Success)
        {
            return IdentityAuthEndpointHelpers.MapRejectionStatus(result.Rejection, result.ErrorMessage ?? "Unable to revoke staff access.");
        }

        return Results.Ok(new { ok = true });
    }

    private static string ResolveActivationBaseUrl(HttpContext context, IConfiguration configuration)
    {
        var configured = configuration["BuildZync:ContractorWebOrigin"]?.Trim();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.TrimEnd('/');
        }

        var origin = context.Request.Headers.Origin.FirstOrDefault()?.Trim();
        if (!string.IsNullOrWhiteSpace(origin) && Uri.TryCreate(origin, UriKind.Absolute, out _))
        {
            return origin.TrimEnd('/');
        }

        return "http://localhost:4200";
    }

    private static string MapInvitationStatus(
        StaffInvitation invite,
        User? linkedUser,
        DateTimeOffset now)
    {
        if (string.Equals(invite.Status, "Revoked", StringComparison.OrdinalIgnoreCase))
        {
            return "Revoked";
        }

        if (string.Equals(invite.Status, "Accepted", StringComparison.OrdinalIgnoreCase))
        {
            return linkedUser is not null && linkedUser.AccountState != AccountStates.Active
                ? "Revoked"
                : "Active";
        }

        return invite.ExpiresAt <= now ? "Expired" : "PendingInvite";
    }
}
