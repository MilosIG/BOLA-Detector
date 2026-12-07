using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed record UnifiedContextCount(AuthorizationContext? Context, int Count);

public sealed record UnifiedReportCoverage(
    int SubmittedAssessments, int ExecutedAssessments, int CompletedAssessments, int IncompleteAssessments, int InvalidAssessments,
    int SufficientEvidenceAssessments, int InsufficientEvidenceAssessments, int UniqueFindings,
    int SubmittedVerificationCases, int ExecutedVerificationCases, int UnexecutedLogicalCases,
    ImmutableArray<UnifiedContextCount> ByAuthorizationContext)
{
    public decimal? ExecutionFraction => SubmittedAssessments == 0 ? null : (decimal)ExecutedAssessments / SubmittedAssessments;
    public decimal? EvidenceFraction => SubmittedAssessments == 0 ? null : (decimal)SufficientEvidenceAssessments / SubmittedAssessments;
    public string Scope => "Assessment and verification counts use separate populations. Replay and functional reduction are excluded.";

    internal static UnifiedReportCoverage From(ImmutableArray<UnifiedAssessment> assessments,
        ImmutableArray<AuthorizationVerification> verification)
    {
        var invalid = assessments.Count(item => item.EvidenceIssue is WriteEvidenceIssue.ContextMismatch or WriteEvidenceIssue.ObservationOrder);
        var complete = assessments.Count(item => HasEvidence(item) && item.Finding.Verdict != FindingVerdict.LimitedVerification);
        var sufficient = assessments.Count(HasEvidence);
        return new(assessments.Length, assessments.Count(IsExecuted), complete, assessments.Length - complete - invalid, invalid,
            sufficient, assessments.Length - sufficient, assessments.Select(item => item.FindingId).OfType<Guid>().Distinct().Count(),
            verification.Length, verification.Count(item => item.Source is AuthorizationEvidenceSource.OwnerRuntime or
                AuthorizationEvidenceSource.ConfiguredRuntime && item.ExecutionId.HasValue && item.Outcome != AuthorizationVerificationOutcome.Unexecuted),
            verification.Count(item => item.Source == AuthorizationEvidenceSource.LogicalPlan && item.Outcome == AuthorizationVerificationOutcome.Unexecuted),
            [.. assessments.GroupBy(item => item.AuthorizationContext).OrderBy(group => group.Key)
                .Select(group => new UnifiedContextCount(group.Key, group.Count()))]);
    }

    private static bool IsExecuted(UnifiedAssessment assessment) =>
        assessment.Source is AssessmentSource.AuthorizedHttpLifecycle or AssessmentSource.AuthorizedInMemoryLifecycle
            ? assessment.Write?.LifecycleOutcome is not null || assessment.Delete?.LifecycleOutcome is not null
            : assessment.Source == AssessmentSource.ReadExecution && (assessment.ExecutionStatus is ExecutionStatus.Completed or ExecutionStatus.Failed ||
                assessment.ExecutionStatus is null && assessment.ExecutionId.HasValue);

    private static bool HasEvidence(UnifiedAssessment assessment) =>
        assessment.Operation == AssessmentOperation.Read
            ? assessment.Read is { Response.Error: null, PreparedEvidence.BaselineVerified: true } &&
                assessment.Finding.Verdict != FindingVerdict.LimitedVerification
            : assessment.EvidenceIssue == WriteEvidenceIssue.None;
}
