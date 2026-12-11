using BolaDetector.Application;
using NUnit.Framework;

namespace BolaDetector.UnitTests.Projects;

[TestFixture]
public sealed class ReadDetectionRunsTests
{
    [Test]
    public async Task DelegatesScopedReadsAndBuildsContinuationFromLastReturnedItem()
    {
        var project = Guid.NewGuid();
        var run = new SubmittedDetectionRun(project, Guid.NewGuid(), "managed", "submitted", 2, 1, null, DateTime.UnixEpoch, null, null);
        var reader = new Reader(run);
        var read = new ReadDetectionRuns(reader);
        using var cancellation = new CancellationTokenSource();
        var query = new DetectionRunQuery(1, "submitted", 2);
        var page = await read.ListAsync("owner", project, query, cancellation.Token);
        Assert.That(reader.Scope, Is.EqualTo(("owner", project, cancellation.Token)));
        Assert.That(reader.Query, Is.SameAs(query));
        Assert.That(page.Items, Is.EqualTo(new[] { run }));
        Assert.That(page.Next, Is.EqualTo(new DetectionRunBoundary(run.CreatedAt, run.RunId)));
        Assert.That(await read.DetailsAsync("owner", project, run.RunId, cancellation.Token), Is.EqualTo(run));
        Assert.That(await read.DetailsAsync("owner", project, Guid.NewGuid(), cancellation.Token), Is.Null);
    }

    [Test]
    public void InvalidInputsAndCancellationAreRejectedBeforeRead()
    {
        var read = new ReadDetectionRuns(new Reader(null));
        Assert.Throws<ArgumentException>(() => read.DetailsAsync("owner", Guid.Empty, Guid.NewGuid(), default));
        Assert.Throws<ArgumentException>(() => read.DetailsAsync("owner", Guid.NewGuid(), Guid.Empty, default));
        Assert.Throws<OperationCanceledException>(() => read.DetailsAsync("owner", Guid.NewGuid(), Guid.NewGuid(), new CancellationToken(true)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DetectionRunQuery(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DetectionRunQuery(1, configurationVersion: 0));
        Assert.Throws<ArgumentException>(() => new DetectionRunQuery(1, "unknown"));
        Assert.Throws<ArgumentException>(() => new DetectionRunQuery(1, after: new(DateTime.UnixEpoch.AddTicks(1), Guid.NewGuid())));
    }

    private sealed class Reader(SubmittedDetectionRun? run) : IDetectionRunReader
    {
        internal (string, Guid, CancellationToken)? Scope { get; private set; }
        internal DetectionRunQuery? Query { get; private set; }

        public Task<IReadOnlyList<SubmittedDetectionRun>> ListAsync(string owner, Guid project, DetectionRunQuery query, CancellationToken token)
        {
            Scope = (owner, project, token);
            Query = query;
            return Task.FromResult<IReadOnlyList<SubmittedDetectionRun>>([run!, run! with { RunId = Guid.NewGuid() }]);
        }

        public Task<SubmittedDetectionRun?> FindAsync(string owner, Guid project, Guid id, CancellationToken token) =>
            Task.FromResult(run?.RunId == id ? run : null);
    }
}
