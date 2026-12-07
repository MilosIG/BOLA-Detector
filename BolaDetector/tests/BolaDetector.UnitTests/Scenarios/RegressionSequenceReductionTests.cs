using System.Collections.Immutable;
using BolaDetector.Application;
using NUnit.Framework;
using static BolaDetector.Application.DocumentRegressionOperation;

namespace BolaDetector.UnitTests;

public sealed class RegressionSequenceReductionTests
{
    private static readonly ImmutableArray<DocumentRegressionStep> Fixture =
    [
        new("create", Create, []),
        new("verify", VerifyCreated, ["create"]),
        new("observe-before", Observe, ["create"]),
        new("update", Update, ["verify"]),
        new("verify-update", VerifyUpdated, ["update"]),
        new("observe-after", Observe, ["update"]),
        new("delete", Delete, ["verify-update"]),
        new("verify-absence", VerifyAbsent, ["delete"])
    ];

    [Test]
    public void Reduce_RemovesObservationsAndPreservesAssertionsAndCleanupOrder()
    {
        var result = ReduceDocumentRegressionSequence.Reduce(Fixture);
        var repeated = ReduceDocumentRegressionSequence.Reduce(Fixture);

        Assert.Multiple(() =>
        {
            Assert.That(result.OriginalStepCount, Is.EqualTo(8));
            Assert.That(result.RemainingStepCount, Is.EqualTo(6));
            Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.Reduced));
            Assert.That(result.RemovedStepIds, Is.EqualTo(new[] { "observe-before", "observe-after" }));
            Assert.That(result.RetainedFunctionalAssertions, Is.EqualTo(new[] { "verify", "verify-update", "verify-absence" }));
            Assert.That(result.DependencyValidation.IsValid, Is.True);
            Assert.That(result.DependencyValidation.Graph!.TopologicalOrder.Select(node => node.Id),
                Is.EqualTo(new[] { "create", "verify", "update", "verify-update", "delete", "verify-absence" }));
            Assert.That(repeated.RemovedStepIds, Is.EqualTo(result.RemovedStepIds));
            Assert.That(repeated.CandidateEvaluationCount, Is.EqualTo(result.CandidateEvaluationCount));
            Assert.That(Fixture.Select(step => step.Id), Is.EqualTo(new[]
                { "create", "verify", "observe-before", "update", "verify-update", "observe-after", "delete", "verify-absence" }));
        });
    }

    [Test]
    public void Reduce_RejectsRemovalOfAnObservationRequiredByUpdate()
    {
        var input = Fixture.SetItem(3, Fixture[3] with { DependsOn = ["verify", "observe-before"] });
        var result = ReduceDocumentRegressionSequence.Reduce(input);

        Assert.That(result.RemovedStepIds, Is.EqualTo(new[] { "observe-after" }));
        Assert.That(result.CandidateEvaluationCount, Is.EqualTo(3));
        Assert.That(result.DependencyValidation.Graph!.DirectPredecessors(new(SequenceNodeKind.Step, "update"))
            .Select(node => node.Id), Is.EqualTo(new[] { "verify", "observe-before" }));
    }

    [Test]
    public void Reduce_RefinesPartitionsWhenBothGroupsContainARequiredObservation()
    {
        var input = Fixture.SetItem(3, Fixture[3] with { DependsOn = ["verify", "observe-before"] })
            .SetItem(6, Fixture[6] with { DependsOn = ["verify-update", "observe-after"] })
            .Insert(6, new("extra-after", Observe, ["update"]))
            .Insert(3, new("extra-before", Observe, ["create"]));
        var result = ReduceDocumentRegressionSequence.Reduce(input);

        Assert.That(result.RemovedStepIds, Is.EqualTo(new[] { "extra-before", "extra-after" }));
        Assert.That(result.RemainingStepCount, Is.EqualTo(8));
        Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.Reduced));
    }

    [Test]
    public void Reduce_WhenBudgetRunsOut_ReturnsLastValidatedCandidate()
    {
        var result = ReduceDocumentRegressionSequence.Reduce(Fixture, 1);

        Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.EvaluationBudgetExhausted));
        Assert.That(result.EvaluationBudgetExhausted, Is.True);
        Assert.That(result.CandidateEvaluationCount, Is.EqualTo(1));
        Assert.That(result.RemainingStepCount, Is.EqualTo(7));
        Assert.That(result.RemovedStepIds, Is.EqualTo(new[] { "observe-before" }));
        Assert.That(result.DependencyValidation.IsValid, Is.True);
    }

    [Test]
    public void Reduce_WhenOnlyObservationIsRequired_ReportsIrreducibleAtExactBudget()
    {
        var input = Fixture.RemoveAt(5).SetItem(3, Fixture[3] with { DependsOn = ["observe-before"] });
        var result = ReduceDocumentRegressionSequence.Reduce(input, 1);

        Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.Irreducible));
        Assert.That(result.EvaluationBudgetExhausted, Is.False);
        Assert.That(result.CandidateEvaluationCount, Is.EqualTo(1));
        Assert.That(result.RemovedStepIds, Is.Empty);
    }

    [Test]
    public void Reduce_RejectsVerificationOfAbsenceBeforeDeletionEvenWithoutExplicitEdges()
    {
        var input = Fixture.SetItem(6, Fixture[7] with { DependsOn = [] }).SetItem(7, Fixture[6]);
        var result = ReduceDocumentRegressionSequence.Reduce(input);

        Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.InvalidOriginal));
        Assert.That(result.DependencyValidation.IsValid, Is.False);
        Assert.That(result.CandidateEvaluationCount, Is.Zero);
    }

    [Test]
    public void Reduce_RejectsObservationsOfADeletedDocument()
    {
        var input = Fixture.RemoveAt(5).Insert(6, Fixture[5]);
        var result = ReduceDocumentRegressionSequence.Reduce(input);

        Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.InvalidOriginal));
        Assert.That(result.DependencyValidation.Error, Does.Contain("existing document"));
    }

    [Test]
    public void Reduce_WithZeroBudget_RejectsConfiguration()
    {
        Assert.That(() => ReduceDocumentRegressionSequence.Reduce(Fixture, 0),
            Throws.TypeOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public void Reduce_ReportsDeterministicComparisonMetrics()
    {
        var result = ReduceDocumentRegressionSequence.Reduce(Fixture);
        var comparison = result.Comparison!;
        var repeated = ReduceDocumentRegressionSequence.Reduce(Fixture).Comparison!;

        Assert.Multiple(() =>
        {
            Assert.That(comparison.Error, Is.Null);
            Assert.That(comparison.OriginalStepIds, Is.EqualTo(Fixture.Select(step => step.Id)));
            Assert.That(comparison.RetainedStepIds, Is.EqualTo(Fixture.Select(step => step.Id).Except(result.RemovedStepIds)));
            Assert.That(comparison.RetainedStepIds, Is.EqualTo(repeated.RetainedStepIds));
            Assert.That(comparison.RemovedStepCount, Is.EqualTo(2));
            Assert.That(comparison.ReductionPercentage, Is.EqualTo(25m));
            Assert.That(comparison.RequiredAssertionIds, Is.EqualTo(result.RetainedFunctionalAssertions));
            Assert.That(comparison.MissingRequiredAssertionIds, Is.Empty);
            Assert.That(comparison.AssertionRetentionPercentage, Is.EqualTo(100m));
            Assert.That(comparison.PreservesStepOrder, Is.True);
            Assert.That(comparison.BudgetUtilizationPercentage, Is.EqualTo(2m));
        });
    }

    [TestCase(100, RegressionReductionTermination.Reduced, 25, 2)]
    [TestCase(1, RegressionReductionTermination.EvaluationBudgetExhausted, 12.5, 100)]
    public void Reduce_ReportsBudgetAndLastRetainedSequence(
        int budget, RegressionReductionTermination reason, double reduction, int utilization)
    {
        var result = ReduceDocumentRegressionSequence.Reduce(Fixture, budget);

        Assert.Multiple(() =>
        {
            Assert.That(result.TerminationReason, Is.EqualTo(reason));
            Assert.That(result.Comparison!.Error, Is.Null);
            Assert.That(result.Comparison.ReductionPercentage, Is.EqualTo((decimal)reduction));
            Assert.That(result.Comparison.BudgetUtilizationPercentage, Is.EqualTo(utilization));
        });
    }

    [Test]
    public void Reduce_WhenThereAreNoObservations_ReportsNoReduction()
    {
        var result = ReduceDocumentRegressionSequence.Reduce(Fixture.RemoveAt(5).RemoveAt(2));

        Assert.Multiple(() =>
        {
            Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.Irreducible));
            Assert.That(result.Comparison!.Error, Is.Null);
            Assert.That(result.Comparison.ReductionPercentage, Is.Zero);
            Assert.That(result.Comparison.BudgetUtilizationPercentage, Is.Zero);
            Assert.That(result.EvaluationBudgetExhausted, Is.False);
        });
    }

    [Test]
    public void Compare_WhenAssertionIsMissing_ReportsItsIdentifier()
    {
        var result = RegressionSequenceComparison.Compare(Fixture, Fixture.RemoveAt(7), 1, 100,
            RegressionReductionTermination.Reduced);

        Assert.Multiple(() =>
        {
            Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.InvalidComparison));
            Assert.That(result.Comparison!.MissingRequiredAssertionIds, Is.EqualTo(new[] { "verify-absence" }));
            Assert.That(result.Comparison.AssertionRetentionPercentage, Is.EqualTo(200m / 3));
            Assert.That(result.DependencyValidation.IsValid, Is.False);
        });
    }

    [Test]
    public void Compare_WhenIndependentObservationMoves_RejectsOrderEvenWithValidDependencies()
    {
        var reordered = Fixture.RemoveAt(2).Insert(1, Fixture[2]);
        var result = RegressionSequenceComparison.Compare(Fixture, reordered, 0, 100,
            RegressionReductionTermination.Irreducible);

        Assert.Multiple(() =>
        {
            Assert.That(result.DependencyValidation.IsValid, Is.True);
            Assert.That(result.Comparison!.PreservesStepOrder, Is.False);
            Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.InvalidComparison));
        });
    }

    [Test]
    public void Compare_WhenCandidateChangesIdentifiersOrDefinitions_RejectsComparison()
    {
        var renamed = Fixture.SetItem(2, Fixture[2] with { Id = "new-observation" });
        var redefined = Fixture.SetItem(2, Fixture[2] with { DependsOn = [] });
        var duplicated = Fixture.SetItem(2, Fixture[2] with { Id = Fixture[5].Id });

        foreach (var candidate in new[] { renamed, redefined, duplicated })
        {
            var result = RegressionSequenceComparison.Compare(Fixture, candidate, 0, 100,
                RegressionReductionTermination.Irreducible);

            Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.InvalidComparison));
            Assert.That(result.Comparison!.Error, Is.Not.Null);
        }
    }

    [TestCase(101, 100, RegressionReductionTermination.Irreducible)]
    [TestCase(-1, 100, RegressionReductionTermination.Irreducible)]
    [TestCase(0, 0, RegressionReductionTermination.Irreducible)]
    [TestCase(99, 100, RegressionReductionTermination.EvaluationBudgetExhausted)]
    [TestCase(1, 100, RegressionReductionTermination.Reduced)]
    public void Compare_WhenEvaluationMetadataIsInconsistent_RejectsComparison(
        int evaluations, int budget, RegressionReductionTermination reason)
    {
        var result = RegressionSequenceComparison.Compare(Fixture, Fixture, evaluations, budget, reason);

        Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.InvalidComparison));
        if (budget <= 0 || evaluations < 0 || evaluations > budget)
            Assert.That(result.Comparison!.BudgetUtilizationPercentage, Is.Null);
    }

    [Test]
    public void Reduce_WhenSequenceIsEmpty_ReportsUndefinedPercentages()
    {
        var result = ReduceDocumentRegressionSequence.Reduce([]);

        Assert.Multiple(() =>
        {
            Assert.That(result.TerminationReason, Is.EqualTo(RegressionReductionTermination.InvalidOriginal));
            Assert.That(result.Comparison!.ReductionPercentage, Is.Null);
            Assert.That(result.Comparison.AssertionRetentionPercentage, Is.Null);
            Assert.That(result.Comparison.BudgetUtilizationPercentage, Is.Zero);
        });
    }
}
