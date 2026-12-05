using System.Collections.Immutable;

namespace BolaDetector.Application;

public enum DocumentRegressionOperation { Create, VerifyCreated, Update, VerifyUpdated, Delete, VerifyAbsent, Observe }
public enum RegressionReductionTermination { Reduced, Irreducible, InvalidOriginal, EvaluationBudgetExhausted }

public sealed record DocumentRegressionStep(string Id, DocumentRegressionOperation Operation, ImmutableArray<string> DependsOn);

public sealed record RegressionDependencyValidation(SequenceDependencyGraph? Graph, string? Error)
{
    public bool IsValid => Graph is not null && Error is null;
}

public sealed record RegressionSequenceReductionResult(
    int OriginalStepCount,
    int RemainingStepCount,
    ImmutableArray<string> RemovedStepIds,
    ImmutableArray<string> RetainedFunctionalAssertions,
    RegressionDependencyValidation DependencyValidation,
    int CandidateEvaluationCount,
    RegressionReductionTermination TerminationReason,
    int MaximumCandidateEvaluations)
{
    public bool EvaluationBudgetExhausted => TerminationReason == RegressionReductionTermination.EvaluationBudgetExhausted;
}

public static class ReduceDocumentRegressionSequence
{
    private static readonly ImmutableArray<DocumentRegressionOperation> RequiredLifecycle =
    [
        DocumentRegressionOperation.Create,
        DocumentRegressionOperation.VerifyCreated,
        DocumentRegressionOperation.Update,
        DocumentRegressionOperation.VerifyUpdated,
        DocumentRegressionOperation.Delete,
        DocumentRegressionOperation.VerifyAbsent
    ];

    public static RegressionSequenceReductionResult Reduce(
        ImmutableArray<DocumentRegressionStep> sequence, int maximumCandidateEvaluations = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCandidateEvaluations);
        if (sequence.IsDefault)
            throw new ArgumentException("Initialize the sequence before reduction.", nameof(sequence));

        var best = sequence;
        var validation = Validate(best);
        var evaluations = 0;
        if (!validation.IsValid)
            return Result(RegressionReductionTermination.InvalidOriginal);

        var originalIndices = sequence.Select((step, index) => (step.Id, index))
            .ToDictionary(entry => entry.Id, entry => entry.index, StringComparer.Ordinal);
        var evaluated = new HashSet<string>(StringComparer.Ordinal);
        var granularity = 2;

        while (true)
        {
            var optional = best.Where(step => step.Operation == DocumentRegressionOperation.Observe).ToArray();
            if (optional.Length == 0)
                break;

            var partitions = Math.Min(granularity, optional.Length);
            var accepted = false;
            for (var partition = 0; partition < partitions; partition++)
            {
                var start = (int)((long)partition * optional.Length / partitions);
                var end = (int)((long)(partition + 1) * optional.Length / partitions);
                var removed = optional[start..end].Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
                ImmutableArray<DocumentRegressionStep> candidate = [.. best.Where(step => !removed.Contains(step.Id))];
                var key = string.Join(",", candidate.Select(step => originalIndices[step.Id]));
                if (!evaluated.Add(key))
                    continue;
                if (evaluations == maximumCandidateEvaluations)
                    return Result(RegressionReductionTermination.EvaluationBudgetExhausted);

                evaluations++;
                var candidateValidation = Validate(candidate);
                if (!candidateValidation.IsValid)
                    continue;

                best = candidate;
                validation = candidateValidation;
                granularity = 2;
                accepted = true;
                break;
            }

            if (accepted)
                continue;
            if (partitions == optional.Length)
                break;

            granularity = partitions <= optional.Length / 2 ? partitions * 2 : optional.Length;
        }

        return Result(best.Length < sequence.Length
            ? RegressionReductionTermination.Reduced : RegressionReductionTermination.Irreducible);

        RegressionSequenceReductionResult Result(RegressionReductionTermination reason)
        {
            var retained = best.Where(step => step is not null).Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
            return new(sequence.Length, best.Length,
                [.. sequence.Where(step => step is not null && !retained.Contains(step.Id)).Select(step => step.Id)],
                validation.IsValid ? [.. best.Where(step => step.Operation is DocumentRegressionOperation.VerifyCreated
                    or DocumentRegressionOperation.VerifyUpdated or DocumentRegressionOperation.VerifyAbsent).Select(step => step.Id)] : [],
                validation, evaluations, reason, maximumCandidateEvaluations);
        }
    }

    private static RegressionDependencyValidation Validate(ImmutableArray<DocumentRegressionStep> steps)
    {
        if (steps.Any(step => step is null || string.IsNullOrWhiteSpace(step.Id) || step.DependsOn.IsDefault))
            return new(null, "Each step requires an identifier and an initialized prerequisite list.");

        var nodes = steps.Select(step => new SequenceNode(SequenceNodeKind.Step, step.Id)).ToArray();
        var edges = steps.SelectMany(step => step.DependsOn.Select(prerequisite =>
            new SequenceDependency(new(SequenceNodeKind.Step, prerequisite), new(SequenceNodeKind.Step, step.Id),
                SequenceDependencyKind.StepCompletion, null, "Complete the declared functional prerequisite first.")));
        SequenceDependencyGraph graph;
        try
        {
            graph = SequenceDependencyGraph.Build(nodes, edges);
        }
        catch (ArgumentException exception)
        {
            return new(null, exception.Message);
        }

        if (!graph.TopologicalOrder.SequenceEqual(nodes))
            return new(graph, "Declared prerequisites must appear before their dependent steps.");

        var phase = 0;
        foreach (var step in steps)
        {
            if (step.Operation == DocumentRegressionOperation.Observe)
            {
                if (phase == 0 || phase >= RequiredLifecycle.IndexOf(DocumentRegressionOperation.VerifyAbsent))
                    return new(graph, "An observation requires an existing document.");
                continue;
            }

            if (phase == RequiredLifecycle.Length || step.Operation != RequiredLifecycle[phase])
                return new(graph, "The document lifecycle and its assertions must appear in their required order.");
            phase++;
        }

        return phase == RequiredLifecycle.Length
            ? new(graph, null) : new(graph, "The document lifecycle must complete with deletion and verification of absence.");
    }
}
