using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class CreateProject(IProjectPersistence projects, TimeProvider timeProvider)
{
    public async Task<CreatedProject?> ExecuteAsync(string trustedOwnerId, string? proposedName, CancellationToken cancellationToken)
    {
        if (!PlatformUserId.IsValid(trustedOwnerId))
        {
            throw new ArgumentException("A valid trusted platform user ID is required.", nameof(trustedOwnerId));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (ProjectName.Normalize(proposedName) is not { } name)
        {
            return null;
        }

        var id = Guid.NewGuid();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var createdAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        await projects.CreateAsync(trustedOwnerId, id, name, createdAt, cancellationToken);
        return new CreatedProject(id, name, createdAt);
    }
}

public sealed record CreatedProject(Guid Id, string Name, DateTime CreatedAt);
