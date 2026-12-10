namespace BolaDetector.Application;

public interface IProjectLifecyclePersistence
{
    Task<ProjectChangeResult> RenameAsync(string trustedOwnerId, Guid projectId, string name, CancellationToken cancellationToken);
    Task<ProjectChangeResult> ArchiveAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken);
    Task<ProjectChangeResult> RestoreAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken);
}

public enum ProjectChangeStatus { Missing, Updated, Unchanged, Archived, InvalidName }

public sealed record ProjectChangeResult(ProjectChangeStatus Status, ProjectDetails? Project = null);
