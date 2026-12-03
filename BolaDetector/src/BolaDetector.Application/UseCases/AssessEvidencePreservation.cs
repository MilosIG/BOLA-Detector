using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class AssessEvidencePreservation(VerifyControlledAuthorization verifier)
{
    public (EvidencePreservationSpecification? Specification, EvidencePreservationAssessment Assessment) Prepare(
        ExecutableSequenceGeneration original, VulnerabilityFinding finding, FixtureReadCapture capture)
    {
        if (finding.Id == Guid.Empty || finding.ExecutionId == Guid.Empty || finding.Verdict != FindingVerdict.ConfirmedViolation ||
            original.Sequence is not { } sequence || original.DependencyGraph is not { } graph)
            return (null, Result(EvidencePreservationStatus.Inconclusive, EvidencePreservationCriterion.Finding,
                "A confirmed finding and its validated original sequence are required."));

        var correlation = verifier.FromCapture(original, capture);
        if (!CompareFindingCaptures.Complete(correlation.Verification))
            return (null, Result(EvidencePreservationStatus.IncompleteEvidence, EvidencePreservationCriterion.SemanticEvidence,
                "The original capture lacks complete correlated semantic evidence.", reference: capture.CaseId));

        var evidence = correlation.Verification!;
        if (evidence.ExecutionId != finding.ExecutionId || evidence.ExpectedAllowed || evidence.Verdict != finding.Verdict)
            return (null, Result(EvidencePreservationStatus.Inconclusive, EvidencePreservationCriterion.Finding,
                "The original observation does not substantiate the referenced finding."));

        var baselines = original.Steps.Where(step => step.OpenApiOperation?.Case.OperationKey == evidence.OperationKey &&
            step.Actor == evidence.Owner && step.ExpectedAllowed).Select(step => step.StepId).ToHashSet(StringComparer.Ordinal);
        var required = new HashSet<SequenceNode>();
        foreach (var step in sequence.Steps.Where(step => baselines.Contains(step.Id) && step.Resource == evidence.LogicalResource))
        {
            var node = new SequenceNode(SequenceNodeKind.Step, step.Id);
            required.Add(node);
            required.UnionWith(graph.TransitiveDependencies(node));
        }
        if (required.Count == 0)
            return (null, Result(EvidencePreservationStatus.Inconclusive, EvidencePreservationCriterion.Operation,
                "The sequence has no matching owner baseline for the captured operation.", reference: capture.CaseId));

        var stepIds = sequence.Steps.Where(step => required.Contains(new(SequenceNodeKind.Step, step.Id))).Select(step => step.Id);
        var resources = required.Where(node => node.Kind == SequenceNodeKind.Create).Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var dependencies = graph.Dependencies.Where(edge => required.Contains(edge.Dependent) ||
            (edge.Kind == SequenceDependencyKind.Evidence && required.Contains(edge.Predecessor)) ||
            (edge.Kind == SequenceDependencyKind.Cleanup && resources.Contains(edge.Dependent.Id) &&
                (edge.Predecessor.Kind is SequenceNodeKind.Create or SequenceNodeKind.Cleanup
                    ? resources.Contains(edge.Predecessor.Id)
                    : required.Contains(new(SequenceNodeKind.Step, edge.Predecessor.Id)))));
        // Retain verified semantic details and identity references only.
        return (new(finding.Id, finding.ExecutionId, original, evidence with { Observation = null }, [.. stepIds], [.. dependencies]),
            new(EvidencePreservationStatus.Preserved, []));
    }

    public EvidencePreservationAssessment Execute(EvidencePreservationSpecification specification, Guid findingId,
        MultiIdentityReadSequence candidate, FixtureReadCapture? capture = null)
    {
        if (findingId != specification.FindingId)
            return Result(EvidencePreservationStatus.InvalidCandidate, EvidencePreservationCriterion.Finding,
                "The candidate must reference the original finding.");

        var structural = CheckStructure(specification, candidate);
        if (structural.Status != EvidencePreservationStatus.Preserved)
            return structural;

        var original = specification.Evidence;
        if (capture is null)
            return Result(EvidencePreservationStatus.IncompleteEvidence, EvidencePreservationCriterion.SemanticEvidence,
                "A scoped observation with semantic details is required. Policy decisions and redacted metadata are insufficient.",
                original.LogicalResource, original.OccurrenceId);

        var observed = verifier.FromCapture(specification.Original, capture).Verification;
        if (!CompareFindingCaptures.Complete(observed))
            return Result(EvidencePreservationStatus.IncompleteEvidence, EvidencePreservationCriterion.SemanticEvidence,
                "The supplied capture lacks complete correlated semantic evidence.", original.LogicalResource, original.OccurrenceId);

        if (observed!.CaseId != original.CaseId || observed.Operation != original.Operation ||
            observed.OperationKey != original.OperationKey)
            return Result(EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.Operation,
                "The observation refers to a different OpenAPI case.", original.LogicalResource, original.OccurrenceId);

        if (observed.LogicalResource != original.LogicalResource)
            return Result(EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.Resource,
                "The observation refers to a different logical resource.", original.LogicalResource, original.OccurrenceId);

        if (observed.Actor != original.Actor || observed.Owner != original.Owner || observed.Context != original.Context ||
            observed.Rule != original.Rule || observed.ExpectedAllowed != original.ExpectedAllowed)
            return Result(EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.Authorization,
                "The scoped authorization context differs.", original.LogicalResource, original.OccurrenceId);

        if (observed.Source != original.Source ||
            (observed.ExecutionId == original.ExecutionId && observed.ResourceId != original.ResourceId))
            return Result(EvidencePreservationStatus.Inconclusive, EvidencePreservationCriterion.SemanticEvidence,
                "Observation provenance does not establish the required resource correlation.", original.LogicalResource, original.OccurrenceId);

        return CompareFindingCaptures.SemanticallyMatches(original, observed)
            ? new(EvidencePreservationStatus.Preserved, [])
            : Result(EvidencePreservationStatus.NotPreserved, EvidencePreservationCriterion.SemanticEvidence,
                "The semantic evidence or verdict differs.", original.LogicalResource, original.OccurrenceId);
    }

    public EvidencePreservationAssessment ReviewRedacted(EvidencePreservationSpecification specification, Guid findingId,
        MultiIdentityReadSequence candidate, RedactedCapturePayload capture)
    {
        var assessment = Execute(specification, findingId, candidate);
        if (assessment.Status != EvidencePreservationStatus.IncompleteEvidence)
            return assessment;

        return Result(EvidencePreservationStatus.IncompleteEvidence, EvidencePreservationCriterion.SemanticEvidence,
            "Redacted capture metadata cannot supply the original semantic field comparison.",
            specification.Evidence.LogicalResource, capture.CaseId);
    }

    private static EvidencePreservationAssessment CheckStructure(EvidencePreservationSpecification specification,
        MultiIdentityReadSequence candidate)
    {
        var original = specification.Original;
        var definition = original.Sequence!;
        var graph = original.DependencyGraph!;
        if (candidate is null || candidate.Steps.IsDefault || candidate.Resources.IsDefault || candidate.Relationships.IsDefault ||
            candidate.Steps.Any(step => step is null || string.IsNullOrWhiteSpace(step.Id) || step.DependsOn.IsDefault) ||
            candidate.Resources.Any(resource => resource is null || string.IsNullOrWhiteSpace(resource.Id)) ||
            candidate.Relationships.Any(edge => edge is null) ||
            candidate.Steps.Select(step => step.Id).Distinct(StringComparer.Ordinal).Count() != candidate.Steps.Length ||
            candidate.Resources.Select(resource => resource.Id).Distinct(StringComparer.Ordinal).Count() != candidate.Resources.Length)
            return Result(EvidencePreservationStatus.InvalidCandidate, EvidencePreservationCriterion.Step, "Malformed candidate sequence.");

        var diagnostics = ImmutableArray.CreateBuilder<EvidencePreservationDiagnostic>();
        var steps = candidate.Steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
        var resources = candidate.Resources.ToDictionary(resource => resource.Id, StringComparer.Ordinal);
        var originalSteps = definition.Steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
        foreach (var id in specification.RequiredStepIds)
        {
            if (!steps.ContainsKey(id))
                diagnostics.Add(new(EvidencePreservationCriterion.Step, "Required step is absent.", id, originalSteps[id].Resource));
        }
        foreach (var step in candidate.Steps)
        {
            if (!originalSteps.TryGetValue(step.Id, out var prior))
            {
                diagnostics.Add(new(EvidencePreservationCriterion.Step, "Step is absent from the original sequence.", step.Id, step.Resource));
                continue;
            }
            if (step.Actor != prior.Actor || step.Mode != prior.Mode)
                diagnostics.Add(new(EvidencePreservationCriterion.Authorization, "Step actor or authorization mode differs.", step.Id, step.Resource));
            if (step.OperationKey != prior.OperationKey || step.Operation != prior.Operation)
                diagnostics.Add(new(EvidencePreservationCriterion.Operation, "Required operation differs.", step.Id, step.Resource));
            if (step.Resource != prior.Resource || step.IntendedValue != prior.IntendedValue)
                diagnostics.Add(new(EvidencePreservationCriterion.Resource, "Step target or intended state differs.", step.Id, step.Resource));

            foreach (var dependency in graph.Dependencies.Where(edge => edge.Dependent == new SequenceNode(SequenceNodeKind.Step, step.Id) &&
                edge.Predecessor.Kind == SequenceNodeKind.Step))
            {
                if (!step.DependsOn.Contains(dependency.Predecessor.Id))
                    diagnostics.Add(new(EvidencePreservationCriterion.Dependency, "Declared prerequisite is absent.", step.Id, step.Resource,
                        Dependency: dependency));
            }
        }

        var originalResources = definition.Resources.ToDictionary(resource => resource.Id, StringComparer.Ordinal);
        foreach (var resource in candidate.Resources)
        {
            if (!originalResources.TryGetValue(resource.Id, out var prior) || resource != prior)
                diagnostics.Add(new(EvidencePreservationCriterion.Resource, "Resource definition or ownership differs.", LogicalResourceId: resource.Id));
        }

        foreach (var relationship in definition.Relationships.Where(edge => resources.ContainsKey(edge.Source)))
        {
            if (candidate.Relationships.Contains(relationship))
                continue;
            var cleanup = graph.Dependencies.Single(edge => edge.Predecessor == new SequenceNode(SequenceNodeKind.Cleanup, relationship.Source) &&
                edge.Dependent == new SequenceNode(SequenceNodeKind.Cleanup, relationship.Target));
            diagnostics.Add(new(EvidencePreservationCriterion.Cleanup, "Required resource and reverse cleanup relationship is absent.",
                LogicalResourceId: relationship.Source, Dependency: cleanup));
        }

        foreach (var edge in specification.RequiredCleanup.Where(edge => !resources.ContainsKey(edge.Dependent.Id)))
            diagnostics.Add(new(EvidencePreservationCriterion.Cleanup, "Required cleanup resource is absent.",
                LogicalResourceId: edge.Dependent.Id, Dependency: edge));

        if (diagnostics.Count != 0)
            return new(EvidencePreservationStatus.NotPreserved, diagnostics.ToImmutable());

        var positions = candidate.Resources.Select((resource, index) => (resource.Id, index))
            .ToDictionary(entry => entry.Id, entry => entry.index, StringComparer.Ordinal);
        foreach (var relationship in candidate.Relationships)
        {
            if (relationship.Source is { } source && relationship.Target is { } target &&
                positions.TryGetValue(source, out var sourceIndex) && positions.TryGetValue(target, out var targetIndex) &&
                sourceIndex <= targetIndex)
                return Result(EvidencePreservationStatus.InvalidCandidate, EvidencePreservationCriterion.Cleanup,
                    "Resource prerequisites must precede their dependents to preserve reverse cleanup order.", source);
        }

        if (!RunMultiIdentityReadSequence.TryPlan(candidate, original.Workflow!, original.Discovery, original.Model!,
            supportsMutations: true, out var plan, out var error))
            return Result(EvidencePreservationStatus.InvalidCandidate, EvidencePreservationCriterion.Dependency,
                error ?? "The candidate violates resource, cleanup order or executable profile constraints.");

        var edges = plan.DependencyGraph.Dependencies.ToHashSet();
        foreach (var edge in specification.RequiredDependencies.Where(edge => !edges.Contains(edge)))
            diagnostics.Add(new(edge.Kind == SequenceDependencyKind.Cleanup ? EvidencePreservationCriterion.Cleanup : EvidencePreservationCriterion.Dependency,
                "Required graph dependency is absent.", edge.Dependent.Kind == SequenceNodeKind.Step ? edge.Dependent.Id : null,
                edge.LogicalResourceId, Dependency: edge));

        return diagnostics.Count == 0 ? new(EvidencePreservationStatus.Preserved, [])
            : new(EvidencePreservationStatus.NotPreserved, diagnostics.ToImmutable());
    }

    private static EvidencePreservationAssessment Result(EvidencePreservationStatus status, EvidencePreservationCriterion criterion,
        string message, string? resource = null, string? reference = null) =>
        new(status, [new(criterion, message, LogicalResourceId: resource, EvidenceReference: reference)]);
}
