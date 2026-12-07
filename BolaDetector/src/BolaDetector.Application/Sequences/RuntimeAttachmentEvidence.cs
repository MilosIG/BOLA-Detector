using BolaDetector.Domain;

namespace BolaDetector.Application;

internal static class RuntimeAttachmentEvidence
{
    internal const string WriteKey = "controlled:attachment-write";
    internal const string DeleteKey = "controlled:attachment-delete";

    internal static AccessRule RuleFor(AssessmentOperation operation) =>
        new("attachment", operation == AssessmentOperation.Write ? "write" : "delete", true, true);

    public static bool Supports(IdentityReadStep step, RelatedResourceType type) =>
        type == RelatedResourceType.Attachment && step.Mode == IdentityReadMode.OwnerMutation &&
        (step.Operation switch
        {
            AssessmentOperation.Write => step.OperationKey == WriteKey && step.IntendedValue.HasValue,
            AssessmentOperation.Delete => step.OperationKey == DeleteKey && !step.IntendedValue.HasValue,
            _ => false
        });

    public static async Task<IdentityReadStepResult> ExecuteAsync(IdentityReadStepResult pending, int? intendedValue,
        LifecycleResourceBinding provenance, ConfiguredIdentity owner, ConfiguredIdentity actor, IAuthorizationOracle oracle,
        Func<LiveAttachmentMutation, Task<LiveMutationWindow>> mutate, RunUnifiedDetectionAnalysis analysis)
    {
        var write = pending.Step.Operation == AssessmentOperation.Write;
        var operation = write ? RelatedResourceOperation.Update : RelatedResourceOperation.Delete;
        var rule = RuleFor(pending.Step.Operation);
        var resource = new TestResource(provenance.Identity.Id.ToString("N"), owner.Identity.Id, owner.Identity.OrganizationId, rule.ResourceType);
        var allowed = oracle.IsAllowed(actor.Identity, resource, rule);
        var step = pending with { ExpectedAllowed = allowed };
        if (!allowed || owner != actor)
            return Failed(step, "OwnerMutationNotPermitted");

        var window = await mutate(new(provenance, operation, intendedValue));
        if (window.OperationOrder is not { } order)
            return Failed(step, window.Diagnostic ?? "MutationNotExecuted");
        if (!Matches(window.Lifecycle, provenance, order, operation, out var acknowledged))
            return Failed(step, "MutationWindowMismatch");

        // The trusted attached-resource session runs one operation at a time on a fresh,
        // verified private fixture ID. An unacknowledged mutation leaves attribution uncertain.
        DetectionAssessmentInput input = write
            ? new LifecycleWriteAssessmentInput(step.Step.Id, window.Lifecycle, provenance.LogicalResourceId,
                order, owner, provenance.Organization, rule, intendedValue!.Value, LifecycleObservationOrigin.Http, acknowledged)
            : new LifecycleDeleteAssessmentInput(step.Step.Id, window.Lifecycle, provenance.LogicalResourceId,
                order, owner, provenance.Organization, rule, LifecycleObservationOrigin.Http, acknowledged);
        var assessment = analysis.EvaluateLiveMutation(input);
        var verified = assessment.ExpectedAllowed == true && assessment.Finding.Verdict == FindingVerdict.NoViolationObserved &&
            assessment.EvidenceIssue == WriteEvidenceIssue.None;
        return step with
        {
            Outcome = verified ? IdentityReadOutcome.Verified : IdentityReadOutcome.Failed,
            Verdict = assessment.Finding.Verdict,
            RuntimeEvidence = new(provenance, rule, pending.Step.OperationKey, assessment, new(order - 1, order, order + 1))
            {
                MutationObservations = new(window.Lifecycle.History[order - 2], window.Lifecycle.History[order - 1],
                    window.Lifecycle.History[order])
            },
            Diagnostic = verified ? null : window.Diagnostic ?? "MutationEvidenceIncomplete"
        };
    }

    private static IdentityReadStepResult Failed(IdentityReadStepResult step, string diagnostic) =>
        step with { Outcome = IdentityReadOutcome.Failed, Diagnostic = diagnostic };

    private static bool Matches(RelatedResourceResult lifecycle, LifecycleResourceBinding binding, int order,
        RelatedResourceOperation operation, out bool acknowledged)
    {
        acknowledged = false;
        if (lifecycle.ExecutionId != binding.ExecutionId || lifecycle.Owner != binding.Owner ||
            lifecycle.Organization != binding.Organization || order <= binding.ObservationOrder + 1 ||
            lifecycle.History.IsDefault || lifecycle.Resources.IsDefault || lifecycle.Relationships.IsDefault ||
            order >= lifecycle.History.Length)
            return false;

        var tracked = lifecycle.Resources.Where(item => item.Definition.Id == binding.LogicalResourceId).ToArray();
        var parentEdge = lifecycle.Relationships.Where(edge => edge.Source == binding.LogicalResourceId &&
            edge.Kind == ResourceRelationshipKind.ParentChild).ToArray();
        if (tracked is not [{ } resource] || resource.Identity != binding.Identity || resource.CreationKey != binding.CreationKey ||
            parentEdge is not [{ } relationship] ||
            lifecycle.Resources.Count(item => item.Definition.Id == relationship.Target && item.Identity == binding.Parent) != 1)
            return false;

        var afterOperation = operation == RelatedResourceOperation.Delete
            ? RelatedResourceOperation.VerifyAbsent : RelatedResourceOperation.Observe;
        var mutation = lifecycle.History[order - 1];
        if (lifecycle.History[order - 2] is not { } before ||
            before.Order != order - 1 || before.Resource != binding.LogicalResourceId || before.Operation != nameof(RelatedResourceOperation.Observe) ||
            mutation.Order != order || mutation.Resource != binding.LogicalResourceId || mutation.Operation != operation.ToString() ||
            lifecycle.History[order] is not { } after ||
            after.Order != order + 1 || after.Resource != binding.LogicalResourceId || after.Operation != afterOperation.ToString())
            return false;

        acknowledged = mutation.Outcome == "Acknowledged";
        return true;
    }
}
