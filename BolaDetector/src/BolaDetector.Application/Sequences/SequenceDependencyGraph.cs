using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum SequenceNodeKind { Step, Create, Available, Authorization, Evidence, Cleanup }
public enum SequenceDependencyKind { StepCompletion, ResourceCreation, ResourceAvailability, ReadAfterCreation, WriteBeforeDelete, AuthorizationContext, Evidence, Cleanup }

public readonly record struct SequenceNode(SequenceNodeKind Kind, string Id);
public sealed record SequenceDependency(SequenceNode Predecessor, SequenceNode Dependent, SequenceDependencyKind Kind,
    string? LogicalResourceId, string Rationale);

public sealed class SequenceDependencyGraph
{
    private readonly ImmutableDictionary<SequenceNode, ImmutableArray<SequenceNode>> predecessors;
    private readonly ImmutableDictionary<SequenceNode, ImmutableArray<SequenceNode>> dependents;

    private SequenceDependencyGraph(ImmutableArray<SequenceNode> nodes, ImmutableArray<SequenceDependency> dependencies)
    {
        Nodes = nodes;
        Dependencies = dependencies;
        var incoming = new Dictionary<SequenceNode, List<SequenceNode>>();
        var outgoing = new Dictionary<SequenceNode, List<SequenceNode>>();
        foreach (var node in nodes)
        {
            if (!Enum.IsDefined(node.Kind) || string.IsNullOrWhiteSpace(node.Id) || !incoming.TryAdd(node, []))
                throw new ArgumentException($"Invalid or duplicate dependency node: {node}.");
            outgoing.Add(node, []);
        }

        var edges = new HashSet<(SequenceNode, SequenceNode)>();
        foreach (var edge in dependencies)
        {
            if (edge is null || !Enum.IsDefined(edge.Kind) || string.IsNullOrWhiteSpace(edge.Rationale))
                throw new ArgumentException("Invalid dependency edge.");
            if (!outgoing.TryGetValue(edge.Predecessor, out var successors))
                throw new ArgumentException($"Unknown predecessor: {edge.Predecessor}.");
            if (!incoming.TryGetValue(edge.Dependent, out var prerequisites))
                throw new ArgumentException($"Unknown dependent: {edge.Dependent}.");
            if (edge.Predecessor == edge.Dependent)
                throw new ArgumentException($"Self-dependency: {edge.Predecessor}.");
            if (!edges.Add((edge.Predecessor, edge.Dependent)))
                throw new ArgumentException($"Duplicate dependency: {edge.Predecessor} -> {edge.Dependent}.");
            if ((edge.Dependent.Kind == SequenceNodeKind.Cleanup) != (edge.Kind == SequenceDependencyKind.Cleanup) ||
                (edge.Predecessor.Kind == SequenceNodeKind.Cleanup && edge.Dependent.Kind != SequenceNodeKind.Cleanup))
                throw new ArgumentException($"Invalid cleanup dependency: {edge.Predecessor} -> {edge.Dependent}.");

            successors.Add(edge.Dependent);
            prerequisites.Add(edge.Predecessor);
        }

        predecessors = incoming.ToImmutableDictionary(entry => entry.Key, entry => entry.Value.ToImmutableArray());
        dependents = outgoing.ToImmutableDictionary(entry => entry.Key, entry => entry.Value.ToImmutableArray());
        IndependentNodes = [.. nodes.Where(node => incoming[node].Count == 0)];
        var indices = nodes.Select((node, index) => (node, index)).ToDictionary(entry => entry.node, entry => entry.index);
        var pending = incoming.ToDictionary(entry => entry.Key, entry => entry.Value.Count);
        var ready = new PriorityQueue<SequenceNode, int>();
        foreach (var node in IndependentNodes)
            ready.Enqueue(node, indices[node]);
        var ordered = ImmutableArray.CreateBuilder<SequenceNode>(nodes.Length);
        while (ready.TryDequeue(out var node, out _))
        {
            ordered.Add(node);
            foreach (var dependent in outgoing[node])
            {
                if (--pending[dependent] == 0)
                    ready.Enqueue(dependent, indices[dependent]);
            }
        }
        if (ordered.Count != nodes.Length)
            throw new ArgumentException("Circular sequence dependency.");

        TopologicalOrder = ordered.MoveToImmutable();
    }

    public ImmutableArray<SequenceNode> Nodes { get; }
    public ImmutableArray<SequenceDependency> Dependencies { get; }
    public ImmutableArray<SequenceNode> IndependentNodes { get; }
    public ImmutableArray<SequenceNode> TopologicalOrder { get; }

    public ImmutableArray<SequenceNode> IndependentSteps =>
        [.. Nodes.Where(node => node.Kind == SequenceNodeKind.Step &&
            DirectPredecessors(node).All(predecessor => predecessor.Kind != SequenceNodeKind.Step))];

    public static SequenceDependencyGraph Build(IEnumerable<SequenceNode> nodes, IEnumerable<SequenceDependency> dependencies) =>
        new([.. nodes], [.. dependencies]);

    public ImmutableArray<SequenceNode> DirectPredecessors(SequenceNode node) => predecessors[node];
    public ImmutableArray<SequenceNode> DirectDependents(SequenceNode node) => dependents[node];

    public ImmutableArray<SequenceNode> TransitiveDependencies(SequenceNode node)
    {
        var visited = new HashSet<SequenceNode>();
        var pending = new Stack<SequenceNode>(DirectPredecessors(node));
        while (pending.TryPop(out var predecessor))
        {
            if (visited.Add(predecessor))
            {
                foreach (var ancestor in DirectPredecessors(predecessor))
                    pending.Push(ancestor);
            }
        }

        return [.. TopologicalOrder.Where(visited.Contains)];
    }

    internal static SequenceDependencyGraph FromSequence(MultiIdentityReadSequence sequence)
    {
        var nodes = new List<SequenceNode>();
        var edges = new List<SequenceDependency>();
        var earlierSteps = new Dictionary<string, IdentityReadStep>(StringComparer.Ordinal);

        foreach (var resource in sequence.Resources)
        {
            var create = new SequenceNode(SequenceNodeKind.Create, resource.Id);
            var available = new SequenceNode(SequenceNodeKind.Available, resource.Id);
            var cleanup = new SequenceNode(SequenceNodeKind.Cleanup, resource.Id);
            nodes.AddRange([create, available, cleanup]);
            edges.Add(new(create, available, SequenceDependencyKind.ResourceAvailability, resource.Id, "Observe the created resource before using its binding."));
            edges.Add(new(create, cleanup, SequenceDependencyKind.Cleanup, resource.Id, "Creation establishes a cleanup obligation."));
        }

        foreach (var relationship in sequence.Relationships)
        {
            edges.Add(new(new(SequenceNodeKind.Create, relationship.Target), new(SequenceNodeKind.Create, relationship.Source),
                SequenceDependencyKind.ResourceCreation, relationship.Source, "Create the prerequisite resource first."));
            edges.Add(new(new(SequenceNodeKind.Cleanup, relationship.Source), new(SequenceNodeKind.Cleanup, relationship.Target),
                SequenceDependencyKind.Cleanup, relationship.Source, "Clean up the dependent resource first."));
        }

        foreach (var step in sequence.Steps)
        {
            if (step is null || string.IsNullOrWhiteSpace(step.Id) || step.DependsOn.IsDefault)
                throw new ArgumentException("Invalid logical step definition.");

            var logical = new SequenceNode(SequenceNodeKind.Step, step.Id);
            var authorization = new SequenceNode(SequenceNodeKind.Authorization, step.Id);
            nodes.AddRange([authorization, logical]);
            edges.Add(new(new(SequenceNodeKind.Available, step.Resource), authorization,
                step.Operation == AssessmentOperation.Read ? SequenceDependencyKind.ReadAfterCreation : SequenceDependencyKind.ResourceAvailability,
                step.Resource, "Resolve the available resource and its ownership before evaluating access."));
            edges.Add(new(authorization, logical, SequenceDependencyKind.AuthorizationContext, step.Resource,
                "Evaluate the actor and resource authorization context."));
            foreach (var prerequisite in step.DependsOn)
            {
                if (string.IsNullOrWhiteSpace(prerequisite))
                    throw new ArgumentException($"Missing predecessor identifier for step '{step.Id}'.");

                var writeBeforeDelete = earlierSteps.TryGetValue(prerequisite, out var prior) &&
                    prior.Resource == step.Resource && prior.Operation == AssessmentOperation.Write && step.Operation == AssessmentOperation.Delete;
                edges.Add(new(new(SequenceNodeKind.Step, prerequisite), logical,
                    writeBeforeDelete ? SequenceDependencyKind.WriteBeforeDelete : SequenceDependencyKind.StepCompletion,
                    writeBeforeDelete ? step.Resource : null, "The declared predecessor must complete before this step."));
            }

            var last = logical;
            if (step.Mode != IdentityReadMode.PolicyOnly)
            {
                last = new SequenceNode(SequenceNodeKind.Evidence, step.Id);
                nodes.Add(last);
                edges.Add(new(logical, last, SequenceDependencyKind.Evidence, step.Resource, "Assess the observation from this runtime step."));
            }
            edges.Add(new(last, new(SequenceNodeKind.Cleanup, step.Resource), SequenceDependencyKind.Cleanup, step.Resource,
                "Resource cleanup follows attempted sequence work."));
            earlierSteps.TryAdd(step.Id, step);
        }

        var graph = Build(nodes, edges);
        var visitedSteps = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in sequence.Steps)
        {
            if (step.DependsOn.Any(id => !visitedSteps.Contains(id)))
                throw new ArgumentException($"Declared predecessors must appear before step '{step.Id}'.");
            visitedSteps.Add(step.Id);
        }

        return graph;
    }
}
