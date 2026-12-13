using BolaDetector.Application;
using BolaDetector.Domain;
using NUnit.Framework;

namespace BolaDetector.UnitTests.Projects;

public sealed class InterruptedRunTests
{
    private static readonly DateTime Start = DateTime.UnixEpoch.AddMinutes(1);

    [TestCase("managed", "submitted")]
    [TestCase("managed", "completed")]
    [TestCase("managed", "failed")]
    [TestCase("managed", "cancelled")]
    [TestCase("historical", "running")]
    [TestCase("analysis", "running")]
    public void HandoffCannotRewriteOtherStatesOrKinds(string kind, string status)
    {
        var row = new ManagedRunState(kind, status, DateTime.UnixEpoch, status == "submitted" ? null : Start, null);
        var result = ManagedRunLifecycle.ReconcileInterrupted(row, Start, DateTimeOffset.UtcNow);
        Assert.That(result.Outcome, Is.Not.EqualTo(RunLifecycleOutcome.Transitioned));
        Assert.That(result.State, Is.SameAs(row));
    }

    [Test]
    public void ExactHandoffIsIdempotentAndPreservesOriginalUtcStart()
    {
        var row = new ManagedRunState("managed", "running", DateTime.UnixEpoch, Start, null);
        var stale = ManagedRunLifecycle.ReconcileInterrupted(row, Start.AddMinutes(-1), DateTimeOffset.UtcNow);
        Assert.That(stale.Outcome, Is.EqualTo(RunLifecycleOutcome.StateConflict));
        var first = ManagedRunLifecycle.ReconcileInterrupted(row, Start, DateTimeOffset.UnixEpoch);
        Assert.That(first.Outcome, Is.EqualTo(RunLifecycleOutcome.Transitioned));
        Assert.That(first.State, Is.EqualTo(row with { Status = "incomplete", FinishedAt = Start }));
        var second = ManagedRunLifecycle.ReconcileInterrupted(first.State, Start, DateTimeOffset.UtcNow);
        Assert.That(second.Outcome, Is.EqualTo(RunLifecycleOutcome.Repeated));
        Assert.That(second.State, Is.SameAs(first.State));
    }

    [Test]
    public async Task ExplicitConfirmationAndExactScopeRequiredBeforeStoreAccess()
    {
        var store = new Store();
        var service = new ReconcileInterruptedRun(store);
        var project = Guid.NewGuid();
        var run = Guid.NewGuid();
        const ExecutionHandoff stopped = ExecutionHandoff.PreviousExecutionStopped;
        Assert.Throws<InvalidOperationException>(() => service.ExecuteAsync(project, run, Start, ExecutionHandoff.Unconfirmed, default));
        Assert.Throws<ArgumentException>(() => service.ExecuteAsync(project, Guid.Empty, Start, stopped, default));
        Assert.Throws<ArgumentException>(() => service.ExecuteAsync(project, run, DateTime.SpecifyKind(Start, DateTimeKind.Local), stopped, default));
        Assert.Throws<OperationCanceledException>(() => service.ExecuteAsync(project, run, Start, stopped, new CancellationToken(true)));
        Assert.That(store.Call, Is.Null);
        using var cancellation = new CancellationTokenSource();
        await service.ExecuteAsync(project, run, Start, stopped, cancellation.Token);
        Assert.That(store.Call, Is.EqualTo((project, run, Start, cancellation.Token)));
    }

    private sealed class Store : IInterruptedRunStore
    {
        internal (Guid, Guid, DateTime, CancellationToken)? Call;
        public Task<RunLifecycleResult> MarkIncompleteAsync(Guid project, Guid run, DateTime start, CancellationToken token)
        {
            Call = (project, run, start, token);
            return Task.FromResult(new RunLifecycleResult(RunLifecycleOutcome.Missing));
        }
    }
}
