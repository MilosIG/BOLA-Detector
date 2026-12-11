using BolaDetector.Application;
using NUnit.Framework;

namespace BolaDetector.UnitTests.Projects;

[TestFixture]
public sealed class SubmitDetectionRunTests
{
    private const string Owner = "fixture-owner";
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(17);

    [TestCase(DetectionRunSubmissionStatus.Created)]
    [TestCase(DetectionRunSubmissionStatus.ProjectMissing)]
    [TestCase(DetectionRunSubmissionStatus.ProjectArchived)]
    [TestCase(DetectionRunSubmissionStatus.ConfigurationMissing)]
    public async Task PassesTrustedScopeAndImmutableReceiptThrough(DetectionRunSubmissionStatus status)
    {
        using var cancellation = new CancellationTokenSource();
        var store = new Store(status);
        var submit = new SubmitDetectionRun(store, new Clock());
        var result = await submit.ExecuteAsync(Owner, Project, 2, cancellation.Token);
        Assert.That(store.Input, Is.EqualTo((Owner, Project, 2u, cancellation.Token)));
        Assert.That(result.Status, Is.EqualTo(status));
        Assert.That(result, Is.SameAs(store.Result));
        if (status == DetectionRunSubmissionStatus.Created)
        {
            Assert.That(result.Run!.CreatedAt, Is.EqualTo(Now.UtcDateTime.AddTicks(-7)));
            Assert.That(result.Run.RunId, Is.Not.EqualTo(Guid.Empty));
            var next = await submit.ExecuteAsync(Owner, Project, 2, cancellation.Token);
            Assert.That(next.Run!.RunId, Is.Not.EqualTo(result.Run.RunId));
        }
    }

    [Test]
    public void InvalidOrCancelledRequestsDoNotCallTheStore()
    {
        var store = new Store(DetectionRunSubmissionStatus.Created);
        var submit = new SubmitDetectionRun(store, new Clock());
        Assert.Throws<ArgumentException>(() => submit.ExecuteAsync(" ", Project, 2, default));
        Assert.Throws<ArgumentException>(() => submit.ExecuteAsync(Owner, Guid.Empty, 2, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => submit.ExecuteAsync(Owner, Project, 0, default));
        Assert.Throws<OperationCanceledException>(() => submit.ExecuteAsync(Owner, Project, 2, new CancellationToken(true)));
        Assert.That(store.Input, Is.Null);
    }

    [Test]
    public void PersistenceFailureIsPropagatedWithoutRetry()
    {
        var store = new Store(DetectionRunSubmissionStatus.Created) { Failure = new InvalidOperationException("fixture failure") };
        var submit = new SubmitDetectionRun(store, new Clock());
        Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() => submit.ExecuteAsync(Owner, Project, 2, default)),
            Is.SameAs(store.Failure));
        Assert.That(store.Calls, Is.EqualTo(1));
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Store(DetectionRunSubmissionStatus status) : IDetectionRunSubmissionStore
    {
        internal (string, Guid, uint, CancellationToken)? Input { get; private set; }
        internal DetectionRunSubmissionResult? Result { get; private set; }
        internal Exception? Failure { get; init; }
        internal int Calls { get; private set; }

        public Task<DetectionRunSubmissionResult> SubmitAsync(string owner, Guid project, uint version, Guid run, DateTime created,
            CancellationToken token)
        {
            Calls++;
            Input = (owner, project, version, token);
            if (Failure is not null)
                return Task.FromException<DetectionRunSubmissionResult>(Failure);

            Result = new(status, status == DetectionRunSubmissionStatus.Created
                ? new(project, run, "managed", "submitted", version, 1, null, created, null, null)
                : null);
            return Task.FromResult(Result);
        }
    }
}
