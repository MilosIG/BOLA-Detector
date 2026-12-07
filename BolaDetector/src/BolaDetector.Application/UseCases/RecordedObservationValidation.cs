using BolaDetector.Domain;

namespace BolaDetector.Application;

internal static class RecordedObservationValidation
{
    internal static RecordedWriteEvidence ForClassification(RecordedWriteEvidence evidence, WriteEvidenceIssue issue) =>
        issue == WriteEvidenceIssue.None ? evidence : RecordedWriteEvidence.Unavailable;

    internal static RecordedDeleteEvidence ForClassification(RecordedDeleteEvidence evidence, WriteEvidenceIssue issue) =>
        issue == WriteEvidenceIssue.None ? evidence : RecordedDeleteEvidence.Unavailable;

    internal static WriteEvidenceIssue Window(WriteObservationScope scope, int operationOrder,
        (WriteObservationScope Scope, int Order)? before, (WriteObservationScope Scope, int Order)? after)
    {
        if ((before is { } suppliedBefore && suppliedBefore.Scope != scope) ||
            (after is { } suppliedAfter && suppliedAfter.Scope != scope))
            return WriteEvidenceIssue.ContextMismatch;
        if (before is not { } initial || after is not { } final)
            return WriteEvidenceIssue.MissingObservation;
        return Ordered(initial.Order, operationOrder, final.Order);
    }

    internal static WriteEvidenceIssue Ordered(int before, int operation, int after) =>
        before <= 0 || before >= operation || operation >= after
            ? WriteEvidenceIssue.ObservationOrder : WriteEvidenceIssue.None;

    internal static bool? ExpectedAuthorization(IAuthorizationOracle oracle, TestIdentity actor, TestResource resource,
        AccessRule? rule, string action) =>
        rule is not null && rule.Action == action && rule.ResourceType == resource.ResourceType &&
        !string.IsNullOrWhiteSpace(resource.ResourceType) &&
        resource.OwnerId != Guid.Empty && resource.OrganizationId != Guid.Empty &&
        actor.Id != Guid.Empty && actor.OrganizationId != Guid.Empty
            ? oracle.IsAllowed(actor, resource, rule) : null;

    internal static WriteEvidenceIssue Finish(WriteObservationScope scope, bool? allowed,
        WriteEvidenceIssue issue, bool usable, bool isolated)
    {
        if (!allowed.HasValue || scope.ExecutionId == Guid.Empty || string.IsNullOrWhiteSpace(scope.LogicalResource) ||
            string.IsNullOrWhiteSpace(scope.Resource.Id))
            return WriteEvidenceIssue.ContextMismatch;
        if (issue != WriteEvidenceIssue.None)
            return issue;
        return !usable ? WriteEvidenceIssue.UnusableState
            : !isolated ? WriteEvidenceIssue.AttributionUncertain : WriteEvidenceIssue.None;
    }

    internal static bool MatchesLifecycleScope(RelatedResourceSnapshot snapshot, ResourceIdentity identity, ResourceIdentity? parent,
        RelatedResourceResult lifecycle) =>
        snapshot.ExpectedIdentity == identity && snapshot.ExpectedParent == parent &&
        snapshot.Comparison is not (ResourceComparison.IdentityMismatch or ResourceComparison.RelationshipMismatch) &&
        (snapshot.Observation.State is not { } state ||
            (state.Identity == identity && state.Parent == parent && state.Owner == lifecycle.Owner &&
             state.Organization == lifecycle.Organization));
}
