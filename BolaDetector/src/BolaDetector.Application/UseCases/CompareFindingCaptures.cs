using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum FindingCaptureComparisonOutcome { ConsistentEvidence, DifferentEvidence, Inconclusive, InvalidReference }

public sealed record FindingCaptureComparison(Guid FindingId, FindingCaptureComparisonOutcome Outcome,
    AuthorizationVerification? Original, AuthorizationVerification? Comparison, ImmutableArray<TraceDiagnostic> Diagnostics)
{
    public string Limitation => "Offline comparison of supplied observations. No independent execution or cleanup was performed.";
}

public sealed class CompareFindingCaptures(VerifyControlledAuthorization verifier)
{
    public FindingCaptureComparison Execute(ExecutableSequenceGeneration generation, VulnerabilityFinding finding,
        FixtureReadCapture original, FixtureReadCapture comparison)
    {
        var before = verifier.FromCapture(generation, original).Verification;
        var after = verifier.FromCapture(generation, comparison).Verification;
        if (finding.Id == Guid.Empty || finding.ExecutionId == Guid.Empty || finding.Verdict != FindingVerdict.ConfirmedViolation ||
            original.CaseId != comparison.CaseId || original.LogicalResource != comparison.LogicalResource ||
            (before?.ExecutionId is { } originalId && originalId != finding.ExecutionId))
            return Result(FindingCaptureComparisonOutcome.InvalidReference, "FC_REFERENCE", "The finding or logical capture references are inconsistent.");

        if (!Complete(before) || !Complete(after))
            return Result(FindingCaptureComparisonOutcome.Inconclusive, "FC_EVIDENCE", "Both captures require a complete independently scoped observation.");

        if (before!.ExpectedAllowed || after!.ExpectedAllowed || before.Verdict != FindingVerdict.ConfirmedViolation ||
            before.ExecutionId == after.ExecutionId || before.ResourceId == after.ResourceId ||
            before.Actor != after.Actor || before.Owner != after.Owner || before.Context != after.Context ||
            before.Rule != after.Rule || before.Operation != after.Operation || before.Source != after.Source)
            return Result(FindingCaptureComparisonOutcome.InvalidReference, "FC_CONTEXT", "The compared observations require separate executions and resources in the same denied context.");

        var matches = SemanticallyMatches(before, after);
        return matches ? new(finding.Id, FindingCaptureComparisonOutcome.ConsistentEvidence, before, after, [])
            : Result(FindingCaptureComparisonOutcome.DifferentEvidence, "FC_DIFFERENCE", "The supplied semantic evidence or verdict differs.");

        FindingCaptureComparison Result(FindingCaptureComparisonOutcome outcome, string code, string message) =>
            new(finding.Id, outcome, Redact(before), Redact(after), [new(code, null, message)]);
    }

    private static AuthorizationVerification? Redact(AuthorizationVerification? verification) =>
        verification?.Observation is { Error: not null } response
            ? verification with { Observation = response with { Error = "CapturedResponseError" } }
            : verification;

    internal static bool SemanticallyMatches(AuthorizationVerification before, AuthorizationVerification after) =>
        before.Evidence is { } original && after.Evidence is { } candidate &&
        before.Verdict == after.Verdict && original.Baseline == candidate.Baseline && original.Actual == candidate.Actual &&
        original.ComparisonCompleteness == candidate.ComparisonCompleteness && original.Fields.SequenceEqual(candidate.Fields);

    internal static bool Complete(AuthorizationVerification? observation) => observation is
    {
        ExecutionId: not null, OccurrenceId: not null, ResourceId: not null, EvidenceStatus: TraceEvidenceStatus.Complete,
        Evidence: not null, Verdict: not null
    };
}
