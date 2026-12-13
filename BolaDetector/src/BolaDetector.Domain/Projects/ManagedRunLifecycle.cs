namespace BolaDetector.Domain;

public enum ManagedRunDecision { Claim, CancelSubmitted, Complete, Incomplete, Fail, AcknowledgeCancellation }
public enum RunLifecycleOutcome { Transitioned, Repeated, InvalidTransition, Missing, ProjectArchived, StateConflict, AlreadyClaimed, CompletionDeferred }

public sealed record ManagedRunState(string Kind, string Status, DateTime CreatedAt, DateTime? StartedAt, DateTime? FinishedAt);
public sealed record ManagedRunTransition(RunLifecycleOutcome Outcome, ManagedRunState State);

public static class ManagedRunLifecycle
{
    public static ManagedRunTransition ReconcileInterrupted(ManagedRunState current, DateTime expectedStartUtc, DateTimeOffset now)
    {
        if (current.Kind != "managed")
            return new(RunLifecycleOutcome.Missing, current);
        if (expectedStartUtc.Kind != DateTimeKind.Utc || current.StartedAt != expectedStartUtc)
            return new(RunLifecycleOutcome.StateConflict, current);

        // An archived project permits termination of an already claimed run.
        return Decide(current, ManagedRunDecision.Incomplete, archived: false, now);
    }

    public static ManagedRunTransition Decide(ManagedRunState current, ManagedRunDecision decision, bool archived, DateTimeOffset now,
        bool durableOutcomeRecorded = false)
    {
        if (current.Kind != "managed")
            return new(RunLifecycleOutcome.Missing, current);

        var target = decision switch
        {
            ManagedRunDecision.Claim => "running",
            ManagedRunDecision.CancelSubmitted or ManagedRunDecision.AcknowledgeCancellation => "cancelled",
            ManagedRunDecision.Complete => "completed",
            ManagedRunDecision.Incomplete => "incomplete",
            ManagedRunDecision.Fail => "failed",
            _ => null
        };
        if (target is null)
            return new(RunLifecycleOutcome.InvalidTransition, current);

        if (current.Status is "completed" or "incomplete" or "failed" or "cancelled")
        {
            if (decision == ManagedRunDecision.Claim)
                return new(RunLifecycleOutcome.InvalidTransition, current);

            var compatibleCancellation = target != "cancelled" ||
                (current.StartedAt is null) == (decision == ManagedRunDecision.CancelSubmitted);
            return new(current.Status == target && compatibleCancellation
                ? RunLifecycleOutcome.Repeated : RunLifecycleOutcome.StateConflict, current);
        }

        var expected = decision is ManagedRunDecision.Claim or ManagedRunDecision.CancelSubmitted ? "submitted" : "running";
        if (current.Status != expected)
        {
            var outcome = current.Status == "running" ? decision switch
            {
                ManagedRunDecision.Claim => RunLifecycleOutcome.AlreadyClaimed,
                ManagedRunDecision.CancelSubmitted => RunLifecycleOutcome.StateConflict,
                _ => RunLifecycleOutcome.InvalidTransition
            } : RunLifecycleOutcome.InvalidTransition;
            return new(outcome, current);
        }

        if ((expected == "running") != current.StartedAt.HasValue || current.FinishedAt is not null)
            return new(RunLifecycleOutcome.InvalidTransition, current);
        if (decision == ManagedRunDecision.Claim && archived)
            return new(RunLifecycleOutcome.ProjectArchived, current);
        if (decision == ManagedRunDecision.Complete && !durableOutcomeRecorded)
            return new(RunLifecycleOutcome.CompletionDeferred, current);

        var utc = now.UtcDateTime;
        var time = utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
        if (time < current.CreatedAt)
            time = current.CreatedAt;
        if (current.StartedAt is { } started && time < started)
            time = started;

        var next = decision == ManagedRunDecision.Claim
            ? current with { Status = target, StartedAt = time }
            : current with { Status = target, FinishedAt = time };
        return new(RunLifecycleOutcome.Transitioned, next);
    }
}
