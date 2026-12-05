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
}
