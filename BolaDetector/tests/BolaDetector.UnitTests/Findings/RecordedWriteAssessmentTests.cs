using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class RecordedWriteAssessmentTests
{
    private static readonly Guid Organization = Guid.NewGuid();
    private static readonly TestIdentity Owner = new(Guid.NewGuid(), Organization, "member", "env:TEST_ONLY");
    private static readonly TestIdentity NonOwner = Owner with { Id = Guid.NewGuid() };
    private static readonly WriteObservationScope Scope = new(Guid.NewGuid(), "attachment",
        new TestResource("resource", Owner.Id, Organization, "attachment"), "parent");
    private static readonly AccessRule Rule = new("attachment", "write", true, true);

    [TestCase(true, 204, 10, 20, true, RecordedWriteEvidence.IntendedChange, FindingVerdict.NoViolationObserved)]
    [TestCase(false, 204, 10, 20, true, RecordedWriteEvidence.IntendedChange, FindingVerdict.ConfirmedViolation)]
    [TestCase(false, 403, 10, 20, true, RecordedWriteEvidence.IntendedChange, FindingVerdict.ConfirmedViolation)]
    [TestCase(false, 204, 10, 10, true, RecordedWriteEvidence.Unchanged, FindingVerdict.PotentialViolation)]
    [TestCase(false, 403, 10, 10, true, RecordedWriteEvidence.Unchanged, FindingVerdict.NoViolationObserved)]
    [TestCase(false, 403, 10, 30, true, RecordedWriteEvidence.OtherChange, FindingVerdict.LimitedVerification)]
    [TestCase(false, 204, 20, 20, true, RecordedWriteEvidence.Unchanged, FindingVerdict.PotentialViolation)]
    [TestCase(false, 403, 10, 20, false, RecordedWriteEvidence.IntendedChange, FindingVerdict.LimitedVerification)]
    public void FromSnapshots_EvaluatesRuleSeparatelyFromRecordedStatus(bool owner, int status, int initial, int final,
        bool isolated, RecordedWriteEvidence evidence, FindingVerdict verdict)
    {
        var actor = owner ? Owner : NonOwner;
        var operation = new RecordedWriteOperation(Scope, actor, Rule, 2, status, isolated);

        var assessment = CreateEvaluator().FromSnapshots(operation, Observation(1, initial), Observation(3, final), "value", "20");

        Assert.That(assessment.ActorId, Is.EqualTo(actor.Id));
        Assert.That(assessment.ExpectedAllowed, Is.EqualTo(owner));
        Assert.That(assessment.StateEvidence, Is.EqualTo(evidence));
        Assert.That(assessment.Issue, Is.EqualTo(isolated ? WriteEvidenceIssue.None : WriteEvidenceIssue.AttributionUncertain));
        Assert.That(assessment.Finding.Verdict, Is.EqualTo(verdict));
    }

    [TestCase("before", WriteEvidenceIssue.MissingObservation)]
    [TestCase("after", WriteEvidenceIssue.MissingObservation)]
    [TestCase("resource", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("logical-resource", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("type", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("owner", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("organization", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("parent", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("execution", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("ordering", WriteEvidenceIssue.ObservationOrder)]
    [TestCase("malformed", WriteEvidenceIssue.UnusableState)]
    [TestCase("unavailable", WriteEvidenceIssue.UnusableState)]
    [TestCase("rule", WriteEvidenceIssue.ContextMismatch)]
    public void FromSnapshots_WhenEvidenceCannotBeTrusted_UsesLimitedVerification(string fault, WriteEvidenceIssue issue)
    {
        ScopedWriteObservation? before = Observation(1, 10);
        var matchingAfter = Observation(3, 20);
        var operation = new RecordedWriteOperation(Scope, NonOwner, Rule, 2, 204, true);
        ScopedWriteObservation? after = fault switch
        {
            "after" => null,
            "resource" => matchingAfter with { Snapshot = matchingAfter.Snapshot with { ResourceId = "other" } },
            "logical-resource" => matchingAfter with { Scope = Scope with { LogicalResource = "other" } },
            "type" => matchingAfter with { Scope = Scope with { Resource = Scope.Resource with { ResourceType = "document" } } },
            "owner" => matchingAfter with { Scope = Scope with { Resource = Scope.Resource with { OwnerId = NonOwner.Id } } },
            "organization" => matchingAfter with { Scope = Scope with { Resource = Scope.Resource with { OrganizationId = Guid.NewGuid() } } },
            "parent" => matchingAfter with { Scope = Scope with { ParentId = "other" } },
            "execution" => matchingAfter with { Scope = Scope with { ExecutionId = Guid.NewGuid() } },
            "ordering" => matchingAfter with { Order = 2 },
            "malformed" => matchingAfter with { Snapshot = matchingAfter.Snapshot with { Content = "{" } },
            "unavailable" => matchingAfter with { Snapshot = matchingAfter.Snapshot with { IsReadable = false } },
            _ => matchingAfter
        };
        if (fault == "before")
            before = null;
        if (fault == "rule")
            operation = operation with { Rule = Rule with { Action = "read" } };

        var result = CreateEvaluator().FromSnapshots(operation, before, after, "value", "20", synthetic: true);

        Assert.That(result.Source, Is.EqualTo(WriteEvidenceSource.Synthetic));
        Assert.That(result.Issue, Is.EqualTo(issue));
        Assert.That(result.Finding.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
    }

    [Test]
    public void FromSnapshots_WhenOnlyAnUnrelatedFieldChanges_DoesNotConfirmIntendedChange()
    {
        var operation = new RecordedWriteOperation(Scope, NonOwner, Rule, 2, 403, true);
        var initial = new ScopedWriteObservation(Scope, 1, new("resource", """{"value":10,"other":1}""", true));
        var final = new ScopedWriteObservation(Scope, 3, new("resource", """{"value":10,"other":2}""", true));

        var assessment = CreateEvaluator().FromSnapshots(operation, initial, final, "value", "20");

        Assert.That(assessment.StateEvidence, Is.EqualTo(RecordedWriteEvidence.OtherChange));
        Assert.That(assessment.Finding.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
    }

    private static ScopedWriteObservation Observation(int order, int value) =>
        new(Scope, order, new(Scope.Resource.Id, "{\"value\":" + value + "}", true));

    private static EvaluateRecordedWrite CreateEvaluator() => new(new AuthorizationOracle(), new JsonRecordedWriteEvidencePreparer());
}
