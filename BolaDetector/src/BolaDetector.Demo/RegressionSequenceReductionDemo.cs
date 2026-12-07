using System.Collections.Immutable;
using BolaDetector.Application;
using static BolaDetector.Application.DocumentRegressionOperation;

namespace BolaDetector.Demo;

internal static class RegressionSequenceReductionDemo
{
    public static int Run(TextWriter output)
    {
        ImmutableArray<DocumentRegressionStep> fixture =
        [
            new("create-document", Create, []),
            new("verify-created", VerifyCreated, ["create-document"]),
            new("observe-created", Observe, ["create-document"]),
            new("update-document", Update, ["verify-created"]),
            new("verify-updated", VerifyUpdated, ["update-document"]),
            new("observe-updated", Observe, ["update-document"]),
            new("delete-document", Delete, ["verify-updated"]),
            new("verify-absent", VerifyAbsent, ["delete-document"])
        ];
        var result = ReduceDocumentRegressionSequence.Reduce(fixture);
        var comparison = result.Comparison!;
        output.WriteLine("Offline structural comparison of a synthetic functional regression sequence");
        output.WriteLine($"Original steps: {result.OriginalStepCount} ({Ids(comparison.OriginalStepIds)})");
        output.WriteLine($"Reduced steps: {result.RemainingStepCount} ({Ids(comparison.RetainedStepIds)})");
        output.WriteLine($"Removed steps: {comparison.RemovedStepCount} ({Ids(result.RemovedStepIds)})");
        output.WriteLine($"Reduction: {Percentage(comparison.ReductionPercentage)}");
        output.WriteLine($"Required assertions: {comparison.RequiredAssertionIds.Length} ({Ids(comparison.RequiredAssertionIds)})");
        output.WriteLine($"Retained required assertions: {result.RetainedFunctionalAssertions.Length} ({Ids(result.RetainedFunctionalAssertions)})");
        output.WriteLine($"Missing required assertions: {comparison.MissingRequiredAssertionIds.Length} ({Ids(comparison.MissingRequiredAssertionIds)})");
        output.WriteLine($"Assertion retention: {Percentage(comparison.AssertionRetentionPercentage)}");
        output.WriteLine("Assertion counts describe definitions. This command executes zero assertions.");
        output.WriteLine($"Dependencies: {(result.DependencyValidation.IsValid ? "Valid" : "Invalid")}");
        output.WriteLine($"Step ordering: {(comparison.PreservesStepOrder ? "Preserved" : "Invalid")}");
        output.WriteLine($"Candidate evaluations: {result.CandidateEvaluationCount}/{result.MaximumCandidateEvaluations}");
        output.WriteLine($"Budget utilization: {Percentage(comparison.BudgetUtilizationPercentage)}");
        output.WriteLine($"Termination: {result.TerminationReason}");
        output.WriteLine($"Evaluation budget exhausted: {result.EvaluationBudgetExhausted}");
        if (comparison.Error is { } error)
            output.WriteLine($"Comparison error: {error}");
        return comparison.Error is null ? 0 : 1;
    }

    private static string Ids(ImmutableArray<string> ids) => ids.IsEmpty ? "none" : string.Join(", ", ids);

    private static string Percentage(decimal? value) =>
        value is { } percent ? FormattableString.Invariant($"{percent:0.##}%") : "n/a";
}
