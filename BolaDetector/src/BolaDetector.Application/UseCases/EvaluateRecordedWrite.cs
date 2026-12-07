using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class EvaluateRecordedWrite(IAuthorizationOracle authorization, IRecordedWriteEvidencePreparer preparer)
{
    public RecordedWriteAssessment FromSnapshots(RecordedWriteOperation operation, ScopedWriteObservation? before,
        ScopedWriteObservation? after, string protectedField, string intendedValue, bool synthetic = false)
    {
        var scope = operation.Scope;
        var beforeAvailable = before?.Snapshot is { IsReadable: true, Content: not null };
        var afterAvailable = after?.Snapshot is { IsReadable: true, Content: not null };
        var issue = RecordedObservationValidation.Window(scope, operation.Order,
            before is null ? null : (before.Scope, before.Order), after is null ? null : (after.Scope, after.Order));
        if ((before is not null && before.Snapshot.ResourceId != scope.Resource.Id) ||
            (after is not null && after.Snapshot.ResourceId != scope.Resource.Id) ||
            (scope.Resource.ResourceType == "attachment" && string.IsNullOrWhiteSpace(scope.ParentId)))
            issue = WriteEvidenceIssue.ContextMismatch;
        var evidence = issue == WriteEvidenceIssue.None && !string.IsNullOrWhiteSpace(protectedField)
            ? preparer.Prepare(scope.Resource.Id, before!.Snapshot, after!.Snapshot, protectedField, intendedValue)
            : RecordedWriteEvidence.Unavailable;
        return Assess(operation, synthetic ? WriteEvidenceSource.Synthetic : WriteEvidenceSource.Recorded,
            protectedField, null, beforeAvailable, afterAvailable, issue, evidence) with
        {
            BeforeOrder = before?.Order,
            AfterOrder = after?.Order,
            Isolated = operation.Isolated
        };
    }

    public RecordedWriteAssessment FromLifecycle(RelatedResourceResult lifecycle, string logicalResource, int updateOrder,
        ConfiguredIdentity executingOwner, string expectedOrganization, AccessRule rule, int intendedValue, bool isolated)
    {
        var tracked = lifecycle.Resources.SingleOrDefault(item => item.Definition.Id == logicalResource)
            ?? throw new ArgumentException("The logical resource is not part of the execution.", nameof(logicalResource));
        var parentEdge = lifecycle.Relationships.SingleOrDefault(edge =>
            edge.Kind == ResourceRelationshipKind.ParentChild && edge.Source == logicalResource);
        var parent = parentEdge is null ? null :
            lifecycle.Resources.SingleOrDefault(item => item.Definition.Id == parentEdge.Target)?.Identity;
        var resource = new TestResource(tracked.Identity?.Id.ToString("N") ?? "",
            executingOwner.Identity.Id, executingOwner.Identity.OrganizationId,
            tracked.Definition.Type.ToString().ToLowerInvariant());
        var scope = new WriteObservationScope(lifecycle.ExecutionId, logicalResource, resource, parent?.Id.ToString("N"));
        var operation = new RecordedWriteOperation(scope, executingOwner.Identity, rule, updateOrder, null, isolated);

        var events = lifecycle.History.Where(item => item.Resource == logicalResource).ToArray();
        var index = Array.FindIndex(events, item => item.Order == updateOrder &&
            item.Operation == nameof(RelatedResourceOperation.Update));
        var before = index > 0 ? GetObservation(tracked, events[index - 1]) : null;
        var after = index >= 0 && index + 1 < events.Length ? GetObservation(tracked, events[index + 1]) : null;
        var beforeAvailable = before?.Observation is { Availability: ResourceAvailability.Present, State: not null };
        var afterAvailable = after?.Observation is { Availability: ResourceAvailability.Present, State: not null };

        var issue = (before, after) switch
        {
            _ when index < 0 => WriteEvidenceIssue.ObservationOrder,
            (null, _) or (_, null) => WriteEvidenceIssue.MissingObservation,
            _ when lifecycle.Owner != executingOwner.Name || lifecycle.Organization != expectedOrganization ||
                tracked.Identity is not { } identity || identity.Type != tracked.Definition.Type ||
                (tracked.Definition.Type == RelatedResourceType.Attachment && parent?.Type != RelatedResourceType.Document) ||
                !RecordedObservationValidation.MatchesLifecycleScope(before, identity, parent, lifecycle) ||
                !RecordedObservationValidation.MatchesLifecycleScope(after, identity, parent, lifecycle) ||
                after.ExpectedValue != intendedValue => WriteEvidenceIssue.ContextMismatch,
            _ when before.Order >= updateOrder || updateOrder >= after.Order => WriteEvidenceIssue.ObservationOrder,
            _ => WriteEvidenceIssue.None
        };

        var evidence = RecordedWriteEvidence.Unavailable;
        if (issue == WriteEvidenceIssue.None && beforeAvailable && afterAvailable)
        {
            var initial = before!.Observation.State!.Value;
            var final = after!.Observation.State!.Value;
            evidence = final == initial ? RecordedWriteEvidence.Unchanged
                : final == intendedValue ? RecordedWriteEvidence.IntendedChange
                : RecordedWriteEvidence.OtherChange;
        }
        return Assess(operation, WriteEvidenceSource.AuthorizedLifecycle,
            "value", index >= 0 ? events[index].Outcome : null, beforeAvailable, afterAvailable, issue, evidence) with
        {
            BeforeOrder = before?.Order,
            AfterOrder = after?.Order,
            Isolated = operation.Isolated
        };
    }

    private static RelatedResourceSnapshot? GetObservation(TrackedRelatedResource tracked, RelatedResourceEvent entry) =>
        entry.Operation == nameof(RelatedResourceOperation.Observe)
            ? tracked.Observations.SingleOrDefault(observation => observation.Order == entry.Order) : null;

    private RecordedWriteAssessment Assess(RecordedWriteOperation operation, WriteEvidenceSource source, string protectedField, string? lifecycleOutcome,
        bool beforeAvailable, bool afterAvailable, WriteEvidenceIssue issue, RecordedWriteEvidence evidence)
    {
        var resource = operation.Scope.Resource;
        var allowed = RecordedObservationValidation.ExpectedAuthorization(authorization, operation.Actor, resource, operation.Rule, "write");
        issue = RecordedObservationValidation.Finish(operation.Scope, allowed, issue,
            evidence != RecordedWriteEvidence.Unavailable, operation.Isolated);

        var finding = FindingAnalyzer.AnalyzeRecordedWrite(allowed == true, operation.StatusCode,
            RecordedObservationValidation.ForClassification(evidence, issue));
        if (issue == WriteEvidenceIssue.AttributionUncertain)
            finding = finding with
            {
                Explanation = "The recorded result could not be attributed to the operation.",
                Evidence = "The observation window was not established as isolated."
            };
        return new(source, operation.Scope, operation.Actor.Id, protectedField, operation.Order, allowed, operation.StatusCode, lifecycleOutcome,
            beforeAvailable, afterAvailable, issue, evidence, finding);
    }
}
