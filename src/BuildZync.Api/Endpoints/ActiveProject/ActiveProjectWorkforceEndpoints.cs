using BuildZync.Application.Abstractions;
using BuildZync.Application.Features.FieldOperations;
using BuildZync.Contracts.Modules.FieldOperations;
using BuildZync.Domain.Common;
using BuildZync.Domain.Modules.FieldOperations;

namespace BuildZync.Api.Endpoints.ActiveProject;

/// <summary>
/// Batch-10 workforce registry + PM labour-cost ledger (private wages never Owner-projected).
/// </summary>
public static class ActiveProjectWorkforceEndpoints
{
    public static IEndpointRouteBuilder MapActiveProjectWorkforceEndpoints(
        this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/contractor/workforce", ListWorkforce)
            .WithName("ListContractorWorkforce")
            .WithTags("ActiveProject")
            .WithSummary("List organisation workforce members (records only — no login).");

        app.MapPost("/v1/contractor/workforce", RegisterWorkforce)
            .WithName("RegisterContractorWorkforce")
            .WithTags("ActiveProject")
            .WithSummary("PM registers a workforce member record (no BuildZync account).");

        app.MapGet(
                "/v1/contractor/projects/{projectId:guid}/labour-cost-summary",
                GetLabourCostSummary)
            .WithName("GetLabourCostSummary")
            .WithTags("ActiveProject")
            .WithSummary("PM day labour/machinery ledger with private wages (redacted from Owner).");

        return app;
    }

    private static async Task<IResult> ListWorkforce(
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var actorGate = SyntheticActorEndpointGate.ResolveActor(httpContext, actorFactory);
        if (actorGate.Error is not null)
            return actorGate.Error;

        if (actorGate.Actor!.Role != ActorRole.ContractorPm)
            return Forbidden("Only the Contractor PM may list organisation workforce.");

        if (actorGate.Actor.OrganisationId is not Guid orgId)
            return Forbidden("PM organisation scope is required.");

        var workspace = services.GetService<IAttendanceWorkspace>();
        if (workspace is null)
            return Unavailable();

        // Explicit denial of worker login provisioning.
        _ = WorkforceLedgerService.RejectWorkerAccountProvisioning();

        var members = await workspace.ListWorkforceAsync(orgId, cancellationToken);
        var payload = members.Select(m => new WorkforceMemberDto(
            m.Id, m.OrganisationId, m.FullName, m.TradeType, m.IsActive)).ToList();
        return Results.Ok(payload);
    }

    private static async Task<IResult> RegisterWorkforce(
        WorkforceRegisterRequest? request,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var actorGate = SyntheticActorEndpointGate.ResolveActor(httpContext, actorFactory);
        if (actorGate.Error is not null)
            return actorGate.Error;

        if (actorGate.Actor!.Role != ActorRole.ContractorPm)
            return Forbidden("Only the Contractor PM may register workforce members.");

        if (actorGate.Actor.OrganisationId is not Guid orgId)
            return Forbidden("PM organisation scope is required.");

        if (request is null || string.IsNullOrWhiteSpace(request.FullName) ||
            string.IsNullOrWhiteSpace(request.TradeType))
        {
            return BadRequest("fullName and tradeType are required.");
        }

        var denied = WorkforceLedgerService.RejectWorkerAccountProvisioning();
        if (!denied.IsSuccess)
        {
            // Expected constant denial — workers stay records only.
        }

        var workspace = services.GetService<IAttendanceWorkspace>();
        if (workspace is null)
            return Unavailable();

        var member = new WorkforceMember(
            Guid.NewGuid(),
            orgId,
            request.FullName.Trim(),
            request.TradeType.Trim(),
            IsActive: true);

        workspace.SaveWorkforceMember(member);

        if (request.DailyWageMinorUnits is long wage)
        {
            var rate = WorkforceLedgerService.UpsertLabourRate(orgId, member.Id, wage);
            if (!rate.IsSuccess)
                return LedgerFailure(rate.Error!);

            workspace.SaveLabourRate(rate.Value!);
        }

        await Task.CompletedTask;
        return Results.Ok(new WorkforceMemberDto(
            member.Id, member.OrganisationId, member.FullName, member.TradeType, member.IsActive));
    }

    private static async Task<IResult> GetLabourCostSummary(
        Guid projectId,
        DateOnly? date,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        RoleScopedLedgerProjectionPolicy ledgerPolicy,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = SyntheticActorEndpointGate.ResolveActorAndProjectClient(
            httpContext, actorFactory, services);
        if (gate.Error is not null)
            return gate.Error;

        if (gate.Actor!.Role != ActorRole.ContractorPm)
            return Forbidden("Only the Contractor PM may view labour-cost summaries.");

        if (gate.Actor.OrganisationId is not Guid orgId)
            return Forbidden("PM organisation scope is required.");

        var snapshot = await gate.Client!.GetSnapshotAsync(projectId, gate.Actor, cancellationToken);
        if (snapshot is null)
            return Results.NotFound();

        var workspace = services.GetService<IAttendanceWorkspace>();
        if (workspace is null)
            return Unavailable();

        var ledgerDate = date ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var members = await workspace.ListWorkforceAsync(orgId, cancellationToken);
        var attendance = await workspace.ListAttendanceAsync(
            projectId, ledgerDate, gate.Actor, cancellationToken);
        var rates = await workspace.ListLabourRatesAsync(orgId, cancellationToken);

        var built = WorkforceLedgerService.BuildDayLedger(
            projectId,
            orgId,
            ledgerDate,
            members,
            attendance,
            rates,
            machineryOnSite: []);

        if (!built.IsSuccess)
            return LedgerFailure(built.Error!);

        var dto = ledgerPolicy.ProjectForPm(gate.Actor, built.Value!);
        return Results.Ok(dto);
    }

    private static IResult LedgerFailure(LedgerError error)
    {
        var status = error.Code switch
        {
            LedgerErrorCode.WorkerAccountDenied => StatusCodes.Status403Forbidden,
            _ => StatusCodes.Status400BadRequest
        };

        return Results.Json(
            new
            {
                title = "Workforce ledger rejected",
                status,
                code = error.Code,
                detail = error.Message
            },
            statusCode: status);
    }

    private static IResult Forbidden(string detail) =>
        Results.Json(
            new { title = "Forbidden", status = StatusCodes.Status403Forbidden, detail },
            statusCode: StatusCodes.Status403Forbidden);

    private static IResult BadRequest(string detail) =>
        Results.Json(
            new { title = "Bad Request", status = StatusCodes.Status400BadRequest, detail },
            statusCode: StatusCodes.Status400BadRequest);

    private static IResult Unavailable() =>
        Results.Json(
            new
            {
                title = "Service Unavailable",
                status = StatusCodes.Status503ServiceUnavailable,
                detail = "Enable BuildZync:EnableSyntheticFixtures in Development/Testing."
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
