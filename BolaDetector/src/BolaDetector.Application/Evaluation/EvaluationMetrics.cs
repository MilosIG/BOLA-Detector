using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed record EvaluationScore(FindingVerdict Expected, FindingVerdict? Actual, bool? UnderlyingViolation);
public sealed record EvaluationTotals(int Planned, int Classified, int Correct, int Incorrect, int Failed,
    int Definitive, int Inconclusive, double? ExactAccuracy, double? CompletionRate, double? OverallSuccessRate,
    double? VerificationCoverage, double? InconclusiveRate);
public sealed record ConfusionCell(FindingVerdict Expected, FindingVerdict Actual, int Count);
public sealed record VerdictMetrics(FindingVerdict Verdict, int Support, int Predicted, double? Precision, double? Recall, double? F1);
public sealed record MacroVerdictMetrics(double? Precision, double? Recall, double? F1);
public sealed record BinaryEvaluation(int Eligible, int UnknownGroundTruth, int TruePositive, int FalsePositive,
    int TrueNegative, int FalseNegative, int Abstained, int Unclassified, double? DecisiveCoverage,
    double? DecisiveAccuracy, double? ConfirmedPrecision, double? DecisiveRecall, double? ConfirmedRecallAllKnownPositives);
public sealed record EvaluationMetrics(EvaluationTotals Totals, ImmutableArray<ConfusionCell> ConfusionMatrix,
    ImmutableArray<VerdictMetrics> PerVerdict, MacroVerdictMetrics Macro, BinaryEvaluation Binary);

public static class CalculateEvaluationMetrics
{
    public static EvaluationMetrics Calculate(ImmutableArray<EvaluationScore> scores)
    {
        var verdicts = Enum.GetValues<FindingVerdict>();
        var matrix = (from expected in verdicts
                      from actual in verdicts
                      select new ConfusionCell(expected, actual, scores.Count(item => item.Expected == expected && item.Actual == actual)))
            .ToImmutableArray();
        var perClass = verdicts.Select(verdict =>
        {
            var support = matrix.Where(cell => cell.Expected == verdict).Sum(cell => cell.Count);
            var predicted = matrix.Where(cell => cell.Actual == verdict).Sum(cell => cell.Count);
            var tp = matrix.Single(cell => cell.Expected == verdict && cell.Actual == verdict).Count;
            return new VerdictMetrics(verdict, support, predicted, Rate(tp, predicted), Rate(tp, support),
                Rate(2d * tp, support + (double)predicted));
        }).ToImmutableArray();
        var macro = new MacroVerdictMetrics(perClass.Average(item => item.Precision),
            perClass.Average(item => item.Recall), perClass.Average(item => item.F1));
        return new(Summarize(scores), matrix, perClass, macro, CalculateBinary(scores));
    }

    public static EvaluationTotals Summarize(ImmutableArray<EvaluationScore> scores)
    {
        var classified = scores.Count(item => item.Actual.HasValue);
        var correct = scores.Count(item => item.Actual == item.Expected);
        var definitive = scores.Count(item => item.Actual is FindingVerdict.ConfirmedViolation or FindingVerdict.NoViolationObserved);
        var inconclusive = classified - definitive;
        return new(scores.Length, classified, correct, classified - correct, scores.Length - classified,
            definitive, inconclusive, Rate(correct, classified), Rate(classified, scores.Length), Rate(correct, scores.Length),
            Rate(definitive, classified), Rate(inconclusive, classified));
    }

    private static BinaryEvaluation CalculateBinary(ImmutableArray<EvaluationScore> scores)
    {
        var known = scores.Where(item => item.UnderlyingViolation.HasValue).ToArray();
        var positive = known.Count(item => item.UnderlyingViolation == true);
        var tp = known.Count(item => item.UnderlyingViolation == true && item.Actual == FindingVerdict.ConfirmedViolation);
        var fp = known.Count(item => item.UnderlyingViolation == false && item.Actual == FindingVerdict.ConfirmedViolation);
        var tn = known.Count(item => item.UnderlyingViolation == false && item.Actual == FindingVerdict.NoViolationObserved);
        var fn = known.Count(item => item.UnderlyingViolation == true && item.Actual == FindingVerdict.NoViolationObserved);
        var abstained = known.Count(item => item.Actual is FindingVerdict.PotentialViolation or FindingVerdict.LimitedVerification);
        var unclassified = known.Count(item => !item.Actual.HasValue);
        var decisive = tp + fp + tn + fn;
        return new(known.Length, scores.Length - known.Length, tp, fp, tn, fn, abstained, unclassified,
            Rate(decisive, known.Length), Rate(tp + tn, decisive), Rate(tp, tp + fp), Rate(tp, tp + fn), Rate(tp, positive));
    }

    private static double? Rate(double numerator, double denominator) => denominator == 0 ? null : numerator / denominator;
}
