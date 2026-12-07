using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed record UnifiedOpenApiAssociation(string AssessmentId, OpenApiFindingAssessment Correspondence);

public sealed record UnifiedReportSections
{
    public OpenApiWorkflowResult? OpenApi { get; init; }
    public ImmutableArray<AuthorizationVerification> Verification { get; init; } = [];
    public ImmutableArray<UnifiedOpenApiAssociation> Correspondence { get; init; } = [];
    public ImmutableArray<ReplayComparisonEntry> Replay { get; init; } = [];
    public RegressionSequenceValidationResult? FunctionalReduction { get; init; }

    internal static void Validate(ImmutableArray<UnifiedAssessment> assessments, UnifiedReportSections? sections)
    {
        if (assessments.Any(item => item is null || string.IsNullOrWhiteSpace(item.Id)) ||
            assessments.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != assessments.Length)
            throw new ArgumentException("Assessment identifiers must be present and unique.", nameof(assessments));
        if (assessments.Where(item => item.FindingId.HasValue).GroupBy(item => item.FindingId).Any(group =>
            group.Select(item => (item.ExecutionId, item.ScenarioId, item.Resource, item.ActorId, item.ActorOrganizationId, item.Rule,
                item.Finding.Verdict)).Distinct().Count() > 1))
            throw new ArgumentException("References to one finding disagree about its original assessment.", nameof(assessments));

        if (sections is null)
            return;
        if (sections.Verification.IsDefault || sections.Correspondence.IsDefault || sections.Replay.IsDefault)
            throw new ArgumentException("Report section collections must be initialized.", nameof(sections));

        var indexed = assessments.ToDictionary(item => item.Id, StringComparer.Ordinal);
        if (sections.Verification.Any(item => item is null || !MatchesVerification(item, sections.OpenApi)))
            throw new ArgumentException("A verification case conflicts with its scope, workflow, or observation window.", nameof(sections));
        if (sections.Correspondence.Any(item => item is null || string.IsNullOrWhiteSpace(item.AssessmentId) ||
            !indexed.TryGetValue(item.AssessmentId, out var assessment) || !MatchesCorrespondence(item.Correspondence, assessment, sections.OpenApi)))
            throw new ArgumentException("An OpenAPI correspondence conflicts with its assessment or workflow.", nameof(sections));
        if (sections.Replay.Any(item => item is null || !MatchesReplay(item, indexed)))
            throw new ArgumentException("A replay comparison conflicts with its original assessment.", nameof(sections));
        if (sections.FunctionalReduction is { } reduction && !MatchesReduction(reduction))
            throw new ArgumentException("Functional reduction counts or execution results are inconsistent.", nameof(sections));
    }

    private static bool MatchesVerification(AuthorizationVerification item, OpenApiWorkflowResult? workflow)
    {
        if (item.Source == AuthorizationEvidenceSource.LogicalPlan &&
            (item.Outcome is not (AuthorizationVerificationOutcome.Unexecuted or AuthorizationVerificationOutcome.Unsupported or AuthorizationVerificationOutcome.Limited) ||
                item.ExecutionId.HasValue || item.Verdict.HasValue || item.Observation is not null || item.Evidence is not null ||
                item.Write is not null || item.Delete is not null || item.MutationOrders is not null || item.MutationObservations is not null))
            return false;
        if (item.MutationObservations is { } observations &&
            (item.MutationOrders is not { } orders || orders.Before <= 0 || orders.Before >= orders.Operation || orders.Operation >= orders.After ||
                observations.Before.Order != orders.Before || observations.Operation.Order != orders.Operation || observations.After.Order != orders.After ||
                observations.Before.Resource != item.LogicalResource || observations.Operation.Resource != item.LogicalResource ||
                observations.After.Resource != item.LogicalResource || observations.Before.Operation != "Observe" ||
                observations.Operation.Operation != (item.OperationType == AssessmentOperation.Delete ? "Delete" : "Update") ||
                observations.Operation.Outcome != (item.Write?.LifecycleOutcome ?? item.Delete?.LifecycleOutcome) ||
                observations.After.Operation != (item.OperationType == AssessmentOperation.Delete ? "VerifyAbsent" : "Observe")))
            return false;
        var scope = item.Write?.Scope ?? item.Delete?.Scope;
        if (scope is not null && (scope.ExecutionId != item.ExecutionId || scope.LogicalResource != item.LogicalResource ||
            scope.Resource.Id != item.ResourceId || scope.Resource.ResourceType != item.ResourceType ||
            scope.Resource.OwnerId != item.Owner?.Id || scope.Resource.OrganizationId != item.Owner?.OrganizationId ||
            (item.Write?.ActorId ?? item.Delete?.ActorId) != item.Actor?.Id))
            return false;

        return workflow is null || item.OperationType != AssessmentOperation.Read ||
            MatchesCase(workflow, item.CaseId, item.OperationKey, item.Rule, item.ExpectedAllowed, item.Context);
    }

    private static bool MatchesCorrespondence(OpenApiFindingAssessment? correspondence, UnifiedAssessment assessment,
        OpenApiWorkflowResult? workflow)
    {
        if (correspondence?.Evidence is not { } evidence || assessment.Read is not { } read)
            return false;
        if (evidence.ExecutionId != assessment.ExecutionId || evidence.ScenarioId != assessment.ScenarioId ||
            evidence.FindingId != assessment.FindingId || evidence.ResourceId != assessment.Resource?.Id ||
            evidence.ResourceType != assessment.Resource?.ResourceType || evidence.Actor != read.ExecutionTrace?.Actor ||
            evidence.Owner != read.ExecutionTrace?.Owner || evidence.Operation != read.ExecutionTrace?.Operation ||
            evidence.ExpectedAllowed != assessment.ExpectedAllowed || evidence.Rule != assessment.Rule ||
            evidence.Verdict != assessment.Finding.Verdict || evidence.Observation != read.Response)
            return false;
        if (evidence.Source != (assessment.Source == AssessmentSource.Recorded ? AuthorizationEvidenceSource.Recorded
            : read.ExecutionTrace is null ? null : AuthorizationEvidenceSource.ConfiguredRuntime))
            return false;
        if (correspondence.Correspondence != OpenApiFindingCorrespondence.Verified)
            return true;
        if (workflow?.Consistency is not { Succeeded: true } consistency || correspondence.OperationKey is not { } key ||
            evidence.Operation is not { } operation)
            return false;
        var configuredKey = $"{operation.Method} {operation.Path}";
        return (key == configuredKey || AssessOpenApiFinding.MatchesConfiguredRoute(consistency, key, configuredKey)) &&
            MatchesCase(workflow, correspondence.VerificationCaseId, key, evidence.Rule, evidence.ExpectedAllowed, assessment.AuthorizationContext);
    }

    private static bool MatchesCase(OpenApiWorkflowResult workflow, string? id, string? operation, AccessRule? rule, bool? expected,
        AuthorizationContext? context) =>
        workflow is { Succeeded: true, Plan: { } plan, Mapping: { } mapping } &&
        mapping.Operations.Count(item => item.OperationKey == operation && item.Rule == rule && item.ExclusionReason is null) == 1 &&
        plan.Cases.Count(item => item.Id == id && item.OperationKey == operation && item.Rule == rule &&
            item.ExpectedAllowed == expected && item.Context == context) == 1;

    private static bool MatchesReplay(ReplayComparisonEntry comparison, Dictionary<string, UnifiedAssessment> assessments)
    {
        if (comparison.Artifact is not { } artifact)
            return comparison.Outcome == ReplayComparisonOutcome.InvalidInput && comparison.CalculatedVerdict is null;
        if (!assessments.TryGetValue(artifact.AssessmentId, out var assessment) ||
            artifact.ExecutionId != assessment.ExecutionId || artifact.ScenarioId != assessment.ScenarioId ||
            artifact.Operation != assessment.Operation || artifact.Source != assessment.Source ||
            artifact.ExpectedAllowed != assessment.ExpectedAllowed || artifact.OriginalVerdict != assessment.Finding.Verdict ||
            artifact.ResourceType != assessment.Resource?.ResourceType || artifact.Rule != assessment.Rule ||
            artifact.LogicalResource != assessment.Scope?.LogicalResource || artifact.UnresolvedCleanup != assessment.HasUnresolvedCleanup ||
            (artifact.Sequence is { } sequence && !MatchesReplayLifecycle(sequence, assessment)))
            return false;

        if (artifact.Sequence is null)
        {
            var built = BuildRecordedEvidenceArtifact.Construct(assessment, null, artifact.Version);
            if (built.Artifact?.Id != artifact.Id)
                return false;
        }

        var checkedComparison = new CompareReplayResults().Compare(new(comparison.ReanalysisOutcome ?? ReanalysisOutcome.InvalidInput,
            artifact, comparison.CalculatedVerdict, comparison.Limitations, comparison.Diagnostics));
        return checkedComparison.Artifact == artifact && checkedComparison.Outcome == comparison.Outcome;
    }

    private static bool MatchesReplayLifecycle(ArtifactSequence sequence, UnifiedAssessment assessment) =>
        assessment.Lifecycle is { } history && sequence.ExecutionId == history.ExecutionId && sequence.Source == assessment.Source &&
        !sequence.Resources.IsDefault && !sequence.Relationships.IsDefault && !sequence.Steps.IsDefault &&
        sequence.Resources.ToHashSet().SetEquals(history.Resources.Select(item => item.Definition)) &&
        sequence.Relationships.ToHashSet().SetEquals(history.Relationships) &&
        sequence.Steps.All(step => step is not null) &&
        sequence.Steps.Select(step => (step.Order, step.LogicalResource, Category: step.Category.ToString(), step.Outcome))
            .SequenceEqual(history.Events.Select(item => (item.Order, item.Resource, item.Operation,
                BuildRecordedEvidenceArtifact.Outcome(item.Outcome) ?? ArtifactStepOutcome.Unrecognized)));

    private static bool MatchesReduction(RegressionSequenceValidationResult result)
    {
        if (result.Original.IsDefault || result.Reduced.IsDefault || result.Assertions.IsDefault ||
            result.Original.Length != result.Reduction.OriginalStepCount || result.Reduction.Comparison is not { } comparison)
            return false;
        if (result.Assessment == RegressionFunctionalAssessment.InvalidInput)
            return comparison.Error is not null && result.OriginalExecution is null && result.ReducedExecution is null && result.Assertions.IsEmpty;
        var validated = RegressionSequenceComparison.Compare(result.Original, result.Reduced, result.Reduction.CandidateEvaluationCount,
            result.Reduction.MaximumCandidateEvaluations, result.Reduction.TerminationReason);
        return comparison.Error is null && validated.Comparison?.Error is null && result.Reduced.Length == result.Reduction.RemainingStepCount &&
            result.Original.Select(item => item.Id).SequenceEqual(comparison.OriginalStepIds) &&
            result.Reduced.Select(item => item.Id).SequenceEqual(comparison.RetainedStepIds) &&
            result.Assertions.Select(item => item.StepId).SequenceEqual(comparison.RequiredAssertionIds) &&
            result.OriginalExecution is not null && result.ReducedExecution is not null &&
            (result.Assessment != RegressionFunctionalAssessment.Equivalent ||
                result.OriginalExecution.Completed && result.ReducedExecution.Completed &&
                result.OriginalExecution.Cleanup is ResourceCleanupStatus.NotRequired or ResourceCleanupStatus.Completed &&
                result.ReducedExecution.Cleanup is ResourceCleanupStatus.NotRequired or ResourceCleanupStatus.Completed &&
                ValidateDocumentRegressionSequence.ObservationsMatchAssertionOrder(result.OriginalExecution.Observations, comparison.RequiredAssertionIds) &&
                ValidateDocumentRegressionSequence.ObservationsMatchAssertionOrder(result.ReducedExecution.Observations, comparison.RequiredAssertionIds) &&
                result.Original.Where(step => comparison.RequiredAssertionIds.Contains(step.Id))
                    .Select(step => ValidateDocumentRegressionSequence.CompareAssertion(step, result.OriginalExecution, result.ReducedExecution))
                    .SequenceEqual(result.Assertions) &&
                result.Assertions.All(item => item.OriginalOutcome == RegressionAssertionOutcome.Passed &&
                    item.ReducedOutcome == RegressionAssertionOutcome.Passed));
    }
}
