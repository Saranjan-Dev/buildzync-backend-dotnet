using BuildZync.Application.Abstractions;
using BuildZync.Application.Features.AdminGovernance;
using BuildZync.Contracts.Modules.AdminGovernance;
using BuildZync.Domain.Common;
using BuildZync.Domain.Modules.AdminGovernance;

namespace BuildZync.Api.Endpoints.AdminGovernance;

/// <summary>
/// Batch-11 Admin governance HTTP: dashboard, users, registry, announcements, settings, audit.
/// Synthetic MFA via fixture actor until Dev1 session/MFA wiring (M7-11).
/// </summary>
public static class AdminGovernanceOperationalEndpoints
{
    public static IEndpointRouteBuilder MapAdminGovernanceOperationalEndpoints(
        this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/admin/dashboard", GetDashboard)
            .WithName("GetAdminDashboard")
            .WithTags("AdminGovernance")
            .WithSummary("Metadata-only Admin dashboard aggregates (Platform Admin + MFA).");

        app.MapGet("/v1/admin/verification-queue", GetVerificationQueue)
            .WithName("GetAdminVerificationQueue")
            .WithTags("AdminGovernance")
            .WithSummary("Pending verification case count (metadata only — no evidence payloads).");

        app.MapGet("/v1/admin/users", ListUsers)
            .WithName("ListAdminUsers")
            .WithTags("AdminGovernance")
            .WithSummary("Admin user directory (account status separate from verification).");

        app.MapPost("/v1/admin/users/{userId:guid}/suspend", SuspendUser)
            .WithName("SuspendAdminUser")
            .WithTags("AdminGovernance")
            .WithSummary("Suspend a non-self platform user account with reasoned audit.");

        app.MapPost("/v1/admin/users/{userId:guid}/reactivate", ReactivateUser)
            .WithName("ReactivateAdminUser")
            .WithTags("AdminGovernance")
            .WithSummary("Reactivate a suspended platform user account with reasoned audit.");

        app.MapGet("/v1/admin/projects", ListProjects)
            .WithName("ListAdminProjects")
            .WithTags("AdminGovernance")
            .WithSummary("Paged metadata-only project registry (no commercial fields).");

        app.MapGet("/v1/admin/announcements", ListAnnouncements)
            .WithName("ListAdminAnnouncements")
            .WithTags("AdminGovernance")
            .WithSummary("List platform announcements (metadata summaries).");

        app.MapPost("/v1/admin/announcements", CreateAnnouncement)
            .WithName("CreateAdminAnnouncement")
            .WithTags("AdminGovernance")
            .WithSummary("Create a platform announcement draft.");

        app.MapPost("/v1/admin/announcements/{announcementId:guid}/publish", PublishAnnouncement)
            .WithName("PublishAdminAnnouncement")
            .WithTags("AdminGovernance")
            .WithSummary("Publish a draft/validated announcement (payload freezes; idempotent delivery).");

        app.MapGet("/v1/admin/settings", ListSettings)
            .WithName("ListAdminSettings")
            .WithTags("AdminGovernance")
            .WithSummary("List versioned Admin operational settings.");

        app.MapPost("/v1/admin/settings", UpsertSetting)
            .WithName("UpsertAdminSetting")
            .WithTags("AdminGovernance")
            .WithSummary("Create or update an Admin operational setting (exact row version on update).");

        app.MapGet("/v1/admin/audit", ListAudit)
            .WithName("ListAdminAudit")
            .WithTags("AdminGovernance")
            .WithSummary("Immutable Admin audit history (append-only).");

        return app;
    }

    private static async Task<IResult> GetDashboard(
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminMetadataProjectionPolicy metadataPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(httpContext, actorFactory, services);
        if (gate.Error is not null)
            return gate.Error;

        var projects = await gate.Workspace!.ListProjectsAsync(cancellationToken);
        var users = await gate.Workspace.ListUsersAsync(cancellationToken);
        var nonAdmin = users.Count(u => u.PlatformRole != ActorRole.PlatformAdmin);

        var built = AdminProjectRegistryService.BuildDashboard(
            gate.Actor!,
            projects,
            nonAdmin,
            gate.Workspace.PendingVerificationCases,
            gate.Workspace.ReportingPeriod);

        if (!built.IsSuccess)
            return AdminGovernanceHttp.DomainFailure(built.Error!);

        return Results.Ok(metadataPolicy.ProjectDashboard(gate.Actor!, built.Value!));
    }

    private static async Task<IResult> GetVerificationQueue(
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(httpContext, actorFactory, services);
        if (gate.Error is not null)
            return gate.Error;

        await Task.CompletedTask;
        return Results.Ok(new AdminVerificationQueueDto(
            gate.Workspace!.PendingVerificationCases,
            gate.Workspace.ReportingPeriod));
    }

    private static async Task<IResult> ListUsers(
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminUserOrgProjectionPolicy userOrgPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(httpContext, actorFactory, services);
        if (gate.Error is not null)
            return gate.Error;

        var users = await gate.Workspace!.ListUsersAsync(cancellationToken);
        var payload = users.Select(u => userOrgPolicy.ProjectUser(gate.Actor!, u)).ToList();
        return Results.Ok(payload);
    }

    private static async Task<IResult> SuspendUser(
        Guid userId,
        AdminAccountRestrictionRequest? request,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminUserOrgProjectionPolicy userOrgPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(
            httpContext, actorFactory, services, requireWrite: true);
        if (gate.Error is not null)
            return gate.Error;

        if (request is null || string.IsNullOrWhiteSpace(request.Reason))
            return AdminGovernanceHttp.BadRequest("reason and expectedRowVersion are required.");

        var target = await gate.Workspace!.GetUserAsync(userId, cancellationToken);
        if (target is null)
            return Results.NotFound();

        var result = AdminUserOrgGovernanceService.SuspendUser(
            gate.Actor!,
            target,
            request.Reason,
            DateTimeOffset.UtcNow,
            request.ExpectedRowVersion);

        if (!result.IsSuccess)
            return AdminGovernanceHttp.DomainFailure(result.Error!);

        gate.Workspace.SaveUser(result.Value!.Account);
        gate.Workspace.AppendAudit(result.Value.AuditEvent);
        return Results.Ok(userOrgPolicy.ProjectUser(gate.Actor!, result.Value.Account));
    }

    private static async Task<IResult> ReactivateUser(
        Guid userId,
        AdminAccountRestrictionRequest? request,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminUserOrgProjectionPolicy userOrgPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(
            httpContext, actorFactory, services, requireWrite: true);
        if (gate.Error is not null)
            return gate.Error;

        if (request is null || string.IsNullOrWhiteSpace(request.Reason))
            return AdminGovernanceHttp.BadRequest("reason and expectedRowVersion are required.");

        var target = await gate.Workspace!.GetUserAsync(userId, cancellationToken);
        if (target is null)
            return Results.NotFound();

        var result = AdminUserOrgGovernanceService.ReactivateUser(
            gate.Actor!,
            target,
            request.Reason,
            DateTimeOffset.UtcNow,
            request.ExpectedRowVersion);

        if (!result.IsSuccess)
            return AdminGovernanceHttp.DomainFailure(result.Error!);

        gate.Workspace.SaveUser(result.Value!.Account);
        gate.Workspace.AppendAudit(result.Value.AuditEvent);
        return Results.Ok(userOrgPolicy.ProjectUser(gate.Actor!, result.Value.Account));
    }

    private static async Task<IResult> ListProjects(
        string? district,
        string? lifecycleStatus,
        string? searchText,
        int? page,
        int? pageSize,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminMetadataProjectionPolicy metadataPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(httpContext, actorFactory, services);
        if (gate.Error is not null)
            return gate.Error;

        ProjectLifecycleStatus? lifecycle = null;
        if (!string.IsNullOrWhiteSpace(lifecycleStatus))
        {
            if (!Enum.TryParse(lifecycleStatus, ignoreCase: true, out ProjectLifecycleStatus parsed))
                return AdminGovernanceHttp.BadRequest($"Unknown lifecycleStatus '{lifecycleStatus}'.");
            lifecycle = parsed;
        }

        var source = await gate.Workspace!.ListProjectsAsync(cancellationToken);
        var query = new AdminProjectRegistryQuery(
            district,
            lifecycle,
            searchText,
            page ?? 1,
            pageSize ?? AdminProjectRegistryService.DefaultPageSize);

        var searched = AdminProjectRegistryService.Search(gate.Actor!, source, query);
        if (!searched.IsSuccess)
            return AdminGovernanceHttp.DomainFailure(searched.Error!);

        return Results.Ok(metadataPolicy.ProjectRegistryPage(gate.Actor!, searched.Value!));
    }

    private static async Task<IResult> ListAnnouncements(
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminAnnouncementProjectionPolicy announcementPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(httpContext, actorFactory, services);
        if (gate.Error is not null)
            return gate.Error;

        var items = await gate.Workspace!.ListAnnouncementsAsync(cancellationToken);
        var payload = items.Select(a => announcementPolicy.ProjectSummary(gate.Actor!, a)).ToList();
        return Results.Ok(payload);
    }

    private static async Task<IResult> CreateAnnouncement(
        AdminAnnouncementCreateRequest? request,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminAnnouncementProjectionPolicy announcementPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(
            httpContext, actorFactory, services, requireWrite: true);
        if (gate.Error is not null)
            return gate.Error;

        if (request is null || string.IsNullOrWhiteSpace(request.Title) ||
            string.IsNullOrWhiteSpace(request.Body))
        {
            return AdminGovernanceHttp.BadRequest("title and body are required.");
        }

        if (!Enum.TryParse<AnnouncementAudienceScope>(request.Audience, ignoreCase: true, out var audience))
            return AdminGovernanceHttp.BadRequest($"Unknown audience '{request.Audience}'.");

        var created = AdminAnnouncementService.CreateDraft(
            gate.Actor!,
            request.Title,
            request.Body,
            audience,
            DateTimeOffset.UtcNow);

        if (!created.IsSuccess)
            return AdminGovernanceHttp.DomainFailure(created.Error!);

        gate.Workspace!.SaveAnnouncement(created.Value!);
        await Task.CompletedTask;
        return Results.Ok(announcementPolicy.ProjectSummary(gate.Actor!, created.Value!));
    }

    private static async Task<IResult> PublishAnnouncement(
        Guid announcementId,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminAnnouncementProjectionPolicy announcementPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(
            httpContext, actorFactory, services, requireWrite: true);
        if (gate.Error is not null)
            return gate.Error;

        var announcement = await gate.Workspace!.GetAnnouncementAsync(announcementId, cancellationToken);
        if (announcement is null)
            return Results.NotFound();

        var existing = await gate.Workspace.ListDeliveryAttemptsAsync(announcementId, cancellationToken);
        var published = AdminAnnouncementService.Publish(
            gate.Actor!,
            announcement,
            DateTimeOffset.UtcNow,
            existing);

        if (!published.IsSuccess)
            return AdminGovernanceHttp.DomainFailure(published.Error!);

        gate.Workspace.SaveAnnouncement(published.Value!.Announcement);
        foreach (var attempt in published.Value.DeliveryAttempts)
            gate.Workspace.SaveDeliveryAttempt(attempt);
        gate.Workspace.AppendAudit(published.Value.AuditEvent);

        return Results.Ok(announcementPolicy.ProjectSummary(gate.Actor!, published.Value.Announcement));
    }

    private static async Task<IResult> ListSettings(
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminSettingsProjectionPolicy settingsPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(httpContext, actorFactory, services);
        if (gate.Error is not null)
            return gate.Error;

        var settings = await gate.Workspace!.ListSettingsAsync(cancellationToken);
        var payload = settings.Select(s => settingsPolicy.Project(gate.Actor!, s)).ToList();
        return Results.Ok(payload);
    }

    private static async Task<IResult> UpsertSetting(
        AdminSettingUpsertRequest? request,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminSettingsProjectionPolicy settingsPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(
            httpContext, actorFactory, services, requireWrite: true);
        if (gate.Error is not null)
            return gate.Error;

        if (request is null || string.IsNullOrWhiteSpace(request.SettingKey) ||
            string.IsNullOrWhiteSpace(request.ValueText) ||
            string.IsNullOrWhiteSpace(request.Kind))
        {
            return AdminGovernanceHttp.BadRequest("settingKey, kind and valueText are required.");
        }

        if (!Enum.TryParse<AdminSettingKind>(request.Kind, ignoreCase: true, out var kind))
            return AdminGovernanceHttp.BadRequest($"Unknown setting kind '{request.Kind}'.");

        var existing = await gate.Workspace!.GetSettingByKeyAsync(request.SettingKey, cancellationToken);
        AdminGovernanceResult<AdminSettingsEditResult> edited;

        if (existing is null)
        {
            edited = AdminSettingsService.Create(
                gate.Actor!,
                request.SettingKey,
                kind,
                request.ValueText,
                DateTimeOffset.UtcNow);
        }
        else
        {
            if (request.ExpectedRowVersion is not long expected)
            {
                return AdminGovernanceHttp.BadRequest(
                    "expectedRowVersion is required when updating an existing setting.");
            }

            edited = AdminSettingsService.Update(
                gate.Actor!,
                existing,
                expected,
                request.ValueText,
                DateTimeOffset.UtcNow);
        }

        if (!edited.IsSuccess)
            return AdminGovernanceHttp.DomainFailure(edited.Error!);

        gate.Workspace.SaveSetting(edited.Value!.Setting);
        gate.Workspace.AppendAudit(edited.Value.AuditEvent);
        return Results.Ok(settingsPolicy.Project(gate.Actor!, edited.Value.Setting));
    }

    private static async Task<IResult> ListAudit(
        Guid? subjectId,
        string? category,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        AdminAnnouncementProjectionPolicy announcementPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = AdminGovernanceHttp.ResolveAdminWorkspace(httpContext, actorFactory, services);
        if (gate.Error is not null)
            return gate.Error;

        AdminAuditCategory? parsedCategory = null;
        if (!string.IsNullOrWhiteSpace(category))
        {
            if (!Enum.TryParse(category, ignoreCase: true, out AdminAuditCategory cat))
                return AdminGovernanceHttp.BadRequest($"Unknown audit category '{category}'.");
            parsedCategory = cat;
        }

        var stored = await gate.Workspace!.ListAuditAsync(subjectId, parsedCategory, cancellationToken);
        var viewed = AdminAuditViewService.ListImmutableHistory(
            gate.Actor!,
            stored,
            subjectId,
            parsedCategory);

        if (!viewed.IsSuccess)
            return AdminGovernanceHttp.DomainFailure(viewed.Error!);

        return Results.Ok(announcementPolicy.ProjectAuditHistory(gate.Actor!, viewed.Value!));
    }
}
