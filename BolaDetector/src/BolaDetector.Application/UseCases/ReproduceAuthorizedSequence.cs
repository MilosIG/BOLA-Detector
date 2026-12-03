using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum ReproductionOutcome { ReproducedAuthorizedBehavior, DifferentBehavior, Incomplete, Unsupported, InvalidInput, ExecutionFailed }
public sealed record ReproductionResourceRequirement(string LogicalResource, RelatedResourceType Type, ReadSequenceActor Owner);
public sealed record ReproductionStepRequirement(string LogicalId, int Order, IdentityReadStep Step, ReadSequenceActor Actor,
    bool ExpectedAllowed, AccessRule Rule, LifecycleReadOperation? OpenApiOperation, TraceEvidenceStatus RequiredEvidence);

public sealed class AuthorizedReproductionDefinition
{
    internal AuthorizedReproductionDefinition(RuntimeFindingTrace original, string assessmentId, MultiIdentityReadSequence sequence,
        ValidatedDetectionConfiguration model, ImmutableArray<LifecycleResourceBinding> bindings)
    {
        Original = original;
        AssessmentId = assessmentId;
        Sequence = sequence;
        Model = model;
        OriginalBindings = bindings;
        Resources = [.. sequence.Resources.Select(resource =>
        {
            var identity = model.Identities.Single(item => item.Name == resource.Owner);
            return new ReproductionResourceRequirement(resource.Id, resource.Type,
                new(identity.Name, identity.Identity.Id, identity.Identity.OrganizationId));
        })];
        RequiredSteps = [.. original.Steps.Select(step => new ReproductionStepRequirement(step.LogicalId, step.Order, step.Step,
            step.Actor!, step.ExpectedAllowed!.Value, (step.Evidence?.Rule ?? step.OpenApiOperation!.Case.Rule),
            step.OpenApiOperation, step.EvidenceStatus))];
    }

    internal RuntimeFindingTrace Original { get; }
    internal MultiIdentityReadSequence Sequence { get; }
    internal ValidatedDetectionConfiguration Model { get; }
    internal ImmutableArray<LifecycleResourceBinding> OriginalBindings { get; }
    public Guid OriginalExecutionId => Original.ExecutionId!.Value;
    public string SequenceId => Original.SequenceId;
    public string AssessmentId { get; }
    public ImmutableArray<ReproductionResourceRequirement> Resources { get; }
    public ImmutableArray<ResourceRelationship> Relationships => Sequence.Relationships;
    public ImmutableArray<ReproductionStepRequirement> RequiredSteps { get; }
    public bool RequiresFreshResources => true;
    public bool RequiresVerifiedCleanup => true;
    public string Limitation => "Only prepared local owner behavior is eligible for fresh execution.";
}

public sealed record ReproductionPreparation(AuthorizedReproductionDefinition? Definition, ReproductionOutcome? Rejection,
    ImmutableArray<TraceDiagnostic> Diagnostics);

public sealed record AuthorizedReproductionResult(ReproductionOutcome Outcome, RuntimeFindingTrace? Original, RuntimeFindingTrace? Fresh,
    LifecycleReadHistory? Cleanup, ImmutableArray<TraceDiagnostic> Diagnostics)
{
    public OpenApiWorkflowResult? Workflow { get; init; }
    public string Scope => "Fresh execution of supported authorized operations. Policy-only expectations stay logical.";
}

public sealed class ReproduceAuthorizedSequence(RunMultiIdentityReadSequence runner, TraceFindingEvidence trace)
{
    public ReproductionPreparation Prepare(string sequenceId, string assessmentId, MultiIdentityReadResult original)
    {
        if (string.IsNullOrWhiteSpace(sequenceId) || string.IsNullOrWhiteSpace(assessmentId) || original is null)
            return Reject(ReproductionOutcome.InvalidInput, "FR_REFERENCE", "Sequence and original assessment references are required.");

        var report = trace.FromRuntime(sequenceId, original);
        var targets = report.Steps.Where(step => step.Step.Id == assessmentId).ToArray();
        if (targets is not [{ } target])
            return Reject(ReproductionOutcome.InvalidInput, "FR_REFERENCE", "The assessment reference does not identify one original step.");
        if (target.Step.Mode == IdentityReadMode.PolicyOnly || target.IsFinding ||
            report.Steps.Any(step => step.IsFinding || (step.Step.Mode != IdentityReadMode.PolicyOnly && step.ExpectedAllowed == false)))
            return Reject(ReproductionOutcome.Unsupported, "FR_PROFILE", "Only authorized runtime assessments qualify for fresh execution.");

        if (original.ExecutedDefinition is not { } sequence || original.ExecutionModel is not { } model)
            return Reject(ReproductionOutcome.Unsupported, "FR_DEFINITION", "A retained live definition and its validation context are required.");
        if (report.Diagnostics.Any(item => item.Code is "FT_ORDER" or "FT_BINDINGS" or "FT_ACTOR" or "FT_PARENT"))
            return new(null, ReproductionOutcome.InvalidInput, report.Diagnostics);
        if (report.Outcome != OpenApiLifecycleReadOutcome.Verified || !report.Complete)
            return new(null, ReproductionOutcome.Incomplete,
                [.. report.Diagnostics, new("FR_INCOMPLETE", null, "Original evidence and cleanup must be verified.")]);
        if (sequence.Steps.Length != report.Steps.Length || sequence.Resources.Length != original.Bindings.Length ||
            !sequence.Relationships.SequenceEqual(report.Relationships) ||
            sequence.Resources.Any(resource => original.Bindings.Count(binding => binding.LogicalResourceId == resource.Id &&
                binding.Identity.Type == resource.Type && binding.Owner == resource.Owner) != 1) ||
            sequence.Steps.Where((step, index) => !SameDefinition(step, report.Steps[index].Step)).Any())
            return Reject(ReproductionOutcome.InvalidInput, "FR_DEFINITION", "The retained definition is inconsistent with the trace.");

        return new(new(report, assessmentId, sequence, model, original.Bindings), null, []);
    }

    public async Task<AuthorizedReproductionResult> ExecuteAsync(string specificationPath, string mappingPath,
        AuthorizedReproductionDefinition? definition, CancellationToken cancellationToken = default)
    {
        if (definition is null)
            return new(ReproductionOutcome.InvalidInput, null, null, null, [new("FR_DEFINITION", null, "A prepared definition is required.")]);

        var result = await runner.ExecuteAsync(specificationPath, mappingPath, definition.Sequence,
            (report, discovery, model) => ContextMatches(definition, report, discovery, model), cancellationToken);
        if (result.Outcome == OpenApiLifecycleReadOutcome.Invalid)
            return Finish(ReproductionOutcome.InvalidInput, null, MapDiagnostics(result));
        if (result.Outcome == OpenApiLifecycleReadOutcome.Cancelled || result.Lifecycle is null || result.Lifecycle.Failure is not null)
            return Finish(ReproductionOutcome.ExecutionFailed, result.Steps.Any(step => step.RuntimeEvidence is not null)
                ? trace.FromRuntime(definition.SequenceId, result) : null, MapDiagnostics(result));

        var fresh = trace.FromRuntime(definition.SequenceId, result);
        if (fresh.ExecutionId == definition.OriginalExecutionId ||
            result.Bindings.Any(current => definition.OriginalBindings.Any(original => original.Identity.Id == current.Identity.Id)))
            return Finish(ReproductionOutcome.ExecutionFailed, fresh,
                [new("FR_FRESHNESS", null, "The execution and each generated resource must be fresh.")]);

        var differences = Compare(definition.Original, fresh);
        if (!result.Lifecycle.HasUnresolvedCleanup && definition.Original.Steps.Zip(fresh.Steps).Any(pair =>
            pair.First.LogicalId == pair.Second.LogicalId && pair.First.EvidenceStatus == TraceEvidenceStatus.Complete &&
            pair.Second.EvidenceStatus == TraceEvidenceStatus.Complete && !Equivalent(pair.First.Evidence, pair.Second.Evidence)))
            return Finish(ReproductionOutcome.DifferentBehavior, fresh, [.. fresh.Diagnostics, .. differences]);
        if (!fresh.Complete)
            return Finish(ReproductionOutcome.Incomplete, fresh,
                [.. fresh.Diagnostics, .. differences, new("FR_INCOMPLETE", null, "Fresh evidence or cleanup is incomplete.")]);
        if (!differences.IsEmpty)
            return Finish(ReproductionOutcome.DifferentBehavior, fresh, differences);
        return Finish(result.Outcome == OpenApiLifecycleReadOutcome.Verified
            ? ReproductionOutcome.ReproducedAuthorizedBehavior : ReproductionOutcome.Incomplete, fresh, MapDiagnostics(result));

        AuthorizedReproductionResult Finish(ReproductionOutcome outcome, RuntimeFindingTrace? freshTrace,
            ImmutableArray<TraceDiagnostic> diagnostics) =>
            new(outcome, definition.Original, freshTrace, result.Lifecycle, diagnostics) { Workflow = result.Workflow };
    }

    public static ImmutableArray<TraceDiagnostic> Compare(RuntimeFindingTrace original, RuntimeFindingTrace fresh)
    {
        var differences = ImmutableArray.CreateBuilder<TraceDiagnostic>();
        if (original.Steps.IsDefault || fresh.Steps.IsDefault || original.Relationships.IsDefault || fresh.Relationships.IsDefault)
            return [new("FR_SEQUENCE", null, "The logical steps or relationships are unavailable.")];
        if (original.SequenceId != fresh.SequenceId || original.Steps.Length != fresh.Steps.Length ||
            !original.Relationships.SequenceEqual(fresh.Relationships))
            differences.Add(new("FR_SEQUENCE", null, "The logical execution or resource graph differs."));

        foreach (var (before, after) in original.Steps.Zip(fresh.Steps))
        {
            if (before.LogicalId != after.LogicalId || before.Order != after.Order || !SameDefinition(before.Step, after.Step) ||
                before.Actor != after.Actor || before.Owner != after.Owner || before.ParentLogicalResource != after.ParentLogicalResource ||
                before.Resource?.Identity.Type != after.Resource?.Identity.Type ||
                before.Resource?.Organization != after.Resource?.Organization ||
                before.ExpectedAllowed != after.ExpectedAllowed || before.OpenApiOperation?.Operation != after.OpenApiOperation?.Operation ||
                before.OpenApiOperation?.DeclaredPath != after.OpenApiOperation?.DeclaredPath ||
                before.OpenApiOperation?.Case.Context != after.OpenApiOperation?.Case.Context ||
                before.OpenApiOperation?.Case.Rule != after.OpenApiOperation?.Case.Rule)
                differences.Add(new("FR_CONTEXT", before.Step.Id, "The logical operation, actor, ownership or authorization context differs."));
            if (before.EvidenceStatus != after.EvidenceStatus || before.Verdict != after.Verdict || !Equivalent(before.Evidence, after.Evidence))
                differences.Add(new("FR_EVIDENCE", before.Step.Id, "The source, completeness or semantic comparison differs."));
            if (before.Cleanup != after.Cleanup)
                differences.Add(new("FR_CLEANUP", before.Step.Id, "The resource cleanup outcome differs."));
        }

        return differences.ToImmutable();
    }

    private static bool Equivalent(RuntimeSequenceEvidence? original, RuntimeSequenceEvidence? fresh)
    {
        if (original is null || fresh is null)
            return original is null && fresh is null;
        var a = original.Assessment;
        var b = fresh.Assessment;
        if (original.Rule != fresh.Rule || original.OperationProvenance != fresh.OperationProvenance ||
            a.Operation != b.Operation || a.Source != b.Source || a.EvidenceIssue != b.EvidenceIssue)
            return false;

        return a.Operation switch
        {
            AssessmentOperation.Read => a.Read?.ReadEvidence is { } before && b.Read?.ReadEvidence is { } after &&
                before.Baseline == after.Baseline && before.Actual == after.Actual &&
                before.ComparisonCompleteness == after.ComparisonCompleteness && before.Fields.SequenceEqual(after.Fields),
            AssessmentOperation.Write => a.Write is { } write && b.Write is { } newWrite &&
                write.StateEvidence == newWrite.StateEvidence && write.BeforeAvailable == newWrite.BeforeAvailable &&
                write.AfterAvailable == newWrite.AfterAvailable && write.ProtectedField == newWrite.ProtectedField,
            AssessmentOperation.Delete => a.Delete is { } delete && b.Delete is { } newDelete &&
                delete.StateEvidence == newDelete.StateEvidence && delete.ResultingState == newDelete.ResultingState &&
                delete.BaselineVerified == newDelete.BaselineVerified && delete.AfterAvailable == newDelete.AfterAvailable,
            _ => false
        };
    }

    private static bool ContextMatches(AuthorizedReproductionDefinition definition, OpenApiWorkflowResult report,
        OpenApiDiscoveryResult? discovery, ValidatedDetectionConfiguration model)
    {
        var names = definition.Sequence.Resources.Select(resource => resource.Owner)
            .Concat(definition.Sequence.Steps.Select(step => step.Actor)).ToHashSet(StringComparer.Ordinal);
        if (!definition.Model.ProtectedProperties.SequenceEqual(model.ProtectedProperties) ||
            !definition.Model.Identities.Where(identity => names.Contains(identity.Name)).ToHashSet()
                .SetEquals(model.Identities.Where(identity => names.Contains(identity.Name))))
            return false;

        return definition.RequiredSteps.Where(step => step.OpenApiOperation is not null).All(step =>
            LocalOpenApiDocumentReadProfile.Select(report, discovery, model, step.Step.OperationKey) is { } selected &&
            selected.Operation == step.OpenApiOperation!.Operation && selected.DeclaredPath == step.OpenApiOperation.DeclaredPath &&
            selected.Identifier == step.OpenApiOperation.Identifier &&
            report.Plan!.Cases.Any(item => item.OperationKey == step.Step.OperationKey && item.Rule == step.OpenApiOperation.Case.Rule &&
                item.Context == step.OpenApiOperation.Case.Context && item.ExpectedAllowed == step.ExpectedAllowed));
    }

    private static bool SameDefinition(IdentityReadStep a, IdentityReadStep b) =>
        a.Id == b.Id && a.Resource == b.Resource && a.Actor == b.Actor && a.OperationKey == b.OperationKey &&
        a.Operation == b.Operation && a.Mode == b.Mode && !a.DependsOn.IsDefault && !b.DependsOn.IsDefault &&
        a.DependsOn.SequenceEqual(b.DependsOn);

    private static ReproductionPreparation Reject(ReproductionOutcome outcome, string code, string message) =>
        new(null, outcome, [new(code, null, message)]);

    private static ImmutableArray<TraceDiagnostic> MapDiagnostics(MultiIdentityReadResult result) =>
        [.. result.Diagnostics.Select(item => new TraceDiagnostic(item.Code, null, item.Message))];
}
