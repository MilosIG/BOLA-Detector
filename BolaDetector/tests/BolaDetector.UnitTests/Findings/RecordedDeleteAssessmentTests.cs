using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class RecordedDeleteAssessmentTests
{
    private static readonly Guid Organization = Guid.NewGuid();
    private static readonly TestIdentity Owner = new(Guid.NewGuid(), Organization, "member", "");
    private static readonly TestIdentity Other = Owner with { Id = Guid.NewGuid() };
    private static readonly WriteObservationScope Scope = new(Guid.NewGuid(), "attachment",
        new TestResource("resource", Owner.Id, Organization, "attachment"), "parent");
    private static readonly AccessRule Rule = new("attachment", "delete", true, true);
    private static readonly ScopedDeleteObservation Present = new(Scope, 1, ResourceAvailability.Present,
        DeleteObservationAuthority.IndependentAuthorizedObserver);
    private static readonly ScopedDeleteObservation Absent = Present with { Order = 3, Availability = ResourceAvailability.Absent };

    [TestCase(true, 204, ResourceAvailability.Absent, FindingVerdict.NoViolationObserved)]
    [TestCase(false, 204, ResourceAvailability.Absent, FindingVerdict.ConfirmedViolation)]
    [TestCase(false, 403, ResourceAvailability.Absent, FindingVerdict.ConfirmedViolation)]
    [TestCase(false, 204, ResourceAvailability.Present, FindingVerdict.PotentialViolation)]
    [TestCase(false, 403, ResourceAvailability.Present, FindingVerdict.NoViolationObserved)]
    [TestCase(true, 204, ResourceAvailability.Present, FindingVerdict.LimitedVerification)]
    [TestCase(false, 404, ResourceAvailability.Unavailable, FindingVerdict.LimitedVerification)]
    public void FromObservations_UsesExplicitRuleAndIndependentObservation(bool owned, int status,
        ResourceAvailability after, FindingVerdict verdict)
    {
        var operation = new RecordedDeleteOperation(Scope, owned ? Owner : Other, Rule, 2, status, true);
        var result = new EvaluateRecordedDelete(new AuthorizationOracle()).FromObservations(operation, Present,
            Absent with { Availability = after }, synthetic: true);

        Assert.That(result.ExpectedAllowed, Is.EqualTo(owned));
        Assert.That(result.BaselineVerified, Is.True);
        Assert.That(result.ResultingState, Is.EqualTo(after switch
        {
            ResourceAvailability.Absent => DeleteResultingState.VerifiedAbsent,
            ResourceAvailability.Present => DeleteResultingState.Present,
            _ => DeleteResultingState.Unavailable
        }));
        Assert.That(result.Finding.Verdict, Is.EqualTo(verdict));
    }

    [TestCase("missing-before", WriteEvidenceIssue.MissingObservation)]
    [TestCase("missing-after", WriteEvidenceIssue.MissingObservation)]
    [TestCase("already-absent", WriteEvidenceIssue.UnusableState)]
    [TestCase("missing-rule", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("write-rule", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("wrong-resource", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("wrong-execution", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("wrong-owner", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("wrong-organization", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("wrong-parent", WriteEvidenceIssue.ContextMismatch)]
    [TestCase("wrong-order", WriteEvidenceIssue.ObservationOrder)]
    [TestCase("unconfirmed-absence", WriteEvidenceIssue.UnusableState)]
    [TestCase("attribution", WriteEvidenceIssue.AttributionUncertain)]
    public void FromObservations_WhenEvidenceIsInsufficient_DoesNotConfirmDeletion(string fault, WriteEvidenceIssue issue)
    {
        var operation = new RecordedDeleteOperation(Scope, Other, fault switch
        {
            "missing-rule" => null,
            "write-rule" => Rule with { Action = "write" },
            _ => Rule
        }, 2, 204, fault != "attribution");
        var before = fault switch
        {
            "missing-before" => null,
            "already-absent" => Absent with { Order = 1 },
            _ => Present
        };
        var after = fault switch
        {
            "missing-after" => null,
            "wrong-resource" => Absent with { Scope = Scope with { Resource = Scope.Resource with { Id = "other" } } },
            "wrong-execution" => Absent with { Scope = Scope with { ExecutionId = Guid.NewGuid() } },
            "wrong-owner" => Absent with { Scope = Scope with { Resource = Scope.Resource with { OwnerId = Other.Id } } },
            "wrong-organization" => Absent with { Scope = Scope with { Resource = Scope.Resource with { OrganizationId = Guid.NewGuid() } } },
            "wrong-parent" => Absent with { Scope = Scope with { ParentId = "other-parent" } },
            "wrong-order" => Absent with { Order = 2 },
            "unconfirmed-absence" => Absent with { Authority = DeleteObservationAuthority.Unconfirmed },
            _ => Absent
        };

        var result = new EvaluateRecordedDelete(new AuthorizationOracle()).FromObservations(operation, before, after);

        Assert.That(result.Issue, Is.EqualTo(issue));
        Assert.That(result.Finding.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
        if (fault == "unconfirmed-absence")
            Assert.That(result.ResultingState, Is.EqualTo(DeleteResultingState.Unconfirmed));
        if (fault is "missing-rule" or "write-rule")
            Assert.That(result.ExpectedAllowed, Is.Null);
        if (fault is "missing-before" or "already-absent")
            Assert.That(result.BaselineVerified, Is.False);
    }
}
