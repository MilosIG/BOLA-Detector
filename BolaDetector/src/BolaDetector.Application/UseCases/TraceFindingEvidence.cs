using System.Collections.Immutable;
using System.Security.Cryptography;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class TraceFindingEvidence
{
    public RuntimeFindingTrace FromRuntime(string sequenceId, MultiIdentityReadResult result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sequenceId);
        ArgumentNullException.ThrowIfNull(result);
        var diagnostics = new List<TraceDiagnostic>();
        var traces = new List<RuntimeAssessmentTrace>();
        var lifecycle = result.Lifecycle;
        Guid? execution = lifecycle is { ExecutionId: var id } && id != Guid.Empty ? id : null;
        var relationships = lifecycle?.Relationships ?? [];
        if (!execution.HasValue)
            diagnostics.Add(new("FT_EXECUTION", null, "An execution identity is unavailable."));
        if (lifecycle is null || lifecycle.HasUnresolvedCleanup || lifecycle.Failure is not null)
            diagnostics.Add(new("FT_CLEANUP", null, "Lifecycle completion and cleanup are unresolved."));
        if (result.Steps.IsDefaultOrEmpty || result.Bindings.IsDefault || result.Owners.IsDefault ||
            relationships.IsDefault || lifecycle is { Resources.IsDefault: true } or { Events.IsDefault: true })
            return new(sequenceId, execution, result.Outcome, [], [],
                [.. diagnostics, new("FT_REFERENCES", null, "Required step, resource or lifecycle references are unavailable.")])
            {
                Workflow = result.Workflow,
                ExecutionDiagnostics = result.Diagnostics
            };

        if (result.Bindings.Select(binding => binding.LogicalResourceId).Distinct().Count() != result.Bindings.Length ||
            result.Bindings.Select(binding => binding.Identity.Id).Distinct().Count() != result.Bindings.Length ||
            result.Bindings.Any(binding => binding.ExecutionId != execution || binding.Identity.Id == Guid.Empty || binding.CreationKey == Guid.Empty))
            diagnostics.Add(new("FT_BINDINGS", null, "Runtime bindings must be unique and belong to this execution."));
        if (lifecycle is not null && result.Bindings.Any(binding =>
            !lifecycle.Resources.Any(resource => resource.Definition.Id == binding.LogicalResourceId &&
                resource.Identity == binding.Identity && resource.Cleanup == ResourceCleanupStatus.Completed)))
            diagnostics.Add(new("FT_CLEANUP", null, "The execution has bindings without confirmed cleanup."));
        if (result.Outcome == OpenApiLifecycleReadOutcome.Verified && lifecycle is not null &&
            !HasOrderedAbsence(lifecycle, result.Bindings))
            diagnostics.Add(new("FT_CLEANUP_ORDER", null, "Verified cleanup requires scoped absence in reverse dependency order."));

        var assessments = result.Steps.Select(step => step.RuntimeEvidence?.Assessment).OfType<UnifiedAssessment>().ToArray();
        if (result.RuntimeAnalysis is { } unified
            ? !execution.HasValue || unified.Id != execution.Value.ToString("N") ||
                unified.Assessments.Any(item => item.ExecutionId != execution) || !unified.Assessments.SequenceEqual(assessments)
            : assessments.Length > 0)
            diagnostics.Add(new("FT_UNIFIED", null, "The unified analysis does not match the execution and ordered step assessments."));

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var completed = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < result.Steps.Length; index++)
        {
            var step = result.Steps[index];
            var definition = step.Step;
            void Error(string code, string message) => diagnostics.Add(new(code, definition.Id, message));
            var initialDiagnostics = diagnostics.Count;
            if (string.IsNullOrWhiteSpace(definition.Id) || step.Order != index + 1 || definition.DependsOn.IsDefault ||
                definition.DependsOn.Any(dependency => !seen.Contains(dependency)) ||
                definition.DependsOn.Distinct().Count() != definition.DependsOn.Length || !seen.Add(definition.Id))
                Error("FT_ORDER", "Step identifiers and prerequisites must follow the recorded execution order.");
            if (step.Outcome is IdentityReadOutcome.Verified or IdentityReadOutcome.PolicyEvaluated &&
                !definition.DependsOn.IsDefault && definition.DependsOn.Any(dependency => !completed.Contains(dependency)))
                Error("FT_PREREQUISITE", "A completed step has an uncompleted prerequisite.");

            var matching = result.Bindings.Where(item => item.LogicalResourceId == definition.Resource).ToArray();
            var owners = result.Owners.Where(item => item.Resource == definition.Resource).ToArray();
            var binding = matching.Length == 1 ? matching[0] : null;
            var owner = owners.Length == 1 ? owners[0].Owner : null;
            var parentEdges = relationships.Where(edge => edge.Source == definition.Resource && edge.Kind == ResourceRelationshipKind.ParentChild).ToArray();
            var parent = parentEdges.Length == 1 ? parentEdges[0].Target : null;
            var saved = lifecycle?.Resources.Where(item => item.Definition.Id == definition.Resource).ToArray() ?? [];
            if (binding is null || owner is null || saved is not [{ } resource] || resource.Identity != binding.Identity ||
                resource.Definition.Type != binding.Identity.Type || binding.Owner != owner.Name || binding.ExecutionId != execution ||
                binding.Organization != LocalCrudOwnerProfile.Organization)
                Error("FT_RESOURCE", "A unique execution-scoped resource and owner are required.");
            else if (binding.Identity.Type == RelatedResourceType.Attachment
                ? parent is null || binding.Parent is null || binding.Parent.Type != RelatedResourceType.Document ||
                    result.Bindings.Count(item => item.LogicalResourceId == parent && item.Identity == binding.Parent &&
                        item.Owner == binding.Owner && item.Organization == binding.Organization) != 1
                : parentEdges.Length != 0 || binding.Parent is not null)
                Error("FT_PARENT", "The observed parent does not match the logical relationship.");
            if (saved is [{ Cleanup: not ResourceCleanupStatus.Completed }])
                Error("FT_CLEANUP", "The resource is missing confirmed cleanup.");
            if (step.Actor is not { } actor || actor.Name != definition.Actor || actor.Id == Guid.Empty || actor.OrganizationId == Guid.Empty ||
                (definition.Mode != IdentityReadMode.PolicyOnly && step.Actor != owner) ||
                (result.ExecutionModel is { } model && model.Identities.Count(identity =>
                    identity.Name == actor.Name && identity.Identity.Id == actor.Id && identity.Identity.OrganizationId == actor.OrganizationId) != 1))
                Error("FT_ACTOR", "The actor or organization does not match the assigned context.");
            if (binding is not null && lifecycle is not null &&
                (binding.ObservationOrder <= 0 || binding.ObservationOrder > lifecycle.Events.Length ||
                    !MatchesEvent(lifecycle.Events, binding.ObservationOrder, definition.Resource, "Observe")))
                Error("FT_ORDER", "The binding does not point to a lifecycle observation for this resource.");

            var evidence = step.RuntimeEvidence;
            var policyOnly = definition.Mode == IdentityReadMode.PolicyOnly;
            if (definition.Operation == AssessmentOperation.Read && step.Binding is { } readBinding &&
                (step.Actor is not { } readActor || !MatchesReadPlan(step, readBinding, readActor, binding, owner, result.Workflow)))
                Error("FT_OPENAPI", "The step binding and authorization context must match the planned OpenAPI operation.");
            if (policyOnly)
            {
                if (step.Outcome != IdentityReadOutcome.PolicyEvaluated || step.ExpectedAllowed is null || step.Binding?.Provenance != binding ||
                    step.Binding?.Selection.Case.ExpectedAllowed != step.ExpectedAllowed ||
                    step.Binding?.Selection.Case.OperationKey != definition.OperationKey ||
                    step.Binding?.Resource.OwnerId != owner?.Id || step.Binding?.Resource.OrganizationId != owner?.OrganizationId ||
                    evidence is not null || step.Verdict is not null || step.Observation is not null || step.Evidence is not null)
                    Error("FT_POLICY", "A policy-only step requires a decision and carries no runtime evidence.");
            }
            else if (binding is null || owner is null || evidence is null || lifecycle is null ||
                !MatchesEvidence(step, binding, owner, lifecycle))
                Error("FT_EVIDENCE", "Runtime evidence is missing or inconsistent with its step, source or observation window.");

            var status = diagnostics.Count != initialDiagnostics ? TraceEvidenceStatus.Incomplete
                : policyOnly ? TraceEvidenceStatus.PolicyOnly
                : IsComplete(step) ? TraceEvidenceStatus.Complete : TraceEvidenceStatus.Incomplete;
            var logical = StableId(sequenceId, definition.Id, definition.OperationKey, definition.Operation, definition.Resource, step.Actor?.Id);
            traces.Add(new(logical, !policyOnly && evidence is not null && execution.HasValue ? $"{execution:N}/{logical}" : null,
                definition with { IntendedValue = null }, step.Order, step.Actor, step.ExpectedAllowed, step.Outcome, status,
                binding, owner, parent, step.Binding?.Selection, policyOnly ? null : evidence,
                policyOnly ? null : step.Verdict, saved.Length == 1 ? saved[0].Cleanup : null));
            if (status != TraceEvidenceStatus.Incomplete && step.Outcome is IdentityReadOutcome.Verified or IdentityReadOutcome.PolicyEvaluated)
                completed.Add(definition.Id);
        }

        return new(sequenceId, execution, result.Outcome, relationships, [.. traces], [.. diagnostics])
        {
            Bindings = result.Bindings,
            Workflow = result.Workflow,
            ExecutionDiagnostics = result.Diagnostics
        };
    }

    public HistoricalFindingTrace FromRecorded(RecordedEvidenceArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        return new(null, artifact.ExecutionId, artifact.ScenarioId, artifact.AssessmentId, artifact.OriginalVerdict,
            artifact.Source, artifact, [new("FT_HISTORICAL", null, "The artifact preserves prepared comparison evidence. Live owner attribution and a runnable definition are unavailable.")]);
    }

    public HistoricalFindingTrace FromFinding(TestExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        var finding = execution.Finding;
        var diagnostics = new List<TraceDiagnostic>
        {
            new("FT_HISTORICAL", null, "The finding records execution and scenario identity. Lifecycle and sequence evidence are unavailable.")
        };
        if (finding is null || finding.ExecutionId != execution.Id || finding.Verdict != execution.Result?.Verdict ||
            finding.Verdict is not (FindingVerdict.ConfirmedViolation or FindingVerdict.PotentialViolation))
            diagnostics.Add(new("FT_FINDING", null, "A consistent finding occurrence is unavailable."));
        return new(diagnostics.Count == 1 ? finding!.Id : null, execution.Id, execution.ScenarioId, null,
            execution.Result?.Verdict, AssessmentSource.ReadExecution, null, [.. diagnostics]);
    }

    private static bool MatchesEvidence(IdentityReadStepResult step, LifecycleResourceBinding binding, ReadSequenceActor owner,
        LifecycleReadHistory lifecycle)
    {
        var evidence = step.RuntimeEvidence!;
        var assessment = evidence.Assessment;
        var definition = step.Step;
        if (evidence.Resource != binding || assessment.ExecutionId != binding.ExecutionId || assessment.Id != definition.Id ||
            assessment.Operation != definition.Operation || assessment.ExpectedAllowed != step.ExpectedAllowed ||
            assessment.Finding.Verdict != step.Verdict || assessment.ActualResourceId != binding.Identity.Id.ToString("N"))
            return false;

        if (definition.Operation == AssessmentOperation.Read)
            return evidence.OperationProvenance == "OpenApi" && assessment.Source == AssessmentSource.ReadExecution &&
                evidence.MutationOrders is null && evidence.MutationObservations is null &&
                step.Binding is { } selected && selected.Provenance == binding &&
                selected.Selection.Case.OperationKey == definition.OperationKey && selected.Selection.Case.Rule == evidence.Rule &&
                selected.Selection.Case.ExpectedAllowed == step.ExpectedAllowed && selected.Resource.OwnerId == owner.Id &&
                selected.Resource.OrganizationId == owner.OrganizationId && assessment.Read is { } read &&
                read.TestUser == definition.Actor && read.Response == step.Observation && read.PreparedEvidence == step.Evidence &&
                read.Method == selected.Selection.Operation.Method &&
                read.Path == selected.Selection.Operation.Path.Replace("{id}", selected.Resource.Id, StringComparison.Ordinal);

        if (assessment.Source != AssessmentSource.AuthorizedHttpLifecycle || evidence.OperationProvenance != definition.OperationKey ||
            assessment.Scope is not { } scope || scope.LogicalResource != definition.Resource || scope.ExecutionId != lifecycle.ExecutionId ||
            scope.Resource.OwnerId != owner.Id || scope.Resource.OrganizationId != owner.OrganizationId ||
            scope.ParentId != binding.Parent?.Id.ToString("N") || assessment.ActorId != step.Actor?.Id ||
            evidence.Rule.ResourceType != scope.Resource.ResourceType ||
            evidence.Rule.Action != (definition.Operation == AssessmentOperation.Write ? "write" : "delete") ||
            evidence.MutationOrders is not { } orders || evidence.MutationObservations is not { } observations ||
            RecordedObservationValidation.Ordered(orders.Before, orders.Operation, orders.After) != WriteEvidenceIssue.None ||
            orders.Before <= binding.ObservationOrder || orders.After > lifecycle.Events.Length ||
            (assessment.Write?.BeforeOrder ?? assessment.Delete?.BeforeOrder) != orders.Before ||
            (assessment.Write?.AfterOrder ?? assessment.Delete?.AfterOrder) != orders.After ||
            orders.Before != orders.Operation - 1 || orders.After != orders.Operation + 1 ||
            (assessment.Write?.OperationOrder ?? assessment.Delete?.OperationOrder) != orders.Operation)
            return false;

        var deleting = definition.Operation == AssessmentOperation.Delete;
        return observations.Before == lifecycle.Events[orders.Before - 1] &&
            observations.Operation == lifecycle.Events[orders.Operation - 1] &&
            observations.After == lifecycle.Events[orders.After - 1] &&
            observations.Operation.Outcome == (assessment.Write?.LifecycleOutcome ?? assessment.Delete?.LifecycleOutcome) &&
            MatchesEvent(lifecycle.Events, orders.Before, definition.Resource, "Observe") &&
            MatchesEvent(lifecycle.Events, orders.Operation, definition.Resource, deleting ? "Delete" : "Update") &&
            MatchesEvent(lifecycle.Events, orders.After, definition.Resource, deleting ? "VerifyAbsent" : "Observe");
    }

    private static bool MatchesReadPlan(IdentityReadStepResult step, LifecycleReadBinding read, ReadSequenceActor actor,
        LifecycleResourceBinding? binding, ReadSequenceActor? owner, OpenApiWorkflowResult? workflow) =>
        binding is not null && owner is not null && read.Provenance == binding &&
        read.Resource.Id == binding.Identity.Id.ToString("N") && read.Resource.ResourceType == "document" &&
        binding.Identity.Type == RelatedResourceType.Document &&
        read.Resource.OwnerId == owner.Id && read.Resource.OrganizationId == owner.OrganizationId &&
        read.Selection.Case.OperationKey == step.Step.OperationKey && read.Selection.Case.ExpectedAllowed == step.ExpectedAllowed &&
        read.Selection.Case.Context == AnalyzeOpenApiCoverage.Classify(actor.Id, actor.OrganizationId, read.Resource) &&
        workflow?.Plan?.Cases.Contains(read.Selection.Case) == true;

    private static bool HasOrderedAbsence(LifecycleReadHistory lifecycle, ImmutableArray<LifecycleResourceBinding> bindings)
    {
        var absence = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < lifecycle.Events.Length; index++)
        {
            var item = lifecycle.Events[index];
            if (item.Order != index + 1)
                return false;
            if (item.Operation is "VerifyAbsent" or "CleanupVerifyAbsent" && item.Outcome == "Absent" &&
                !absence.TryAdd(item.Resource, item.Order))
                return false;
        }

        return bindings.All(binding => absence.TryGetValue(binding.LogicalResourceId, out var order) && order > binding.ObservationOrder) &&
            lifecycle.Relationships.All(edge => absence.TryGetValue(edge.Source, out var dependent) &&
                absence.TryGetValue(edge.Target, out var prerequisite) && dependent < prerequisite);
    }

    private static bool MatchesEvent(ImmutableArray<RelatedResourceEvent> events, int order, string resource, string operation) =>
        events[order - 1] is { } item && item.Order == order && item.Resource == resource && item.Operation == operation;

    private static bool IsComplete(IdentityReadStepResult step) => step.RuntimeEvidence!.Assessment switch
    {
        { Read.ReadEvidence: { } read } => step.Evidence?.BaselineVerified == true &&
            read.Actual.ResourceIdentityVerified == true && read.ComparisonCompleteness == ReadEvidenceCompleteness.Complete &&
            read.Actual.ProtectedFields == ReadEvidenceCompleteness.Complete,
        { Write: { Issue: WriteEvidenceIssue.None, BeforeAvailable: true, AfterAvailable: true } } => true,
        { Delete: { Issue: WriteEvidenceIssue.None, BaselineVerified: true, AfterAvailable: true } } => true,
        _ => false
    };

    private static string StableId(string sequenceId, string stepId, string operationKey, AssessmentOperation operation, string resource, Guid? actor)
    {
        // Length-delimited components keep the logical key stable across fresh executions.
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(sequenceId);
        writer.Write(stepId ?? "");
        writer.Write(operationKey ?? "");
        writer.Write((int)operation);
        writer.Write(resource ?? "");
        writer.Write(actor?.ToString("N") ?? "");
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }
}
