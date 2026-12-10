using BolaDetector.Application;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

[TestFixture]
public sealed class ReadManagedProjectsTests
{
    private static readonly DateTime Timestamp = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const string Owner = "opaque-project-owner";

    [Test]
    public async Task LookaheadUsesTheLastReturnedItemAsBoundaryAndPassesScopeAndCancellation()
    {
        ProjectDetails[] rows = [new(Guid.NewGuid(), "first", Timestamp, null), new(Guid.NewGuid(), "extra", Timestamp, null)];
        var reader = new Reader(rows);
        var query = new ProjectPageQuery(ProjectStateFilter.Active, 1);
        using var cancellation = new CancellationTokenSource();
        var page = await new ReadManagedProjects(reader).ExecuteAsync(Owner, query, cancellation.Token);
        Assert.That(reader.Call, Is.EqualTo((Owner, query, cancellation.Token)));
        Assert.That(page.Items, Is.EqualTo(rows[..1]));
        Assert.That(page.Next, Is.EqualTo(new ProjectPageBoundary(Timestamp, rows[0].Id)));
    }

    [Test]
    public async Task DefaultsUseAllWithLimit25AndEmptyPageHasNoBoundary()
    {
        var query = new ProjectPageQuery();
        Assert.That(query.State, Is.EqualTo(ProjectStateFilter.All));
        Assert.That(query.Limit, Is.EqualTo(25));
        Assert.That(query.After, Is.Null);
        var page = await new ReadManagedProjects(new Reader([])).ExecuteAsync(Owner, query, default);
        Assert.That(page.Items, Is.Empty);
        Assert.That(page.Next, Is.Null);
    }

    [TestCase(0)]
    [TestCase(101)]
    public void InvalidLimitsAreRejected(int limit) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProjectPageQuery(limit: limit));

    [Test]
    public void InvalidStateAndBoundaryAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProjectPageQuery((ProjectStateFilter)99));
        Assert.Throws<ArgumentException>(() => new ProjectPageQuery(after: new(Timestamp, Guid.Empty)));
        Assert.Throws<ArgumentException>(() => new ProjectPageQuery(after: new(Timestamp.AddTicks(1), Guid.NewGuid())));
    }

    [Test]
    public void InvalidOwnerAndCancellationStopBeforeReading()
    {
        var reader = new Reader([]);
        var useCase = new ReadManagedProjects(reader);
        Assert.ThrowsAsync<ArgumentException>(() => useCase.ExecuteAsync(" ", new(), default));
        Assert.ThrowsAsync<OperationCanceledException>(() => useCase.ExecuteAsync(Owner, new(), new CancellationToken(true)));
        Assert.That(reader.Call, Is.Null);
    }

    [Test]
    public void ReadFailurePropagates()
    {
        var failure = new InvalidOperationException("fixture failure");
        var useCase = new ReadManagedProjects(new Reader([], failure));
        Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() => useCase.ExecuteAsync(Owner, new(), default)), Is.SameAs(failure));
    }

    private sealed class Reader(IReadOnlyList<ProjectDetails> rows, Exception? failure = null) : IManagedProjectReader
    {
        internal (string Owner, ProjectPageQuery Query, CancellationToken Token)? Call { get; private set; }

        public Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string trustedOwnerId, ProjectPageQuery query,
            CancellationToken cancellationToken)
        {
            Call = (trustedOwnerId, query, cancellationToken);
            return failure is null ? Task.FromResult(rows) : Task.FromException<IReadOnlyList<ProjectDetails>>(failure);
        }

        public Task<ProjectDetails?> FindDetailsAsync(string trustedOwnerId, Guid projectId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
