using System.Collections.Immutable;

namespace BolaDetector.Application;

public sealed class RegressionSequenceComparison
{
    private RegressionSequenceComparison(
        ImmutableArray<string> originalStepIds,
        ImmutableArray<string> retainedStepIds,
        int removedStepCount,
        decimal? reductionPercentage,
        ImmutableArray<string> requiredAssertionIds,
        ImmutableArray<string> missingRequiredAssertionIds,
        bool preservesStepOrder,
        decimal? assertionRetentionPercentage,
        decimal? budgetUtilizationPercentage,
        string? error)
    {
        OriginalStepIds = originalStepIds;
        RetainedStepIds = retainedStepIds;
        RemovedStepCount = removedStepCount;
        ReductionPercentage = reductionPercentage;
        RequiredAssertionIds = requiredAssertionIds;
        MissingRequiredAssertionIds = missingRequiredAssertionIds;
        PreservesStepOrder = preservesStepOrder;
        AssertionRetentionPercentage = assertionRetentionPercentage;
        BudgetUtilizationPercentage = budgetUtilizationPercentage;
        Error = error;
    }

    public ImmutableArray<string> OriginalStepIds { get; }
    public ImmutableArray<string> RetainedStepIds { get; }
    public int RemovedStepCount { get; }
    public decimal? ReductionPercentage { get; }
    public ImmutableArray<string> RequiredAssertionIds { get; }
    public ImmutableArray<string> MissingRequiredAssertionIds { get; }
    public bool PreservesStepOrder { get; }
    public decimal? AssertionRetentionPercentage { get; }
    public decimal? BudgetUtilizationPercentage { get; }
    public string? Error { get; }

    public static RegressionSequenceReductionResult Compare(
        ImmutableArray<DocumentRegressionStep> original,
        ImmutableArray<DocumentRegressionStep> retained,
        int candidateEvaluationCount,
        int maximumCandidateEvaluations,
        RegressionReductionTermination terminationReason)
    {
        if (original.IsDefault || retained.IsDefault)
            throw new ArgumentException("Initialize both sequences before comparison.");

        var originalIds = StepIds(original);
        var retainedIds = StepIds(retained);
        var originalSet = originalIds.ToHashSet(StringComparer.Ordinal);
        var retainedSet = retainedIds.ToHashSet(StringComparer.Ordinal);
        var removedIds = originalIds.Where(id => !retainedSet.Contains(id)).ToImmutableArray();
        var partitionIsValid = originalSet.Count == original.Length && retainedSet.Count == retained.Length &&
            retainedSet.IsSubsetOf(originalSet);
        var preservesOrder = partitionIsValid && originalIds.Where(retainedSet.Contains).SequenceEqual(retainedIds);
        var originalValidation = ReduceDocumentRegressionSequence.Validate(original);
        var retainedValidation = ReduceDocumentRegressionSequence.Validate(retained);
        var requiredDefinitions = AssertionDefinitions(original);
        var requiredAssertions = requiredDefinitions.Select(assertion => assertion.Id).ToImmutableArray();
        var retainedAssertions = originalValidation.IsValid
            ? AssertionDefinitions(retained).Intersect(requiredDefinitions).Select(assertion => assertion.Id).ToImmutableArray() : [];
        var missingAssertions = requiredAssertions.Except(retainedAssertions, StringComparer.Ordinal).ToImmutableArray();
        var budgetIsValid = maximumCandidateEvaluations > 0 && candidateEvaluationCount >= 0 &&
            candidateEvaluationCount <= maximumCandidateEvaluations;

        var error = ValidateComparison();
        var outcome = error is null ? terminationReason
            : !originalValidation.IsValid && terminationReason == RegressionReductionTermination.InvalidOriginal
                ? RegressionReductionTermination.InvalidOriginal
                : RegressionReductionTermination.InvalidComparison;

        return new(original.Length, retained.Length, removedIds, retainedAssertions, retainedValidation,
            candidateEvaluationCount, outcome, maximumCandidateEvaluations)
        {
            Comparison = new(originalIds, retainedIds, removedIds.Length,
                partitionIsValid ? Percentage(removedIds.Length, original.Length) : null,
                requiredAssertions, missingAssertions, preservesOrder,
                originalValidation.IsValid ? Percentage(retainedAssertions.Length, requiredAssertions.Length) : null,
                budgetIsValid ? Percentage(candidateEvaluationCount, maximumCandidateEvaluations) : null, error)
        };

        string? ValidateComparison()
        {
            if (!originalValidation.IsValid)
                return originalValidation.Error;
            if (!partitionIsValid)
                return "Retained and removed step identifiers must partition the original sequence.";
            if (!preservesOrder)
                return "Retained steps must preserve their original relative order.";
            if (!missingAssertions.IsEmpty)
                return "The retained sequence is missing required assertion definitions.";
            if (!retainedValidation.IsValid)
                return retainedValidation.Error;
            if (!original.Where(step => retainedSet.Contains(step.Id)).Zip(retained).All(pair =>
                pair.First.Operation == pair.Second.Operation && pair.First.DependsOn.SequenceEqual(pair.Second.DependsOn)))
                return "Retained step definitions must match the original.";
            if (!budgetIsValid)
                return "Candidate evaluation count must be within a positive budget.";

            var terminationMatches = terminationReason switch
            {
                RegressionReductionTermination.Reduced => removedIds.Length > 0 && candidateEvaluationCount > 0,
                RegressionReductionTermination.Irreducible => removedIds.IsEmpty,
                RegressionReductionTermination.EvaluationBudgetExhausted => candidateEvaluationCount == maximumCandidateEvaluations,
                _ => false
            };
            return terminationMatches ? null : "Termination reason does not match the comparison.";
        }
    }

    private static ImmutableArray<string> StepIds(ImmutableArray<DocumentRegressionStep> steps) =>
        [.. steps.Where(step => step is not null && !string.IsNullOrWhiteSpace(step.Id)).Select(step => step.Id)];

    private static ImmutableArray<(string Id, DocumentRegressionOperation Operation)> AssertionDefinitions(
        ImmutableArray<DocumentRegressionStep> steps) =>
        [.. steps.Where(step => step is not null && !string.IsNullOrWhiteSpace(step.Id) &&
            (step.Operation is DocumentRegressionOperation.VerifyCreated or DocumentRegressionOperation.VerifyUpdated
                or DocumentRegressionOperation.VerifyAbsent)).Select(step => (step.Id, step.Operation))];

    private static decimal? Percentage(int numerator, int denominator) =>
        denominator == 0 ? null : 100m * numerator / denominator;
}
