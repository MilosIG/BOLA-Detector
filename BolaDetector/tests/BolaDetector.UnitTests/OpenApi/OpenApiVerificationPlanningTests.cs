using System.Text.Json;
using BolaDetector.Application;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class OpenApiVerificationPlanningTests
{
    private static readonly OpenApiOperationCoverage Documents = new("GET /documents/{id}", new("document", "read", false, true),
        [
            new(AuthorizationContext.Owner, true, 2),
            new(AuthorizationContext.SameOrganizationNonOwner, true, 3),
            new(AuthorizationContext.CrossOrganization, false, 4)
        ], []);
    private static readonly OpenApiCoverageResult Coverage = new(new("3.0.3", "Fixture", "1"), OpenApiMappingOutcome.Valid,
        OpenApiCoverageOutcome.Analyzed, [Documents], [new("HEAD /documents/{id}", "Metadata is excluded.")],
        [new("FIXTURE_WARNING", OpenApiDiagnosticSeverity.Warning, "$", "Fixture warning.")]);

    [Test]
    public void Execute_PreservesCoverageDecisionsCountsAndEvidenceRequirements()
    {
        var plan = new PlanOpenApiVerification().Execute(Coverage);

        Assert.That(plan.Outcome, Is.EqualTo(OpenApiVerificationPlanOutcome.Planned));
        Assert.That(plan.Succeeded, Is.True);
        Assert.That(plan.LogicalVerificationCaseCount, Is.EqualTo(3));
        Assert.That(plan.RepresentedPolicyCaseCount, Is.EqualTo(9));
        Assert.That(plan.ExpectedAllowedRepresentedCaseCount, Is.EqualTo(5));
        Assert.That(plan.ExpectedDeniedRepresentedCaseCount, Is.EqualTo(4));
        Assert.That(plan.Cases.Select(item => item.Context), Is.EqualTo(Enum.GetValues<AuthorizationContext>()));
        Assert.That(plan.Cases.Select(item => item.ExpectedAllowed), Is.EqualTo(new[] { true, true, false }));
        Assert.That(plan.Cases.Select(item => item.Objective), Is.EqualTo(new[]
        {
            ReadVerificationObjective.VerifyLegitimateRead, ReadVerificationObjective.VerifyLegitimateRead,
            ReadVerificationObjective.VerifyProtectedInformationIsNotDisclosed
        }));
        Assert.That(plan.Cases.All(item => item.Rule == Documents.Rule &&
            item.EvidenceRequirements.SequenceEqual(Enum.GetValues<ReadEvidenceRequirement>())), Is.True);
        Assert.That(plan.Diagnostics, Is.EqualTo(Coverage.Diagnostics));
        Assert.That(plan.ExcludedOperations, Is.EqualTo(Coverage.ExcludedOperations));
        Assert.That(plan.Cases.RemoveAt(0), Has.Length.EqualTo(2));
        Assert.That(plan.Cases, Has.Length.EqualTo(3));
    }

    [Test]
    public void Execute_OrdersStableDistinctCasesAndPreservesPerOperationGaps()
    {
        var archive = Documents with
        {
            OperationKey = "GET /archive/{id}",
            Counts = [Documents.Counts[0], Documents.Counts[1] with { ExpectedAllowed = false }, Documents.Counts[1]],
            MissingContexts = [AuthorizationContext.CrossOrganization]
        };
        var planner = new PlanOpenApiVerification();
        var first = planner.Execute(Coverage with { Operations = [Documents, archive] });
        var second = new PlanOpenApiVerification().Execute(Coverage with
        {
            Operations = [archive with { Counts = [.. archive.Counts.Reverse()] }, Documents]
        });
        var increased = planner.Execute(Coverage with
        {
            Operations = [Documents with { Counts = Documents.Counts.SetItem(0, Documents.Counts[0] with { LogicalCaseCount = 42 }) }]
        });

        Assert.That(JsonSerializer.Serialize(second), Is.EqualTo(JsonSerializer.Serialize(first)));
        Assert.That(first.Cases.Select(item => item.Id).Distinct().Count(), Is.EqualTo(6));
        Assert.That(first.Cases[0].OperationKey, Is.EqualTo(archive.OperationKey));
        Assert.That(first.Cases[3].Id, Is.EqualTo(increased.Cases[0].Id));
        Assert.That(first.OperationGaps.Single().OperationKey, Is.EqualTo(archive.OperationKey));
        Assert.That(first.OperationGaps.Single().MissingContexts, Is.EqualTo(archive.MissingContexts));
        Assert.That(first.MissingContexts, Is.Empty);
    }

    [Test]
    public void Execute_DistinguishesFailedEmptyAndDuplicateCoverage()
    {
        var planner = new PlanOpenApiVerification();
        var failed = planner.Execute(Coverage with { Outcome = OpenApiCoverageOutcome.Failed, MappingOutcome = OpenApiMappingOutcome.RequiresReview });
        var empty = planner.Execute(Coverage with { Outcome = OpenApiCoverageOutcome.NoEligibleOperations, Operations = [] });
        var duplicate = planner.Execute(Coverage with { Operations = [Documents with { Counts = [.. Documents.Counts, Documents.Counts[0]] }] });

        Assert.That(failed.Succeeded, Is.False);
        Assert.That(failed.Cases, Is.Empty);
        Assert.That(failed.MissingContexts, Is.Empty);
        Assert.That(failed.Diagnostics, Is.EqualTo(Coverage.Diagnostics));
        Assert.That(empty.Succeeded, Is.True);
        Assert.That(empty.Outcome, Is.EqualTo(OpenApiVerificationPlanOutcome.NoEligibleOperations));
        Assert.That(empty.Cases, Is.Empty);
        Assert.That(empty.MissingContexts, Is.EqualTo(Enum.GetValues<AuthorizationContext>()));
        Assert.That(duplicate.Succeeded, Is.False);
        Assert.That(duplicate.Cases, Is.Empty);
        Assert.That(duplicate.Diagnostics.Select(item => item.Code), Does.Contain("OP_COVERAGE"));
        Assert.Throws<OperationCanceledException>(() => planner.Execute(Coverage, new CancellationToken(true)));
    }
}
