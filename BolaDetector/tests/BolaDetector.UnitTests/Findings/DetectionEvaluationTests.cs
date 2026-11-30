using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using NUnit.Framework;
using Verdict = BolaDetector.Domain.FindingVerdict;

namespace BolaDetector.UnitTests;

public class DetectionEvaluationTests
{
    [Test]
    public void Metrics_CalculateImperfectFourClassAndBinaryResults()
    {
        var metrics = CalculateEvaluationMetrics.Calculate(
        [
            new(Verdict.ConfirmedViolation, Verdict.ConfirmedViolation, true),
            new(Verdict.ConfirmedViolation, Verdict.NoViolationObserved, true),
            new(Verdict.NoViolationObserved, Verdict.ConfirmedViolation, false),
            new(Verdict.NoViolationObserved, Verdict.NoViolationObserved, false),
            new(Verdict.PotentialViolation, Verdict.PotentialViolation, null),
            new(Verdict.LimitedVerification, Verdict.LimitedVerification, true),
            new(Verdict.LimitedVerification, null, false),
            new(Verdict.NoViolationObserved, Verdict.LimitedVerification, false)
        ]);

        Assert.That(metrics.Totals.Classified, Is.EqualTo(7));
        Assert.That(metrics.Totals.Correct, Is.EqualTo(4));
        Assert.That(metrics.Totals.Incorrect, Is.EqualTo(3));
        Assert.That(metrics.Totals.Failed, Is.EqualTo(1));
        AssertRate(metrics.Totals.ExactAccuracy, 4d / 7);
        AssertRate(metrics.Totals.CompletionRate, 7d / 8);
        AssertRate(metrics.Totals.OverallSuccessRate, 0.5);
        AssertRate(metrics.Totals.VerificationCoverage, 4d / 7);
        AssertRate(metrics.Totals.InconclusiveRate, 3d / 7);
        Assert.That(metrics.ConfusionMatrix, Has.Length.EqualTo(16));
        Assert.That(metrics.ConfusionMatrix.Sum(cell => cell.Count), Is.EqualTo(7));
        Assert.That(metrics.ConfusionMatrix.Where(cell => cell.Expected == cell.Actual).Sum(cell => cell.Count), Is.EqualTo(4));
        Assert.That(metrics.ConfusionMatrix.Single(cell => cell.Expected == Verdict.NoViolationObserved &&
            cell.Actual == Verdict.LimitedVerification).Count, Is.EqualTo(1));
        var noViolation = metrics.PerVerdict.Single(item => item.Verdict == Verdict.NoViolationObserved);
        AssertRate(noViolation.Precision, 0.5);
        AssertRate(noViolation.Recall, 1d / 3);
        AssertRate(noViolation.F1, 0.4);
        AssertRate(metrics.Macro.Precision, 5d / 8);
        AssertRate(metrics.Macro.Recall, 17d / 24);
        AssertRate(metrics.Macro.F1, 77d / 120);
        var binary = metrics.Binary;
        Assert.That((binary.TruePositive, binary.FalsePositive, binary.TrueNegative, binary.FalseNegative), Is.EqualTo((1, 1, 1, 1)));
        Assert.That((binary.Eligible, binary.UnknownGroundTruth, binary.Abstained, binary.Unclassified), Is.EqualTo((7, 1, 2, 1)));
        AssertRate(binary.DecisiveCoverage, 4d / 7);
        AssertRate(binary.ConfirmedRecallAllKnownPositives, 1d / 3);
    }

    [Test]
    public void Metrics_KeepUndefinedDenominatorsAndZeroSupportExplicit()
    {
        var empty = CalculateEvaluationMetrics.Calculate([]);
        Assert.That(empty.Totals.ExactAccuracy, Is.Null);
        Assert.That(empty.Totals.CompletionRate, Is.Null);
        Assert.That(empty.Macro.F1, Is.Null);
        Assert.That(empty.Binary.DecisiveCoverage, Is.Null);
        var one = CalculateEvaluationMetrics.Calculate([new(Verdict.NoViolationObserved, Verdict.PotentialViolation, null)]);
        var unpredicted = one.PerVerdict.Single(item => item.Verdict == Verdict.NoViolationObserved);
        Assert.That(unpredicted.Precision, Is.Null);
        AssertRate(unpredicted.Recall, 0);
        AssertRate(unpredicted.F1, 0);
        var unsupported = one.PerVerdict.Single(item => item.Verdict == Verdict.ConfirmedViolation);
        Assert.That(unsupported.Support, Is.Zero);
        Assert.That(unsupported.Recall, Is.Null);
        Assert.That(unsupported.F1, Is.Null);
    }

    [Test]
    public void Run_PreservesOrderingAndSeparatesMismatchFromUnavailableLifecycle()
    {
        var read = ReadCase();
        var unavailable = new EvaluationCase("unavailable", "Missing fixture server", AssessmentOperation.Delete,
            AssessmentSource.AuthorizedHttpLifecycle, "lifecycle",
            new(Verdict.NoViolationObserved, true, false, true, "The authored owner lifecycle should verify absence."));
        var dataset = new EvaluationDataset("fixture", 1, [read, unavailable]);
        var runner = Runner();

        var first = runner.Execute("run", dataset);
        var second = runner.Execute("run", dataset);

        Assert.That(first.Cases.Select(item => item.Id), Is.EqualTo(new[] { "read", "unavailable" }));
        Assert.That(first.Mismatches, Is.EqualTo(new[] { "read" }));
        Assert.That(first.Cases[1].Failure, Is.EqualTo("LifecycleUnavailable"));
        Assert.That(first.Cases[1].VerdictMatches, Is.Null);
        Assert.That(first.Succeeded, Is.False);
        Assert.That(first.Metrics.Totals, Is.EqualTo(second.Metrics.Totals));
        Assert.That(first.Groups, Is.EqualTo(second.Groups));
        Assert.That(first.Groups.Where(item => item.Dimension == "operation").Select(item => item.Key),
            Is.EqualTo(new[] { "Delete", "Read" }));
        Assert.That(first.Groups.Where(item => item.Dimension == "source").Select(item => item.Key),
            Is.EqualTo(new[] { "AuthorizedHttpLifecycle", "Synthetic" }));
        Assert.That(first.AssessmentCounts.Sum(item => item.Count), Is.EqualTo(1));
    }

    [TestCase("empty")]
    [TestCase("duplicate")]
    [TestCase("version")]
    [TestCase("operation")]
    [TestCase("source")]
    [TestCase("truth")]
    public void Run_RejectsInvalidDatasetDefinitions(string fault)
    {
        var valid = ReadCase();
        var dataset = new EvaluationDataset("fixture", 1, [valid]);
        dataset = fault switch
        {
            "empty" => dataset with { Cases = [] },
            "duplicate" => dataset with { Cases = [valid, valid] },
            "version" => dataset with { Version = 0 },
            "operation" => dataset with { Cases = [valid with { Operation = (AssessmentOperation)999 }] },
            "source" => dataset with { Cases = [valid with { Source = AssessmentSource.AuthorizedHttpLifecycle }] },
            _ => dataset with { Cases = [valid with { GroundTruth = valid.GroundTruth with { Verdict = (Verdict)999 } }] }
        };
        Assert.Throws<ArgumentException>(() => Runner().Execute("run", dataset));
    }

    private static EvaluationCase ReadCase() => new("read", "Known mismatch", AssessmentOperation.Read, AssessmentSource.Synthetic,
        "read", new(Verdict.ConfirmedViolation, true, null, true, "Deliberately different expected label for runner verification."),
        Read: new(true, 200, true, true));

    private static RunDetectionEvaluation Runner()
    {
        var oracle = new AuthorizationOracle();
        return new(new(new(oracle, new JsonRecordedWriteEvidencePreparer()), new(oracle)));
    }

    private static void AssertRate(double? value, double expected) =>
        Assert.That(value, Is.EqualTo(expected).Within(0.00000001));
}
