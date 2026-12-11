using BolaDetector.Application;
using BolaDetector.Domain;
using NUnit.Framework;

namespace BolaDetector.UnitTests.Projects;

[TestFixture]
public sealed class ManagedRunLifecycleTests
{
    private static readonly DateTime Created = DateTime.UnixEpoch.AddSeconds(10);
    private static readonly DateTime Started = Created.AddSeconds(1);
    private static readonly DateTime Finished = Started.AddSeconds(1);
    private static readonly DateTimeOffset Clock = new DateTimeOffset(Finished).AddTicks(17);

    private static IEnumerable<TestCaseData> Matrix()
    {
        // Decision order: claim, queued cancel, complete, incomplete, fail, acknowledged cancellation.
        var states = new[]
        {
            ("submitted", false, new[] { "Transitioned", "Transitioned", "InvalidTransition", "InvalidTransition", "InvalidTransition", "InvalidTransition" }),
            ("running", true, new[] { "AlreadyClaimed", "StateConflict", "Transitioned", "Transitioned", "Transitioned", "Transitioned" }),
            ("completed", true, new[] { "InvalidTransition", "StateConflict", "Repeated", "StateConflict", "StateConflict", "StateConflict" }),
            ("incomplete", true, new[] { "InvalidTransition", "StateConflict", "StateConflict", "Repeated", "StateConflict", "StateConflict" }),
            ("failed", true, new[] { "InvalidTransition", "StateConflict", "StateConflict", "StateConflict", "Repeated", "StateConflict" }),
            ("cancelled", false, new[] { "InvalidTransition", "Repeated", "StateConflict", "StateConflict", "StateConflict", "StateConflict" }),
            ("cancelled", true, new[] { "InvalidTransition", "StateConflict", "StateConflict", "StateConflict", "StateConflict", "Repeated" })
        };
        foreach (var (status, started, outcomes) in states)
        {
            foreach (var decision in Enum.GetValues<ManagedRunDecision>())
                yield return new TestCaseData(status, started, decision, Enum.Parse<RunLifecycleOutcome>(outcomes[(int)decision]));
        }
    }

    [TestCaseSource(nameof(Matrix))]
    public void EveryStateAndDecisionPreservesImmutableFields(string status, bool started, ManagedRunDecision decision,
        RunLifecycleOutcome expected)
    {
        var current = new ManagedRunState("managed", status, Created, started ? Started : null,
            status is "submitted" or "running" ? null : Finished);
        var result = ManagedRunLifecycle.Decide(current, decision, false, Clock, durableOutcomeRecorded: true);
        Assert.That(result.Outcome, Is.EqualTo(expected));
        if (expected != RunLifecycleOutcome.Transitioned)
        {
            Assert.That(result.State, Is.SameAs(current));
            return;
        }

        Assert.That(result.State.CreatedAt, Is.EqualTo(Created));
        var expectedStatus = decision switch
        {
            ManagedRunDecision.Claim => "running",
            ManagedRunDecision.Complete => "completed",
            ManagedRunDecision.Incomplete => "incomplete",
            ManagedRunDecision.Fail => "failed",
            _ => "cancelled"
        };
        Assert.That(result.State.Status, Is.EqualTo(expectedStatus));
        Assert.That(result.State.StartedAt, Is.EqualTo(decision == ManagedRunDecision.Claim ? Finished.AddTicks(10) : current.StartedAt));
        Assert.That(result.State.FinishedAt, Is.EqualTo(decision == ManagedRunDecision.Claim ? null : Finished.AddTicks(10)));
    }

    [Test]
    public void ArchiveAndClockRegressionPreserveChronology()
    {
        var pending = new ManagedRunState("managed", "submitted", Created, null, null);
        var beforeCreation = new DateTimeOffset(Created.AddSeconds(-1));
        Assert.That(ManagedRunLifecycle.Decide(pending, ManagedRunDecision.Claim, true, beforeCreation).Outcome,
            Is.EqualTo(RunLifecycleOutcome.ProjectArchived));
        Assert.That(ManagedRunLifecycle.Decide(pending, ManagedRunDecision.Claim, false, beforeCreation).State.StartedAt,
            Is.EqualTo(Created));
        Assert.That(ManagedRunLifecycle.Decide(pending, ManagedRunDecision.CancelSubmitted, true, beforeCreation).State,
            Is.EqualTo(pending with { Status = "cancelled", FinishedAt = Created }));
        var running = pending with { Status = "running", StartedAt = Started };
        Assert.That(ManagedRunLifecycle.Decide(running, ManagedRunDecision.AcknowledgeCancellation, true, beforeCreation).State,
            Is.EqualTo(running with { Status = "cancelled", FinishedAt = Started }));
        Assert.That(ManagedRunLifecycle.Decide(running, ManagedRunDecision.Complete, false, Clock).Outcome,
            Is.EqualTo(RunLifecycleOutcome.CompletionDeferred));
    }

    [TestCase("historical", "submitted", RunLifecycleOutcome.Missing)]
    [TestCase("analysis", "running", RunLifecycleOutcome.Missing)]
    [TestCase("managed", "unknown", RunLifecycleOutcome.InvalidTransition)]
    public void NonManagedAndUnknownStatusesCannotBeClaimed(string kind, string status, RunLifecycleOutcome expected)
    {
        var state = new ManagedRunState(kind, status, Created, null, null);
        var result = ManagedRunLifecycle.Decide(state, ManagedRunDecision.Claim, false, Clock);
        Assert.That(result.Outcome, Is.EqualTo(expected));
        Assert.That(result.State, Is.SameAs(state));
    }

    [Test]
    public async Task UseCaseDelegatesScopedTypedOperationsAndHonorsCancellation()
    {
        var store = new LifecycleStore();
        var service = new ManageDetectionRunLifecycle(store);
        var project = Guid.NewGuid();
        var run = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        Assert.That(await service.ClaimAsync(project, run, token), Is.SameAs(store.Result));
        Assert.That(store.Call, Is.EqualTo((project, run, ManagedRunDecision.Claim, token)));
        await service.CancelSubmittedAsync(project, run, token);
        Assert.That(store.Call.Decision, Is.EqualTo(ManagedRunDecision.CancelSubmitted));
        await service.AcknowledgeCancellationAsync(project, run, token);
        Assert.That(store.Call.Decision, Is.EqualTo(ManagedRunDecision.AcknowledgeCancellation));
        await service.FinishAsync(project, run, RunTerminalDecision.Incomplete, token);
        Assert.That(store.Call.Decision, Is.EqualTo(ManagedRunDecision.Incomplete));
        await service.FinishAsync(project, run, RunTerminalDecision.Failed, token);
        Assert.That(store.Call.Decision, Is.EqualTo(ManagedRunDecision.Fail));
        Assert.Throws<ArgumentOutOfRangeException>(() => service.FinishAsync(project, run, (RunTerminalDecision)99, token));
        Assert.Throws<ArgumentException>(() => service.ClaimAsync(Guid.Empty, run, token));
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => service.ClaimAsync(project, run, token));
        Assert.That(store.Call.Decision, Is.EqualTo(ManagedRunDecision.Fail));
    }

    private sealed class LifecycleStore : IDetectionRunLifecycleStore
    {
        internal (Guid Project, Guid Run, ManagedRunDecision Decision, CancellationToken Token) Call { get; private set; }
        internal RunLifecycleResult Result { get; } = new(RunLifecycleOutcome.StateConflict);

        public Task<RunLifecycleResult> ApplyAsync(Guid project, Guid run, ManagedRunDecision decision, CancellationToken token)
        {
            Call = (project, run, decision, token);
            return Task.FromResult(Result);
        }
    }
}
