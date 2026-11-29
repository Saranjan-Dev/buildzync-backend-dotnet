using BuildZync.Domain.Modules.Administration;
using BuildZync.Domain.Modules.Projects;

namespace BuildZync.Application.Features.AiServices;

public interface ITrilingualAiStore
{
    Task<Project?> FindProjectAsync(string projectId, CancellationToken cancellationToken);

    Task<string?> FindChatMessageBodyAsync(Guid messageId, CancellationToken cancellationToken);

    Task SaveVoiceTranscriptAsync(AiJobRun job, AiVoiceTranscript transcript, CancellationToken cancellationToken);

    Task SaveGeneratedOutputAsync(AiJobRun job, AiGeneratedOutput output, CancellationToken cancellationToken);
}
