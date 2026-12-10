namespace BolaDetector.Application;

public interface IProjectAccessReader
{
    // A missing project and a project outside the trusted owner's scope both return null.
    Task<ProjectAccessMetadata?> FindOwnedAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken);
}

public sealed record ProjectAccessMetadata(Guid ProjectId, bool IsArchived);
