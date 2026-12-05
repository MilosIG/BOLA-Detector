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
        output.WriteLine("Offline synthetic document lifecycle regression");
        output.WriteLine($"Steps: {result.OriginalStepCount} -> {result.RemainingStepCount}");
        output.WriteLine($"Removed: {string.Join(", ", result.RemovedStepIds)}");
        output.WriteLine($"Retained assertions: {string.Join(", ", result.RetainedFunctionalAssertions)}");
        output.WriteLine($"Dependency validation: {result.DependencyValidation.IsValid}");
        output.WriteLine($"Candidate evaluations: {result.CandidateEvaluationCount}/{result.MaximumCandidateEvaluations}");
        output.WriteLine($"Termination: {result.TerminationReason}");
        output.WriteLine($"Evaluation budget exhausted: {result.EvaluationBudgetExhausted}");
        return result.DependencyValidation.IsValid ? 0 : 1;
    }
}
