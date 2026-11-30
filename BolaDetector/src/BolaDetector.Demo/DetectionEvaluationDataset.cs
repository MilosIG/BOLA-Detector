using System.Collections.Immutable;
using BolaDetector.Application;
using BolaDetector.Domain;
using Verdict = BolaDetector.Domain.FindingVerdict;

namespace BolaDetector.Demo;

internal static class DetectionEvaluationDataset
{
    internal static readonly TestIdentity Owner = new(new("00000000-0000-0000-0000-000000000002"),
        new("00000000-0000-0000-0000-000000000001"), "member", "");
    private static readonly TestIdentity Other = Owner with { Id = new("00000000-0000-0000-0000-000000000003") };
    private static readonly WriteObservationScope Scope = new(new("00000000-0000-0000-0000-000000000004"), "attachment",
        new("attachment-fixture", Owner.Id, Owner.OrganizationId, "attachment"), "document-fixture");
    internal static readonly AccessRule WriteRule = new("attachment", "write", true, true);
    internal static readonly AccessRule DeleteRule = WriteRule with { Action = "delete" };

    public static EvaluationDataset Create(bool inMemory, bool http)
    {
        var cases = ReadCases().Concat(WriteCases()).Concat(DeleteCases());
        if (inMemory)
            cases = cases.Concat(LifecycleCases(AssessmentSource.AuthorizedInMemoryLifecycle, "memory", fallback: true));
        if (http)
            cases = cases.Concat(LifecycleCases(AssessmentSource.AuthorizedHttpLifecycle, "http", fallback: false));
        return new("bola-evidence", 1, cases.ToImmutableArray());
    }

    private static IEnumerable<EvaluationCase> ReadCases()
    {
        yield return Read("r-owner", "Authorized matching Read", "authorized", true, 200, true, true,
            Verdict.NoViolationObserved, false, true, "Matching protected data is expected for the owner.");
        yield return Read("r-disclosed", "Synthetic protected data exposure", "denied", false, 200, true, true,
            Verdict.ConfirmedViolation, true, true, "The fixture establishes protected data exposure to a denied actor.");
        yield return Read("r-rejected", "Rejected Read", "denied", false, 403, true, false,
            Verdict.NoViolationObserved, false, true, "A verified baseline and rejection show no matching disclosure.");
        yield return Read("r-ambiguous", "Acknowledged Read without match", "insufficient", false, 200, true, false,
            Verdict.PotentialViolation, null, false, "A successful recorded status cannot establish protected data exposure.");
        yield return Read("r-baseline", "Read without owner baseline", "insufficient", false, 200, false, true,
            Verdict.LimitedVerification, null, false, "Comparison is unusable without a verified owner baseline.");
        yield return Read("r-owner-mismatch", "Authorized Read differs from baseline", "insufficient", true, 200, true, false,
            Verdict.LimitedVerification, false, false, "The authorized result was not verified against the baseline.");
        const string id = "r-mapping";
        yield return new(id, "Preclassified Read mapping", AssessmentOperation.Read, AssessmentSource.Recorded, "mapping",
            new(Verdict.NoViolationObserved, true, null, true, "The report preserves the supplied classification and evidence."),
            new ReadAssessmentInput(id, new("Recorded Read", "owner", "document-fixture", "GET", "/documents/document-fixture",
                true, new(200, 0, null), Verdict.NoViolationObserved, "Authorized example.", "Preclassified evidence."),
                AssessmentSource.Recorded, new("00000000-0000-0000-0000-000000000005"), Scope.ExecutionId));
    }

    private static EvaluationCase Read(string id, string description, string category, bool allowed, int status,
        bool baseline, bool matched, Verdict expected, bool? violation, bool sufficient, string rationale) =>
        new(id, description, AssessmentOperation.Read, AssessmentSource.Synthetic, category,
            new(expected, allowed, violation, sufficient, rationale),
            Read: new(allowed, status, baseline, matched, matched ? "synthetic-fixture" : null));

    private static IEnumerable<EvaluationCase> WriteCases()
    {
        yield return Write("w-owner", "Authorized intended Write", "authorized", true, 204, 10, 20,
            new(Verdict.NoViolationObserved, true, false, true, "The isolated authorized operation reached its intended value."));
        yield return Write("w-denied", "Denied intended Write", "denied", false, 204, 10, 20,
            new(Verdict.ConfirmedViolation, false, true, true, "The denied actor's attributable intended change is observable."));
        yield return Write("w-rejected-change", "Rejected Write with change", "denied", false, 403, 10, 20,
            new(Verdict.ConfirmedViolation, false, true, true, "The attributable state change outweighs the rejection status."));
        yield return Write("w-success-unchanged", "Write success with unchanged state", "acknowledgement", false, 204, 10, 10,
            new(Verdict.PotentialViolation, false, false, false, "Success alone does not confirm a protected change."));
        yield return Write("w-rejected-unchanged", "Write rejection with unchanged state", "denied", false, 403, 10, 10,
            new(Verdict.NoViolationObserved, false, false, true, "Rejection and matched unchanged snapshots support no observed violation."));
        yield return Write("w-no-before", "Write missing initial state", "insufficient", false, 204, null, 20,
            new(Verdict.LimitedVerification, false, null, false, "The final value alone cannot establish a new modification."));
        yield return Write("w-no-after", "Write missing final state", "insufficient", true, 204, 10, null,
            new(Verdict.LimitedVerification, true, null, false, "The acknowledgement cannot replace independent final state."));
        yield return Write("w-resource", "Write compares another resource", "scope", false, 204, 10, 20,
            new(Verdict.LimitedVerification, false, null, false, "The resulting resource ID differs from the selected resource."),
            afterScope: Scope with { Resource = Scope.Resource with { Id = "other" } });
        yield return Write("w-execution", "Write compares another execution", "scope", false, 204, 10, 20,
            new(Verdict.LimitedVerification, false, null, false, "Observations from another execution cannot establish this change."),
            afterScope: Scope with { ExecutionId = new("00000000-0000-0000-0000-000000000006") });
        yield return Write("w-unattributed", "Known synthetic change with uncertain attribution", "attribution", false, 204, 10, 20,
            new(Verdict.LimitedVerification, false, true, false, "The fixture defines a violation but the supplied window cannot attribute it."),
            isolated: false);
        yield return Write("w-unrelated", "Only another field changed", "state", false, 403, 10, 10,
            new(Verdict.LimitedVerification, false, false, false, "The complete snapshots differ, but the protected value did not change."),
            unrelated: true);
        yield return Write("w-preexisting", "Intended value already present", "state", false, 204, 20, 20,
            new(Verdict.PotentialViolation, false, false, false, "A preexisting intended value cannot establish a new protected change."));
        yield return Write("w-order", "Write observations do not bracket operation", "ordering", false, 204, 10, 20,
            new(Verdict.LimitedVerification, false, null, false, "The after observation does not follow the operation."),
            afterOrder: 2);
        yield return Write("w-malformed", "Malformed final Write snapshot", "insufficient", false, 204, 10, 20,
            new(Verdict.LimitedVerification, false, null, false, "Malformed JSON cannot establish observed state."),
            malformed: true);
    }

    private static EvaluationCase Write(string id, string description, string category, bool allowed, int status,
        int? before, int? after, EvaluationGroundTruth truth, WriteObservationScope? afterScope = null,
        int afterOrder = 3, bool isolated = true, bool unrelated = false, bool malformed = false)
    {
        var operation = new RecordedWriteOperation(Scope, allowed ? Owner : Other, WriteRule, 2, status, isolated);
        var initial = before is { } start ? new ScopedWriteObservation(Scope, 1, new(Scope.Resource.Id, JsonState(start, 1), true)) : null;
        var final = after is { } end ? new ScopedWriteObservation(afterScope ?? Scope, afterOrder,
            new((afterScope ?? Scope).Resource.Id, malformed ? "{" : JsonState(end, unrelated ? 2 : 1), true)) : null;
        return new(id, description, AssessmentOperation.Write, AssessmentSource.Synthetic, category, truth,
            new WriteAssessmentInput(id, operation, initial, final, "value", "20", Synthetic: true));
    }

    private static string JsonState(int value, int other) =>
        FormattableString.Invariant($"{{\"value\":{value},\"other\":{other}}}");

    private static IEnumerable<EvaluationCase> DeleteCases()
    {
        const ResourceAvailability present = ResourceAvailability.Present;
        const ResourceAvailability absent = ResourceAvailability.Absent;
        yield return Delete("d-owner", "Authorized verified Delete", "authorized", true, 204, present, absent,
            new(Verdict.NoViolationObserved, true, false, true, "Independent before and after observations establish the authorized deletion."));
        yield return Delete("d-denied", "Denied verified Delete", "denied", false, 204, present, absent,
            new(Verdict.ConfirmedViolation, false, true, true, "The isolated observation window attributes the verified disappearance."));
        yield return Delete("d-rejected-absence", "Rejected Delete with attributable absence", "denied", false, 403, present, absent,
            new(Verdict.ConfirmedViolation, false, true, true, "Verified attributable absence is stronger than the recorded rejection."));
        yield return Delete("d-success-present", "Resource present despite Delete success", "acknowledgement", false, 204, present, present,
            new(Verdict.PotentialViolation, false, false, false, "The acknowledgement contradicts continued independent presence."));
        yield return Delete("d-rejection-present", "Resource present after Delete rejection", "denied", false, 403, present, present,
            new(Verdict.NoViolationObserved, false, false, true, "The rejected operation left the resource present."));
        yield return Delete("d-no-baseline", "Delete missing present baseline", "insufficient", false, 204, null, absent,
            new(Verdict.LimitedVerification, false, null, false, "Absence cannot establish deletion without prior presence."));
        yield return Delete("d-no-result", "Delete missing after observation", "insufficient", false, 204, present, null,
            new(Verdict.LimitedVerification, false, null, false, "An acknowledgement cannot substitute for absent after evidence."));
        yield return Delete("d-preexisting-absence", "Resource was already absent", "state", false, 204, absent, absent,
            new(Verdict.LimitedVerification, false, false, false, "An already absent resource cannot establish a new deletion."));
        yield return Delete("d-parent", "Delete absence has wrong parent scope", "scope", false, 204, present, absent,
            new(Verdict.LimitedVerification, false, null, false, "The observation was requested against a different parent scope."),
            afterScope: Scope with { ParentId = "other-parent" });
        yield return Delete("d-unattributed", "Known synthetic deletion with uncertain attribution", "attribution", false, 204, present, absent,
            new(Verdict.LimitedVerification, false, true, false, "The underlying label is known but the observation window is not isolated."),
            isolated: false);
        yield return Delete("d-unavailable", "Delete observation unavailable", "insufficient", false, 404, present, ResourceAvailability.Unavailable,
            new(Verdict.LimitedVerification, false, null, false, "An unavailable state cannot establish absence, even with recorded 404."));
        yield return Delete("d-unverified", "Absence from unverified observer", "insufficient", false, 204, present, absent,
            new(Verdict.LimitedVerification, false, null, false, "The observation lacks independent authorized provenance."),
            confirmed: false);
        yield return Delete("d-order", "Delete result recorded before operation", "ordering", false, 204, present, absent,
            new(Verdict.LimitedVerification, false, null, false, "An earlier absence cannot be attributed to this operation."), afterOrder: 1);
        yield return Delete("d-rule", "Invalid Delete authorization rule", "policy", false, 204, present, absent,
            new(Verdict.LimitedVerification, null, null, false, "A Write rule cannot establish a Delete policy decision."), validRule: false);
    }

    private static EvaluationCase Delete(string id, string description, string category, bool allowed, int status,
        ResourceAvailability? before, ResourceAvailability? after, EvaluationGroundTruth truth,
        WriteObservationScope? afterScope = null, bool isolated = true, bool confirmed = true, int afterOrder = 3, bool validRule = true)
    {
        var operation = new RecordedDeleteOperation(Scope, allowed ? Owner : Other, validRule ? DeleteRule : WriteRule, 2, status, isolated);
        var initial = before is { } start ? new ScopedDeleteObservation(Scope, 1, start, DeleteObservationAuthority.IndependentAuthorizedObserver) : null;
        var final = after is { } end ? new ScopedDeleteObservation(afterScope ?? Scope, afterOrder, end,
            confirmed ? DeleteObservationAuthority.IndependentAuthorizedObserver : DeleteObservationAuthority.Unconfirmed) : null;
        return new(id, description, AssessmentOperation.Delete, AssessmentSource.Synthetic, category, truth,
            new DeleteAssessmentInput(id, operation, initial, final, Synthetic: true));
    }

    private static IEnumerable<EvaluationCase> LifecycleCases(AssessmentSource source, string prefix, bool fallback)
    {
        yield return new($"{prefix}-write", "Authorized lifecycle Write", AssessmentOperation.Write, source, "lifecycle",
            new(Verdict.NoViolationObserved, true, false, true, "The planned isolated owner update changes the attachment value to 20."));
        yield return new($"{prefix}-delete", "Authorized lifecycle Delete", AssessmentOperation.Delete, source, "lifecycle",
            new(Verdict.NoViolationObserved, true, false, true, "The planned owner deletion is followed by independent absence verification."));
        if (fallback)
            yield return new($"{prefix}-fallback", "Absence established only by fallback cleanup", AssessmentOperation.Delete, source, "cleanup",
                new(Verdict.LimitedVerification, true, false, false, "Fallback cleanup has no authored Delete and cannot supply its operation evidence."));
    }
}
