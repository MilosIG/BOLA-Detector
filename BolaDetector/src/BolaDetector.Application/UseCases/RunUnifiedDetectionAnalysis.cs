using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class RunUnifiedDetectionAnalysis(EvaluateRecordedWrite writes, EvaluateRecordedDelete deletes)
{
    public UnifiedDetectionReport Execute(string reportId, IEnumerable<DetectionAssessmentInput> inputs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportId);
        ArgumentNullException.ThrowIfNull(inputs);
        var batch = inputs.ToImmutableArray();
        if (batch.IsEmpty || batch.Any(item => item is null || string.IsNullOrWhiteSpace(item.Id)) ||
            batch.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != batch.Length)
            throw new ArgumentException("A report requires assessments with nonempty, unique identifiers.", nameof(inputs));

        return new(reportId, batch.Select(Evaluate).ToImmutableArray());
    }

    private UnifiedAssessment Evaluate(DetectionAssessmentInput input) => input switch
    {
        ReadAssessmentInput read => IncludeRead(read),
        WriteAssessmentInput { Operation: not null } write => IncludeWrite(write.Id,
            writes.FromSnapshots(write.Operation, write.Before, write.After, write.ProtectedField, write.IntendedValue, write.Synthetic),
            write.Operation.Rule),
        DeleteAssessmentInput { Operation: not null } delete => IncludeDelete(delete.Id,
            deletes.FromObservations(delete.Operation, delete.Before, delete.After, delete.Synthetic), delete.Operation.Rule),
        LifecycleWriteAssessmentInput { Lifecycle: not null } write => EvaluateLifecycleWrite(write, write.Lifecycle.HasUnresolvedCleanup),
        LifecycleDeleteAssessmentInput { Lifecycle: not null } delete => EvaluateLifecycleDelete(delete, delete.Lifecycle.HasUnresolvedCleanup),
        _ => throw new ArgumentException("The assessment type or its required input is unsupported.", nameof(input))
    };

    internal static UnifiedAssessment IncludeRead(ReadAssessmentInput input)
    {
        if (input.Result is not { Method: "GET" } result ||
            input.Source is not (AssessmentSource.ReadExecution or AssessmentSource.Recorded or AssessmentSource.Synthetic))
            throw new ArgumentException("Read reporting requires a GET result with compatible provenance.", nameof(input));
        return new(input.Id, AssessmentOperation.Read, input.Source, new(result.Verdict, result.Explanation, result.Evidence),
            input.ScenarioId, input.ExecutionId, read: result);
    }

    internal UnifiedAssessment EvaluateLiveMutation(DetectionAssessmentInput input) => input switch
    {
        LifecycleWriteAssessmentInput write => EvaluateLifecycleWrite(write, null),
        LifecycleDeleteAssessmentInput delete => EvaluateLifecycleDelete(delete, null),
        _ => throw new ArgumentException("A live lifecycle mutation is required.", nameof(input))
    };

    private UnifiedAssessment EvaluateLifecycleWrite(LifecycleWriteAssessmentInput input, bool? unresolvedCleanup)
    {
        var source = LifecycleSource(input.Origin);
        var assessment = writes.FromLifecycle(input.Lifecycle, input.Resource, input.UpdateOrder,
            input.Owner, input.Organization, input.Rule, input.IntendedValue, input.Isolated);
        return IncludeWrite(input.Id, assessment, input.Rule, source, unresolvedCleanup);
    }

    private UnifiedAssessment EvaluateLifecycleDelete(LifecycleDeleteAssessmentInput input, bool? unresolvedCleanup)
    {
        var source = LifecycleSource(input.Origin);
        var assessment = deletes.FromLifecycle(input.Lifecycle, input.Resource, input.DeleteOrder, input.Owner,
            input.Organization, input.Rule, source == AssessmentSource.AuthorizedHttpLifecycle
                ? DeleteEvidenceSource.AuthorizedHttpLifecycle : DeleteEvidenceSource.AuthorizedInMemoryLifecycle, input.Isolated);
        return IncludeDelete(input.Id, assessment, input.Rule, unresolvedCleanup);
    }

    private static AssessmentSource LifecycleSource(LifecycleObservationOrigin origin) => origin switch
    {
        LifecycleObservationOrigin.InMemory => AssessmentSource.AuthorizedInMemoryLifecycle,
        LifecycleObservationOrigin.Http => AssessmentSource.AuthorizedHttpLifecycle,
        _ => throw new ArgumentOutOfRangeException(nameof(origin))
    };

    private static UnifiedAssessment IncludeWrite(string id, RecordedWriteAssessment assessment, AccessRule? rule,
        AssessmentSource? lifecycleSource = null, bool? unresolvedCleanup = null) =>
        new(id, AssessmentOperation.Write, lifecycleSource ?? (assessment.Source == WriteEvidenceSource.Synthetic
            ? AssessmentSource.Synthetic : AssessmentSource.Recorded), assessment.Finding,
            executionId: assessment.Scope.ExecutionId, write: assessment, unresolvedCleanup: unresolvedCleanup, recordedRule: rule);

    private static UnifiedAssessment IncludeDelete(string id, RecordedDeleteAssessment assessment, AccessRule? rule,
        bool? unresolvedCleanup = null) =>
        new(id, AssessmentOperation.Delete, assessment.Source switch
        {
            DeleteEvidenceSource.Synthetic => AssessmentSource.Synthetic,
            DeleteEvidenceSource.Recorded => AssessmentSource.Recorded,
            DeleteEvidenceSource.AuthorizedInMemoryLifecycle => AssessmentSource.AuthorizedInMemoryLifecycle,
            DeleteEvidenceSource.AuthorizedHttpLifecycle => AssessmentSource.AuthorizedHttpLifecycle,
            _ => throw new ArgumentOutOfRangeException(nameof(assessment))
        }, assessment.Finding, executionId: assessment.Scope.ExecutionId, delete: assessment, unresolvedCleanup: unresolvedCleanup, recordedRule: rule);
}
