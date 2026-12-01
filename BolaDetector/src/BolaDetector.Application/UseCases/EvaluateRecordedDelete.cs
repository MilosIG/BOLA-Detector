using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class EvaluateRecordedDelete(IAuthorizationOracle authorization)
{
    public RecordedDeleteAssessment FromObservations(RecordedDeleteOperation operation, ScopedDeleteObservation? before,
        ScopedDeleteObservation? after, bool synthetic = false) =>
        Assess(operation, before, after, synthetic ? DeleteEvidenceSource.Synthetic : DeleteEvidenceSource.Recorded,
            null, WriteEvidenceIssue.None);

    public RecordedDeleteAssessment FromLifecycle(RelatedResourceResult lifecycle, string logicalResource, int deleteOrder,
        ConfiguredIdentity owner, string expectedOrganization, AccessRule? rule, DeleteEvidenceSource source, bool isolated)
    {
        if (source is not (DeleteEvidenceSource.AuthorizedHttpLifecycle or DeleteEvidenceSource.AuthorizedInMemoryLifecycle))
            throw new ArgumentOutOfRangeException(nameof(source));

        var tracked = lifecycle.Resources.SingleOrDefault(item => item.Definition.Id == logicalResource)
            ?? throw new ArgumentException("The logical resource is not part of the execution.", nameof(logicalResource));
        var edge = lifecycle.Relationships.SingleOrDefault(item =>
            item.Kind == ResourceRelationshipKind.ParentChild && item.Source == logicalResource);
        var parent = edge is null ? null : lifecycle.Resources.SingleOrDefault(item => item.Definition.Id == edge.Target)?.Identity;
        var identity = tracked.Identity;
        var resource = new TestResource(identity?.Id.ToString("N") ?? "", owner.Identity.Id, owner.Identity.OrganizationId,
            tracked.Definition.Type.ToString().ToLowerInvariant());
        var scope = new WriteObservationScope(lifecycle.ExecutionId, logicalResource, resource, parent?.Id.ToString("N"));

        var events = lifecycle.History.Where(item => item.Resource == logicalResource).ToArray();
        var index = Array.FindIndex(events, item => item.Order == deleteOrder &&
            item.Operation == nameof(RelatedResourceOperation.Delete));
        var before = index > 0 ? FindObservation(tracked, events[index - 1], RelatedResourceOperation.Observe) : null;
        var after = index >= 0 && index + 1 < events.Length
            ? FindObservation(tracked, events[index + 1], RelatedResourceOperation.VerifyAbsent) : null;

        var issue = index < 0 ? WriteEvidenceIssue.ObservationOrder : WriteEvidenceIssue.None;
        if (identity is null || identity.Type != tracked.Definition.Type ||
            lifecycle.Owner != owner.Name || lifecycle.Organization != expectedOrganization ||
            (tracked.Definition.Type == RelatedResourceType.Attachment && parent?.Type != RelatedResourceType.Document) ||
            (before is not null && !RecordedObservationValidation.MatchesLifecycleScope(before, identity, parent, lifecycle)) ||
            (after is not null && !RecordedObservationValidation.MatchesLifecycleScope(after, identity, parent, lifecycle)))
            issue = WriteEvidenceIssue.ContextMismatch;

        if (edge is not null && before is not null && after is not null &&
            lifecycle.History.Any(item => item.Resource == edge.Target && item.Order > before.Order && item.Order < after.Order &&
                item.Operation is nameof(RelatedResourceOperation.Delete) or "CleanupDelete"))
            isolated = false;

        var operation = new RecordedDeleteOperation(scope, owner.Identity, rule, deleteOrder, null, isolated);
        return Assess(operation, Project(scope, before), Project(scope, after), source,
            index >= 0 ? events[index].Outcome : null, issue);
    }

    private RecordedDeleteAssessment Assess(RecordedDeleteOperation operation, ScopedDeleteObservation? before,
        ScopedDeleteObservation? after, DeleteEvidenceSource source, string? lifecycleOutcome, WriteEvidenceIssue issue)
    {
        var scope = operation.Scope;
        var window = RecordedObservationValidation.Window(scope, operation.Order,
            before is null ? null : (before.Scope, before.Order), after is null ? null : (after.Scope, after.Order));
        if (issue == WriteEvidenceIssue.None)
            issue = window;
        if (scope.Resource.ResourceType == "attachment" && string.IsNullOrWhiteSpace(scope.ParentId))
            issue = WriteEvidenceIssue.ContextMismatch;

        var allowed = RecordedObservationValidation.ExpectedAuthorization(authorization, operation.Actor, scope.Resource,
            operation.Rule, "delete");
        var baseline = before is { Availability: ResourceAvailability.Present, Authority: DeleteObservationAuthority.IndependentAuthorizedObserver }
            && before.Scope == scope && before.Order > 0 && before.Order < operation.Order &&
            issue != WriteEvidenceIssue.ContextMismatch;
        var state = GetResultingState(operation, after);
        if (issue == WriteEvidenceIssue.ContextMismatch)
            state = DeleteResultingState.Inconsistent;
        var evidence = (baseline, state) switch
        {
            (true, DeleteResultingState.Present) => RecordedDeleteEvidence.StillPresent,
            (true, DeleteResultingState.VerifiedAbsent) => RecordedDeleteEvidence.VerifiedAbsence,
            _ => RecordedDeleteEvidence.Unavailable
        };
        issue = RecordedObservationValidation.Finish(scope, allowed, issue,
            evidence != RecordedDeleteEvidence.Unavailable, operation.Isolated);

        var finding = FindingAnalyzer.AnalyzeRecordedDelete(allowed, operation.StatusCode,
            issue == WriteEvidenceIssue.None ? evidence : RecordedDeleteEvidence.Unavailable);
        return new(source, scope, operation.Actor.Id, operation.Order, allowed, operation.StatusCode, lifecycleOutcome,
            IsAvailable(before), IsAvailable(after), baseline, state, issue, evidence, finding)
        {
            BeforeOrder = before?.Order,
            AfterOrder = after?.Order,
            Isolated = operation.Isolated
        };
    }

    private static bool IsAvailable(ScopedDeleteObservation? observation) =>
        observation?.Availability is ResourceAvailability.Present or ResourceAvailability.Absent;

    private static DeleteResultingState GetResultingState(RecordedDeleteOperation operation, ScopedDeleteObservation? after) =>
        after switch
        {
            null => DeleteResultingState.Unavailable,
            _ when after.Scope != operation.Scope => DeleteResultingState.Inconsistent,
            { Availability: ResourceAvailability.Unavailable } => DeleteResultingState.Unavailable,
            _ when after.Order <= operation.Order || after.Authority != DeleteObservationAuthority.IndependentAuthorizedObserver =>
                DeleteResultingState.Unconfirmed,
            { Availability: ResourceAvailability.Present } => DeleteResultingState.Present,
            { Availability: ResourceAvailability.Absent } => DeleteResultingState.VerifiedAbsent,
            _ => DeleteResultingState.Unconfirmed
        };

    private static RelatedResourceSnapshot? FindObservation(TrackedRelatedResource resource, RelatedResourceEvent entry,
        RelatedResourceOperation operation) =>
        entry.Operation == operation.ToString()
            ? resource.Observations.SingleOrDefault(snapshot => snapshot.Order == entry.Order) : null;

    private static ScopedDeleteObservation? Project(WriteObservationScope scope, RelatedResourceSnapshot? snapshot)
    {
        if (snapshot is null)
            return null;
        var authority = snapshot.Observation switch
        {
            { Availability: ResourceAvailability.Present, State: not null } => DeleteObservationAuthority.IndependentAuthorizedObserver,
            { Availability: ResourceAvailability.Absent, State: null } when snapshot.Comparison == ResourceComparison.Absent =>
                DeleteObservationAuthority.IndependentAuthorizedObserver,
            _ => DeleteObservationAuthority.Unconfirmed
        };
        return new(scope, snapshot.Order, snapshot.Observation.Availability, authority);
    }
}
