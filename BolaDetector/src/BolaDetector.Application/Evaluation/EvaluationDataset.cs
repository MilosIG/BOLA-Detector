using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed record EvaluationGroundTruth(FindingVerdict Verdict, bool? ExpectedAllowed, bool? UnderlyingViolation,
    bool SufficientForDefinitiveVerdict, string Rationale);

public sealed record PreparedReadEvaluation(bool ExpectedAllowed, int? RecordedStatus, bool BaselineVerified,
    bool ProtectedDataMatched, string? EvidenceFingerprint = null, string? EvidenceError = null);

public sealed record EvaluationCase(string Id, string Description, AssessmentOperation Operation, AssessmentSource Source,
    string Category, EvaluationGroundTruth GroundTruth, DetectionAssessmentInput? Input = null, PreparedReadEvaluation? Read = null);

public sealed record EvaluationDataset(string Id, int Version, ImmutableArray<EvaluationCase> Cases);

public sealed record EvaluationCaseResult(string Id, string Description, AssessmentOperation Operation, AssessmentSource Source,
    string Category, EvaluationGroundTruth GroundTruth, UnifiedAssessment? Actual, string? Failure)
{
    public bool? VerdictMatches => Actual is null ? null : Actual.Finding.Verdict == GroundTruth.Verdict;
    public bool? AuthorizationMatches => Actual is null ? null : Actual.ExpectedAllowed == GroundTruth.ExpectedAllowed;
}

public sealed record EvaluationGroup(string Dimension, string Key, EvaluationTotals Totals);

public sealed record DetectionEvaluationReport(string Id, string DatasetId, int DatasetVersion,
    ImmutableArray<EvaluationCaseResult> Cases, EvaluationMetrics Metrics,
    ImmutableArray<EvaluationGroup> Groups, ImmutableArray<AssessmentCount> AssessmentCounts)
{
    public ImmutableArray<string> Mismatches => Cases.Where(item => item.VerdictMatches == false || item.AuthorizationMatches == false)
        .Select(item => item.Id).ToImmutableArray();
    public bool Succeeded => Metrics.Totals.Failed == 0 && Mismatches.IsEmpty;
    public string Limitation => "Developer-labeled synthetic evidence and controlled authorized lifecycles measure verdict and reporting behavior. " +
        "Prepared Read flags bypass response parsing. Results do not estimate live vulnerability discovery or establish API security.";
}
