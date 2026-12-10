using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class ChangeProject(IProjectLifecyclePersistence projects)
{
    public Task<ProjectChangeResult> RenameAsync(string trustedOwnerId, Guid id, string? name, CancellationToken cancellationToken)
    {
        Validate(trustedOwnerId, id, cancellationToken);
        return ProjectName.Normalize(name) is { } normalized
            ? projects.RenameAsync(trustedOwnerId, id, normalized, cancellationToken)
            : Task.FromResult(new ProjectChangeResult(ProjectChangeStatus.InvalidName));
    }

    public Task<ProjectChangeResult> ArchiveAsync(string trustedOwnerId, Guid id, CancellationToken cancellationToken)
    {
        Validate(trustedOwnerId, id, cancellationToken);
        return projects.ArchiveAsync(trustedOwnerId, id, cancellationToken);
    }

    public Task<ProjectChangeResult> RestoreAsync(string trustedOwnerId, Guid id, CancellationToken cancellationToken)
    {
        Validate(trustedOwnerId, id, cancellationToken);
        return projects.RestoreAsync(trustedOwnerId, id, cancellationToken);
    }

    private static void Validate(string trustedOwnerId, Guid id, CancellationToken token)
    {
        if (!PlatformUserId.IsValid(trustedOwnerId) || id == Guid.Empty)
        {
            throw new ArgumentException("A valid trusted owner and project ID are required.");
        }

        token.ThrowIfCancellationRequested();
    }
}
