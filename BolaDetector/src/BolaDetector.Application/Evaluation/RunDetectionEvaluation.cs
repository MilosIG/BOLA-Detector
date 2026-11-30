using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class RunDetectionEvaluation(RunUnifiedDetectionAnalysis workflow)
{
    public DetectionEvaluationReport Execute(string id, EvaluationDataset dataset, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(dataset);
        Validate(dataset);
        var results = dataset.Cases.Select(item => Evaluate(item, cancellationToken)).ToImmutableArray();
        var scores = results.Select(Score).ToImmutableArray();
        var groups = Group("operation", results, item => item.Operation.ToString())
            .Concat(Group("source", results, item => item.Source.ToString()))
            .Concat(Group("category", results, item => item.Category))
            .Concat(Group("expectedVerdict", results, item => item.GroundTruth.Verdict.ToString()))
            .Concat(Group("actualVerdict", results, item => item.Actual?.Finding.Verdict.ToString() ?? "Unclassified"))
            .ToImmutableArray();
        var counts = new UnifiedDetectionReport(id, results
            .Where(item => item.Actual is not null).Select(item => item.Actual!).ToImmutableArray()).Counts;
        return new(id, dataset.Id, dataset.Version, results, CalculateEvaluationMetrics.Calculate(scores), groups, counts);
    }

    private EvaluationCaseResult Evaluate(EvaluationCase item, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        UnifiedAssessment? actual = null;
        string? failure = null;
        try
        {
            var input = item.Read is { } read ? PrepareRead(item, read) : item.Input;
            if (input is null)
                failure = "LifecycleUnavailable";
            else
            {
                var report = workflow.Execute(item.Id, [input]);
                if (report.Assessments is [var assessment] && assessment.Id == item.Id &&
                    assessment.Operation == item.Operation && assessment.Source == item.Source && Enum.IsDefined(assessment.Finding.Verdict))
                    actual = assessment;
                else
                    failure = "UnexpectedAssessment";
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or TimeoutException)
        {
            failure = "EvaluationFailed";
        }
        return new(item.Id, item.Description, item.Operation, item.Source, item.Category, item.GroundTruth, actual, failure);
    }

    private static ReadAssessmentInput PrepareRead(EvaluationCase item, PreparedReadEvaluation read)
    {
        var finding = FindingAnalyzer.AnalyzeRead(read.ExpectedAllowed, read.RecordedStatus, read.BaselineVerified,
            read.ProtectedDataMatched, read.EvidenceFingerprint, read.EvidenceError);
        var result = new ScenarioResult(item.Description, "synthetic-actor", "synthetic-resource", "GET", "/documents/synthetic-resource",
            read.ExpectedAllowed, new(read.RecordedStatus, 0, read.EvidenceError), finding.Verdict, finding.Explanation, finding.Evidence);
        return new(item.Id, result, item.Source);
    }

    private static IEnumerable<EvaluationGroup> Group(string dimension, ImmutableArray<EvaluationCaseResult> results,
        Func<EvaluationCaseResult, string> key) =>
        results.GroupBy(key, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new EvaluationGroup(dimension, group.Key,
                CalculateEvaluationMetrics.Summarize(group.Select(Score).ToImmutableArray())));

    private static EvaluationScore Score(EvaluationCaseResult item) =>
        new(item.GroundTruth.Verdict, item.Actual?.Finding.Verdict, item.GroundTruth.UnderlyingViolation);

    private static void Validate(EvaluationDataset dataset)
    {
        if (string.IsNullOrWhiteSpace(dataset.Id) || dataset.Version <= 0 || dataset.Cases.IsDefaultOrEmpty)
            throw new ArgumentException("The evaluation requires a dataset identifier, positive version, and cases.", nameof(dataset));

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in dataset.Cases)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Id) || !ids.Add(item.Id) ||
                string.IsNullOrWhiteSpace(item.Description) || string.IsNullOrWhiteSpace(item.Category) ||
                item.GroundTruth is not { } truth || !Enum.IsDefined(truth.Verdict) ||
                string.IsNullOrWhiteSpace(truth.Rationale) || !Enum.IsDefined(item.Operation) || !Enum.IsDefined(item.Source) ||
                !Compatible(item))
                throw new ArgumentException("A dataset case is invalid, incompatible, or duplicates another identifier.", nameof(dataset));
        }
    }

    private static bool Compatible(EvaluationCase item)
    {
        if (item.Read is not null)
            return item.Input is null && item.Operation == AssessmentOperation.Read && item.Source == AssessmentSource.Synthetic;
        if (item.Input is null)
            return item.Operation is AssessmentOperation.Write or AssessmentOperation.Delete &&
                item.Source is AssessmentSource.AuthorizedInMemoryLifecycle or AssessmentSource.AuthorizedHttpLifecycle;
        if (item.Input.Id != item.Id)
            return false;

        return item.Input switch
        {
            ReadAssessmentInput { Result.Method: "GET" } read => item.Operation == AssessmentOperation.Read &&
                item.Source == read.Source && item.Source is AssessmentSource.Synthetic or AssessmentSource.Recorded or AssessmentSource.ReadExecution,
            WriteAssessmentInput { Operation: not null } write => item.Operation == AssessmentOperation.Write &&
                item.Source == (write.Synthetic ? AssessmentSource.Synthetic : AssessmentSource.Recorded),
            DeleteAssessmentInput { Operation: not null } delete => item.Operation == AssessmentOperation.Delete &&
                item.Source == (delete.Synthetic ? AssessmentSource.Synthetic : AssessmentSource.Recorded),
            LifecycleWriteAssessmentInput { Lifecycle: not null } write => item.Operation == AssessmentOperation.Write &&
                MatchesOrigin(item.Source, write.Origin),
            LifecycleDeleteAssessmentInput { Lifecycle: not null } delete => item.Operation == AssessmentOperation.Delete &&
                MatchesOrigin(item.Source, delete.Origin),
            _ => false
        };
    }

    private static bool MatchesOrigin(AssessmentSource source, LifecycleObservationOrigin origin) =>
        (source, origin) is (AssessmentSource.AuthorizedHttpLifecycle, LifecycleObservationOrigin.Http) or
            (AssessmentSource.AuthorizedInMemoryLifecycle, LifecycleObservationOrigin.InMemory);
}
