using System.Collections.Immutable;
using static BolaDetector.Application.DocumentRegressionOperation;

namespace BolaDetector.Application;

public enum RegressionDocumentState { Absent, Created, Updated }
public enum RegressionAssertionOutcome { Passed, Failed, Missing, Skipped, Unavailable }
public enum RegressionFunctionalAssessment { Equivalent, Different, Incomplete, InvalidInput }

public sealed record RegressionAssertionObservation(string StepId, RegressionDocumentState? State);

public sealed record RegressionSequenceExecution(
    Guid? DocumentId,
    ImmutableArray<RegressionAssertionObservation> Observations,
    ResourceCleanupStatus Cleanup,
    string? Error)
{
    public bool Completed => Error is null;
}

public interface IDocumentRegressionExecutor
{
    // Each call starts with an empty store and returns execution and cleanup outcomes independently.
    RegressionSequenceExecution Execute(ImmutableArray<DocumentRegressionStep> steps);
}

public sealed record RegressionAssertionComparison(
    string StepId, RegressionDocumentState Expected,
    RegressionDocumentState? OriginalState, RegressionAssertionOutcome OriginalOutcome,
    RegressionDocumentState? ReducedState, RegressionAssertionOutcome ReducedOutcome);

public sealed record RegressionSequenceValidationResult(
    ImmutableArray<DocumentRegressionStep> Original,
    ImmutableArray<DocumentRegressionStep> Reduced,
    RegressionSequenceReductionResult Reduction,
    RegressionSequenceExecution? OriginalExecution,
    RegressionSequenceExecution? ReducedExecution,
    ImmutableArray<RegressionAssertionComparison> Assertions,
    RegressionFunctionalAssessment Assessment,
    ImmutableArray<string> Diagnostics)
{
    public string Scope => "One synthetic in-memory document lifecycle per execution.";
}

public sealed class ValidateDocumentRegressionSequence(IDocumentRegressionExecutor executor)
{
    public RegressionSequenceValidationResult Validate(
        ImmutableArray<DocumentRegressionStep> original, int maximumCandidateEvaluations = 100)
    {
        var reduction = ReduceDocumentRegressionSequence.Reduce(original, maximumCandidateEvaluations);
        var comparison = reduction.Comparison!;
        if (comparison.Error is { } error)
            return new(original, [], reduction, null, null, [], RegressionFunctionalAssessment.InvalidInput, [error]);

        var retainedIds = comparison.RetainedStepIds.ToHashSet(StringComparer.Ordinal);
        var requiredIds = comparison.RequiredAssertionIds.ToHashSet(StringComparer.Ordinal);
        ImmutableArray<DocumentRegressionStep> reduced = [.. original.Where(step => retainedIds.Contains(step.Id))];
        var originalExecution = executor.Execute(original);
        var reducedExecution = executor.Execute(reduced);

        var diagnostics = ImmutableArray.CreateBuilder<string>();
        var originalTraceValid = CheckExecution("Original", originalExecution);
        var reducedTraceValid = CheckExecution("Reduced", reducedExecution);
        var assertions = original.Where(step => requiredIds.Contains(step.Id))
            .Select(step => CompareAssertion(step,
                originalTraceValid ? originalExecution : null, reducedTraceValid ? reducedExecution : null)).ToImmutableArray();
        foreach (var assertion in assertions)
        {
            if (assertion.OriginalOutcome != RegressionAssertionOutcome.Passed ||
                assertion.ReducedOutcome != RegressionAssertionOutcome.Passed)
                diagnostics.Add($"Assertion '{assertion.StepId}' returned {assertion.OriginalOutcome} and {assertion.ReducedOutcome}.");
        }

        var assessment = RegressionFunctionalAssessment.Incomplete;
        if (diagnostics.Count == 0)
            assessment = RegressionFunctionalAssessment.Equivalent;
        else if (ExecutionSucceeded(originalExecution) && ExecutionSucceeded(reducedExecution) &&
            assertions.All(assertion => assertion.OriginalState.HasValue && assertion.ReducedState.HasValue) &&
            assertions.Any(assertion => assertion.OriginalState != assertion.ReducedState))
            assessment = RegressionFunctionalAssessment.Different;

        return new(original, reduced, reduction, originalExecution, reducedExecution, assertions, assessment, diagnostics.ToImmutable());

        bool CheckExecution(string name, RegressionSequenceExecution execution)
        {
            if (execution.Error is { } executionError)
                diagnostics.Add($"{name} execution failed. {executionError}");
            if (!CleanupSucceeded(execution.Cleanup))
                diagnostics.Add($"{name} cleanup returned {execution.Cleanup}.");
            if (ObservationsMatchAssertionOrder(execution.Observations, comparison.RequiredAssertionIds))
                return true;

            diagnostics.Add($"{name} assertion observations are unavailable or do not match the declared assertion order.");
            return false;
        }
    }

    internal static bool ObservationsMatchAssertionOrder(ImmutableArray<RegressionAssertionObservation> observations,
        ImmutableArray<string> requiredIds)
    {
        if (observations.IsDefault || observations.Any(observation => observation is null))
            return false;

        var observedIds = observations.Select(observation => observation.StepId).ToHashSet(StringComparer.Ordinal);
        return requiredIds.Where(observedIds.Contains).SequenceEqual(observations.Select(observation => observation.StepId));
    }

    private static bool ExecutionSucceeded(RegressionSequenceExecution execution) =>
        execution.Completed && CleanupSucceeded(execution.Cleanup);

    private static bool CleanupSucceeded(ResourceCleanupStatus cleanup) =>
        cleanup is ResourceCleanupStatus.NotRequired or ResourceCleanupStatus.Completed;

    internal static RegressionAssertionComparison CompareAssertion(
        DocumentRegressionStep step, RegressionSequenceExecution? original, RegressionSequenceExecution? reduced)
    {
        var expected = step.Operation switch
        {
            VerifyCreated => RegressionDocumentState.Created,
            VerifyUpdated => RegressionDocumentState.Updated,
            VerifyAbsent => RegressionDocumentState.Absent,
            _ => throw new InvalidOperationException("Expected a required document assertion.")
        };
        var (originalState, originalOutcome) = Assess(original);
        var (reducedState, reducedOutcome) = Assess(reduced);
        return new(step.Id, expected, originalState, originalOutcome, reducedState, reducedOutcome);

        (RegressionDocumentState?, RegressionAssertionOutcome) Assess(RegressionSequenceExecution? execution)
        {
            if (execution is null)
                return (null, RegressionAssertionOutcome.Unavailable);

            var observation = execution.Observations.FirstOrDefault(item => item.StepId == step.Id);
            return observation switch
            {
                null => (null, execution.Completed ? RegressionAssertionOutcome.Missing : RegressionAssertionOutcome.Skipped),
                { State: { } state } when Enum.IsDefined(state) =>
                    (state, state == expected ? RegressionAssertionOutcome.Passed : RegressionAssertionOutcome.Failed),
                _ => (null, RegressionAssertionOutcome.Unavailable)
            };
        }
    }
}
