using System.Collections.Immutable;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using static BolaDetector.Application.DocumentRegressionOperation;

namespace BolaDetector.Demo;

internal static class RegressionSequenceReductionDemo
{
    public static int Run(TextWriter output, bool validateExecution)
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
        var validation = validateExecution
            ? new ValidateDocumentRegressionSequence(new InMemoryDocumentRegressionExecutor()).Validate(fixture)
            : null;
        var result = validation?.Reduction ?? ReduceDocumentRegressionSequence.Reduce(fixture);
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
        output.WriteLine(validateExecution
            ? "Structural assertion counts describe definitions."
            : "Assertion counts describe definitions. This command executes zero assertions.");
        output.WriteLine($"Dependencies: {(result.DependencyValidation.IsValid ? "Valid" : "Invalid")}");
        output.WriteLine($"Step ordering: {(comparison.PreservesStepOrder ? "Preserved" : "Invalid")}");
        output.WriteLine($"Candidate evaluations: {result.CandidateEvaluationCount}/{result.MaximumCandidateEvaluations}");
        output.WriteLine($"Budget utilization: {Percentage(comparison.BudgetUtilizationPercentage)}");
        output.WriteLine($"Termination: {result.TerminationReason}");
        output.WriteLine($"Evaluation budget exhausted: {result.EvaluationBudgetExhausted}");
        if (comparison.Error is { } error)
            output.WriteLine($"Comparison error: {error}");
        if (validation is null)
            return comparison.Error is null ? 0 : 1;

        output.WriteLine("Functional execution in isolated synthetic document stores");
        output.WriteLine($"Original executed assertions: {validation.OriginalExecution?.Observations.Length ?? 0}");
        output.WriteLine($"Reduced executed assertions: {validation.ReducedExecution?.Observations.Length ?? 0}");
        foreach (var assertion in validation.Assertions)
            output.WriteLine($"{assertion.StepId}: expected {assertion.Expected}, original {assertion.OriginalOutcome} ({assertion.OriginalState}), reduced {assertion.ReducedOutcome} ({assertion.ReducedState})");
        output.WriteLine($"Original execution: {ExecutionStatus(validation.OriginalExecution)}");
        output.WriteLine($"Reduced execution: {ExecutionStatus(validation.ReducedExecution)}");
        output.WriteLine($"Original cleanup: {validation.OriginalExecution?.Cleanup.ToString() ?? "Unavailable"}");
        output.WriteLine($"Reduced cleanup: {validation.ReducedExecution?.Cleanup.ToString() ?? "Unavailable"}");
        output.WriteLine($"Functional equivalence: {validation.Assessment}");
        foreach (var diagnostic in validation.Diagnostics)
            output.WriteLine(diagnostic);
        return validation.Assessment == RegressionFunctionalAssessment.Equivalent ? 0 : 1;
    }

    private static string ExecutionStatus(RegressionSequenceExecution? execution) =>
        execution is null ? "Unavailable" : execution.Completed ? "Completed" : "Failed";

    private static string Ids(ImmutableArray<string> ids) => ids.IsEmpty ? "none" : string.Join(", ", ids);

    private static string Percentage(decimal? value) =>
        value is { } percent ? FormattableString.Invariant($"{percent:0.##}%") : "n/a";
}
