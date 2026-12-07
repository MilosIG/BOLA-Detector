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

        return Compose(reportId, batch.Select(Evaluate));
    }

    public static UnifiedDetectionReport Compose(string reportId, IEnumerable<UnifiedAssessment> assessments, UnifiedReportSections? sections = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportId);
        ArgumentNullException.ThrowIfNull(assessments);
        var snapshot = assessments.ToImmutableArray();
        UnifiedReportSections.Validate(snapshot, sections);
        return new(reportId, snapshot, sections);
    }

    private UnifiedAssessment Evaluate(DetectionAssessmentInput input) => input switch
    {
        ReadAssessmentInput read => IncludeRead(read),
        WriteAssessmentInput { Operation: not null } write => IncludeWrite(write.Id,
            writes.FromSnapshots(write.Operation, write.Before, write.After, write.ProtectedField, write.IntendedValue, write.Synthetic),
            write.Operation.Rule, actorOrganizationId: write.Operation.Actor.OrganizationId),
        DeleteAssessmentInput { Operation: not null } delete => IncludeDelete(delete.Id,
            deletes.FromObservations(delete.Operation, delete.Before, delete.After, delete.Synthetic), delete.Operation.Rule,
            actorOrganizationId: delete.Operation.Actor.OrganizationId),
        LifecycleWriteAssessmentInput { Lifecycle: not null } write => EvaluateLifecycleWrite(write, write.Lifecycle.HasUnresolvedCleanup),
        LifecycleDeleteAssessmentInput { Lifecycle: not null } delete => EvaluateLifecycleDelete(delete, delete.Lifecycle.HasUnresolvedCleanup),
        _ => throw new ArgumentException("The assessment type or its required input is unsupported.", nameof(input))
    };

    internal static UnifiedAssessment IncludeRead(ReadAssessmentInput input)
    {
        if (input.Result is not { Method: "GET" } result ||
            input.Source is not (AssessmentSource.ReadExecution or AssessmentSource.Recorded or AssessmentSource.Synthetic))
            throw new ArgumentException("Read reporting requires a GET result with compatible provenance.", nameof(input));

        var trace = result.ExecutionTrace;
        if (trace is not null)
        {
            if (input.Source == AssessmentSource.Synthetic || trace.ExecutionId == Guid.Empty || trace.ScenarioId == Guid.Empty ||
                (input.ExecutionId.HasValue && input.ExecutionId != trace.ExecutionId) ||
                (input.ScenarioId.HasValue && input.ScenarioId != trace.ScenarioId) ||
                (trace.Operation is { } operation && operation.Method != result.Method) ||
                (trace.Actor is { } actor && actor.Name != result.TestUser) ||
                (trace.Resource is { } resource && (resource.Id != result.ResourceId ||
                    (trace.Owner is { } owner && (owner.Id != resource.OwnerId || owner.OrganizationId != resource.OrganizationId)) ||
                    (trace.Rule is { } rule && (rule.ResourceType != resource.ResourceType || rule.Action != "read")))) ||
                (trace.Finding is { } finding && (finding.Id == Guid.Empty || finding.ExecutionId != trace.ExecutionId ||
                    finding.Verdict != result.Verdict || result.ExpectedAllowed ||
                    finding.Verdict is not (FindingVerdict.ConfirmedViolation or FindingVerdict.PotentialViolation))) ||
                (trace.Evidence is { } traced && result.PreparedEvidence is { } prepared && traced != prepared))
                throw new ArgumentException("The Read execution trace conflicts with the supplied assessment.", nameof(input));

            if (result.PreparedEvidence is null && trace.Evidence is { } evidence)
                result = result.WithReadEvidence(evidence);
        }

        return new(input.Id, AssessmentOperation.Read, input.Source, new(result.Verdict, result.Explanation, result.Evidence),
            input.ScenarioId ?? trace?.ScenarioId, input.ExecutionId ?? trace?.ExecutionId, read: result,
            recordedRule: trace?.Resource is null ? null : trace.Rule);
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
        return IncludeWrite(input.Id, assessment, input.Rule, source, unresolvedCleanup, input.Owner.Identity.OrganizationId,
            unresolvedCleanup.HasValue ? ProjectLifecycle(input.Lifecycle) : null);
    }

    private UnifiedAssessment EvaluateLifecycleDelete(LifecycleDeleteAssessmentInput input, bool? unresolvedCleanup)
    {
        var source = LifecycleSource(input.Origin);
        var assessment = deletes.FromLifecycle(input.Lifecycle, input.Resource, input.DeleteOrder, input.Owner,
            input.Organization, input.Rule, source == AssessmentSource.AuthorizedHttpLifecycle
                ? DeleteEvidenceSource.AuthorizedHttpLifecycle : DeleteEvidenceSource.AuthorizedInMemoryLifecycle, input.Isolated);
        return IncludeDelete(input.Id, assessment, input.Rule, unresolvedCleanup, input.Owner.Identity.OrganizationId,
            unresolvedCleanup.HasValue ? ProjectLifecycle(input.Lifecycle) : null);
    }

    private static LifecycleReadHistory ProjectLifecycle(RelatedResourceResult lifecycle) =>
        new(lifecycle.ExecutionId, lifecycle.Relationships,
            [.. lifecycle.Resources.Select(resource => new LifecycleReadResource(resource.Definition, resource.Identity,
                resource.Recovered, resource.Cleanup))], lifecycle.History, lifecycle.Failure, lifecycle.HasUnresolvedCleanup);

    private static AssessmentSource LifecycleSource(LifecycleObservationOrigin origin) => origin switch
    {
        LifecycleObservationOrigin.InMemory => AssessmentSource.AuthorizedInMemoryLifecycle,
        LifecycleObservationOrigin.Http => AssessmentSource.AuthorizedHttpLifecycle,
        _ => throw new ArgumentOutOfRangeException(nameof(origin))
    };

    private static UnifiedAssessment IncludeWrite(string id, RecordedWriteAssessment assessment, AccessRule? rule,
        AssessmentSource? lifecycleSource = null, bool? unresolvedCleanup = null, Guid? actorOrganizationId = null,
        LifecycleReadHistory? lifecycle = null) =>
        new(id, AssessmentOperation.Write, lifecycleSource ?? (assessment.Source == WriteEvidenceSource.Synthetic
            ? AssessmentSource.Synthetic : AssessmentSource.Recorded), assessment.Finding,
            executionId: assessment.Scope.ExecutionId, write: assessment, unresolvedCleanup: unresolvedCleanup, recordedRule: rule,
            actorOrganizationId: actorOrganizationId, lifecycle: lifecycle);

    private static UnifiedAssessment IncludeDelete(string id, RecordedDeleteAssessment assessment, AccessRule? rule,
        bool? unresolvedCleanup = null, Guid? actorOrganizationId = null, LifecycleReadHistory? lifecycle = null) =>
        new(id, AssessmentOperation.Delete, assessment.Source switch
        {
            DeleteEvidenceSource.Synthetic => AssessmentSource.Synthetic,
            DeleteEvidenceSource.Recorded => AssessmentSource.Recorded,
            DeleteEvidenceSource.AuthorizedInMemoryLifecycle => AssessmentSource.AuthorizedInMemoryLifecycle,
            DeleteEvidenceSource.AuthorizedHttpLifecycle => AssessmentSource.AuthorizedHttpLifecycle,
            _ => throw new ArgumentOutOfRangeException(nameof(assessment))
        }, assessment.Finding, executionId: assessment.Scope.ExecutionId, delete: assessment, unresolvedCleanup: unresolvedCleanup,
            recordedRule: rule, actorOrganizationId: actorOrganizationId, lifecycle: lifecycle);
}
