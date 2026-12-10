using BolaDetector.Application;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

[TestFixture]
public sealed class ChangeProjectTests
{
    private const string Owner = "opaque-project-owner";
    private static readonly Guid Project = Guid.NewGuid();

    [TestCase(ProjectChangeStatus.Updated)]
    [TestCase(ProjectChangeStatus.Unchanged)]
    [TestCase(ProjectChangeStatus.Missing)]
    [TestCase(ProjectChangeStatus.Archived)]
    public async Task RenameNormalizesNameAndReturnsThePersistenceDecision(ProjectChangeStatus status)
    {
        var store = new Store(status);
        using var cancellation = new CancellationTokenSource();
        var result = await new ChangeProject(store).RenameAsync(Owner, Project, "  Café  ", cancellation.Token);
        Assert.That(store.Call, Is.EqualTo((Owner, Project, "Café", cancellation.Token)));
        Assert.That(result, Is.SameAs(store.Result));
    }

    [TestCase(false, ProjectChangeStatus.Updated)]
    [TestCase(false, ProjectChangeStatus.Unchanged)]
    [TestCase(true, ProjectChangeStatus.Updated)]
    [TestCase(true, ProjectChangeStatus.Unchanged)]
    public async Task LifecycleCommandsPassThroughTheirDistinctPersistenceOperations(bool restore, ProjectChangeStatus status)
    {
        var store = new Store(status);
        var useCase = new ChangeProject(store);
        var result = restore ? await useCase.RestoreAsync(Owner, Project, default) : await useCase.ArchiveAsync(Owner, Project, default);
        Assert.That(store.Call, Is.EqualTo((Owner, Project, restore ? "restore" : "archive", CancellationToken.None)));
        Assert.That(result, Is.SameAs(store.Result));
    }

    [Test]
    public async Task InvalidNameInvalidScopeAndCancellationDoNotReachPersistence()
    {
        var store = new Store(ProjectChangeStatus.Updated);
        var useCase = new ChangeProject(store);
        Assert.That((await useCase.RenameAsync(Owner, Project, " ", default)).Status, Is.EqualTo(ProjectChangeStatus.InvalidName));
        Assert.ThrowsAsync<ArgumentException>(() => useCase.ArchiveAsync(" ", Project, default));
        Assert.ThrowsAsync<ArgumentException>(() => useCase.RestoreAsync(Owner, Guid.Empty, default));
        Assert.ThrowsAsync<OperationCanceledException>(() => useCase.RestoreAsync(Owner, Project, new CancellationToken(true)));
        Assert.That(store.Call, Is.Null);
    }

    private sealed class Store(ProjectChangeStatus status) : IProjectLifecyclePersistence
    {
        internal ProjectChangeResult Result { get; } = new(status);
        internal (string Owner, Guid Id, string Value, CancellationToken Token)? Call { get; private set; }

        public Task<ProjectChangeResult> RenameAsync(string trustedOwnerId, Guid projectId, string name, CancellationToken cancellationToken) =>
            Record(trustedOwnerId, projectId, name, cancellationToken);

        public Task<ProjectChangeResult> ArchiveAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken) =>
            Record(trustedOwnerId, projectId, "archive", cancellationToken);

        public Task<ProjectChangeResult> RestoreAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken) =>
            Record(trustedOwnerId, projectId, "restore", cancellationToken);

        private Task<ProjectChangeResult> Record(string owner, Guid project, string value, CancellationToken token)
        {
            Call = (owner, project, value, token);
            return Task.FromResult(Result);
        }
    }
}
