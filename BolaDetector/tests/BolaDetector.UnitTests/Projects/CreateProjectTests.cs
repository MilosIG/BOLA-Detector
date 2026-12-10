using BolaDetector.Application;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

[TestFixture]
public sealed class CreateProjectTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1)).AddTicks(1234567);
    private const string Owner = "opaque-owner";

    [Test]
    public async Task CreatesNormalizedUnicodeNameAtTheUtf16LimitAndReturnsThePersistedValues()
    {
        var store = new RecordingStore();
        var useCase = new CreateProject(store, new FixedClock());
        var name = new string('ž', 158) + "😀";
        using var cancellation = new CancellationTokenSource();
        var result = await useCase.ExecuteAsync(Owner, " " + name + " ", cancellation.Token);

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.Id, Is.Not.EqualTo(Guid.Empty));
        Assert.That(result.Name, Is.EqualTo(name));
        Assert.That(result.CreatedAt, Is.EqualTo(Now.UtcDateTime.AddTicks(-7)));
        Assert.That(result.CreatedAt.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(store.Call, Is.EqualTo((Owner, result, cancellation.Token)));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  \t ")]
    [TestCase("internal\u0001control")]
    public async Task RejectsInvalidNamesWithoutWriting(string? name)
    {
        var store = new RecordingStore();
        Assert.That(await new CreateProject(store, new FixedClock()).ExecuteAsync(Owner, name, default), Is.Null);
        Assert.That(store.Call, Is.Null);
    }

    [Test]
    public async Task RejectsExcessUtf16LengthAndUnpairedSurrogates()
    {
        var store = new RecordingStore();
        var useCase = new CreateProject(store, new FixedClock());
        Assert.That(await useCase.ExecuteAsync(Owner, new string('x', 159) + "😀", default), Is.Null);
        Assert.That(await useCase.ExecuteAsync(Owner, "bad" + (char)0xd800, default), Is.Null);
        Assert.That(store.Call, Is.Null);
    }

    [Test]
    public void RejectsInvalidOwnerAndObservesCancellationBeforePersistence()
    {
        var store = new RecordingStore();
        var useCase = new CreateProject(store, new FixedClock());
        Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(" ", "Fixture", default));
        Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync("bad\u0001owner", "Fixture", default));
        Assert.ThrowsAsync<OperationCanceledException>(() => useCase.ExecuteAsync(Owner, "Fixture", new CancellationToken(true)));
        Assert.That(store.Call, Is.Null);
    }

    [Test]
    public void PersistenceFailurePropagatesWithoutRetry()
    {
        var store = new RecordingStore { Failure = new InvalidOperationException("fixture failure") };
        var useCase = new CreateProject(store, new FixedClock());
        Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() => useCase.ExecuteAsync(Owner, "Fixture", default)),
            Is.SameAs(store.Failure));
        Assert.That(store.Calls, Is.EqualTo(1));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingStore : IProjectPersistence
    {
        internal (string Owner, CreatedProject Project, CancellationToken Token)? Call { get; private set; }
        internal int Calls { get; private set; }
        internal Exception? Failure { get; init; }

        public Task CreateAsync(string trustedOwnerId, Guid projectId, string name, DateTime createdAt, CancellationToken cancellationToken)
        {
            Calls++;
            Call = (trustedOwnerId, new CreatedProject(projectId, name, createdAt), cancellationToken);
            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }

        public Task AppendVersionsAsync(string trustedOwnerId, Guid projectId, PreparedProjectVersions versions,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
