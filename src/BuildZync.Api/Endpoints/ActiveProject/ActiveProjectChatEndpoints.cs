using BuildZync.Application.Abstractions;
using BuildZync.Application.Features.Communications;
using BuildZync.Contracts.Modules.Communications;
using BuildZync.Domain.Common;
using BuildZync.Domain.Modules.Communications;

namespace BuildZync.Api.Endpoints.ActiveProject;

/// <summary>
/// Batch-8 project chat HTTP: role-filtered threads, ordered messages, append-only posts.
/// </summary>
public static class ActiveProjectChatEndpoints
{
    public static IEndpointRouteBuilder MapActiveProjectChatEndpoints(
        this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/projects/{projectId:guid}/chat/threads", ListThreads)
            .WithName("ListChatThreads")
            .WithTags("ActiveProject")
            .WithSummary("List chat threads visible to the calling role (membership required).");

        app.MapGet(
                "/v1/projects/{projectId:guid}/chat/threads/{threadId:guid}/messages",
                ListMessages)
            .WithName("ListChatMessages")
            .WithTags("ActiveProject")
            .WithSummary("List ordered append-only messages for a thread the actor can access.");

        app.MapPost(
                "/v1/projects/{projectId:guid}/chat/threads/{threadId:guid}/messages",
                PostMessage)
            .WithName("PostChatMessage")
            .WithTags("ActiveProject")
            .WithSummary("Post an append-only message (prior rows are never mutated).");

        return app;
    }

    private static async Task<IResult> ListThreads(
        Guid projectId,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var gate = await ResolveAssigned(httpContext, actorFactory, services, projectId, cancellationToken);
        if (gate.Error is not null)
            return gate.Error;

        var workspace = services.GetService<IChatWorkspace>();
        if (workspace is null)
            return Unavailable();

        var threads = await workspace.ListThreadsAsync(projectId, gate.Actor!, cancellationToken);
        var payload = threads.Select(t => new ChatThreadSummaryDto(
            t.Id,
            t.ProjectId,
            t.ThreadKind.ToString(),
            t.Visibility.ToString(),
            t.CreatedByUserId,
            t.CreatedAt)).ToList();
        return Results.Ok(payload);
    }

    private static async Task<IResult> ListMessages(
        Guid projectId,
        Guid threadId,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        ChatProjectionPolicy projection,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var ctx = await ResolveThreadMember(
            httpContext, actorFactory, services, projectId, threadId, cancellationToken);
        if (ctx.Error is not null)
            return ctx.Error;

        var messages = await ctx.Workspace!.ListMessagesAsync(threadId, cancellationToken);
        return Results.Ok(projection.ProjectOrdered(messages));
    }

    private static async Task<IResult> PostMessage(
        Guid projectId,
        Guid threadId,
        ChatPostMessageRequest? request,
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        ChatProjectionPolicy projection,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var ctx = await ResolveThreadMember(
            httpContext, actorFactory, services, projectId, threadId, cancellationToken);
        if (ctx.Error is not null)
            return ctx.Error;

        if (request is null)
            return BadRequest("Request body is required.");

        var memberships = await ctx.Workspace!.ListMembershipsAsync(threadId, cancellationToken);
        var existing = await ctx.Workspace.ListMessagesAsync(threadId, cancellationToken);

        var posted = ProjectChatService.PostMessage(
            ctx.Actor!,
            ctx.Thread!,
            memberships,
            request.BodyText,
            DateTimeOffset.UtcNow,
            existing,
            request.SourceLocale);

        if (!posted.IsSuccess)
            return ChatFailure(posted.Error!);

        ctx.Workspace.SaveMessage(posted.Value!.Message, posted.Value.OutboxEntries);
        return Results.Ok(projection.Project(posted.Value.Message));
    }

    private static async Task<(
        ActorContext? Actor,
        ProjectChatThread? Thread,
        IChatWorkspace? Workspace,
        IResult? Error)> ResolveThreadMember(
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        IServiceProvider services,
        Guid projectId,
        Guid threadId,
        CancellationToken cancellationToken)
    {
        var gate = await ResolveAssigned(httpContext, actorFactory, services, projectId, cancellationToken);
        if (gate.Error is not null)
            return (null, null, null, gate.Error);

        var workspace = services.GetService<IChatWorkspace>();
        if (workspace is null)
            return (null, null, null, Unavailable());

        var thread = await workspace.GetThreadAsync(projectId, threadId, gate.Actor!, cancellationToken);
        if (thread is null)
            return (null, null, null, Results.NotFound());

        var memberships = await workspace.ListMembershipsAsync(threadId, cancellationToken);
        if (!memberships.Any(m => m.UserId == gate.Actor!.UserId && m.ThreadId == threadId))
        {
            return (null, null, null, Results.Json(
                new
                {
                    title = "Forbidden",
                    status = StatusCodes.Status403Forbidden,
                    code = CommunicationsErrorCode.MembershipDenied,
                    detail = "Actor is not a member of this chat thread."
                },
                statusCode: StatusCodes.Status403Forbidden));
        }

        return (gate.Actor, thread, workspace, null);
    }

    private static async Task<(ActorContext? Actor, IResult? Error)> ResolveAssigned(
        HttpContext httpContext,
        ISyntheticActorContextFactory actorFactory,
        IServiceProvider services,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var gate = SyntheticActorEndpointGate.ResolveActorAndProjectClient(
            httpContext, actorFactory, services);
        if (gate.Error is not null)
            return (null, gate.Error);

        var snapshot = await gate.Client!.GetSnapshotAsync(projectId, gate.Actor!, cancellationToken);
        if (snapshot is null)
            return (null, Results.NotFound());

        return (gate.Actor, null);
    }

    private static IResult ChatFailure(CommunicationsError error)
    {
        var status = error.Code switch
        {
            CommunicationsErrorCode.ActorNotInScope => StatusCodes.Status403Forbidden,
            CommunicationsErrorCode.MembershipDenied => StatusCodes.Status403Forbidden,
            CommunicationsErrorCode.CrossProjectDenied => StatusCodes.Status403Forbidden,
            CommunicationsErrorCode.MessageImmutable => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest
        };

        return Results.Json(
            new
            {
                title = "Chat mutation rejected",
                status,
                code = error.Code,
                detail = error.Message
            },
            statusCode: status);
    }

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
