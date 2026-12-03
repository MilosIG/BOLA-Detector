using BolaDetector.Application;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public sealed class SequenceDependencyGraphTests
{
    private static readonly SequenceNode First = new(SequenceNodeKind.Step, "first");
    private static readonly SequenceNode Second = new(SequenceNodeKind.Step, "second");
    private static readonly SequenceNode Third = new(SequenceNodeKind.Step, "third");
    private static readonly SequenceNode Fourth = new(SequenceNodeKind.Step, "fourth");

    [Test]
    public void Build_PreservesDirectAndTransitiveDependenciesAcrossIndependentRoots()
    {
        var graph = SequenceDependencyGraph.Build([Fourth, Third, First, Second],
            [After(First, Third), After(Second, Third), After(Third, Fourth)]);

        Assert.That(graph.IndependentNodes, Is.EqualTo(new[] { First, Second }));
        Assert.That(graph.IndependentSteps, Is.EqualTo(graph.IndependentNodes));
        Assert.That(graph.DirectPredecessors(Third), Is.EqualTo(new[] { First, Second }));
        Assert.That(graph.DirectDependents(Third), Is.EqualTo(new[] { Fourth }));
        Assert.That(graph.TopologicalOrder, Is.EqualTo(new[] { First, Second, Third, Fourth }));
        Assert.That(graph.TransitiveDependencies(Fourth), Is.EqualTo(new[] { First, Second, Third }));
    }

    [TestCase("missing predecessor", "Unknown predecessor")]
    [TestCase("missing dependent", "Unknown dependent")]
    [TestCase("duplicate node", "duplicate dependency node")]
    [TestCase("duplicate edge", "Duplicate dependency")]
    [TestCase("self-dependency", "Self-dependency")]
    [TestCase("cycle", "Circular sequence dependency")]
    [TestCase("invalid cleanup edge", "Invalid cleanup dependency")]
    public void Build_RejectsStructurallyInvalidGraphs(string problem, string diagnostic)
    {
        SequenceNode[] nodes = [First, Second, Third];
        var cleanup = new SequenceNode(SequenceNodeKind.Cleanup, "document");
        SequenceDependency[] edges = problem switch
        {
            "missing predecessor" => [After(Fourth, First)],
            "missing dependent" => [After(First, Fourth)],
            "duplicate edge" => [After(First, Second), After(First, Second)],
            "self-dependency" => [After(First, First)],
            "cycle" => [After(First, Second), After(Second, Third), After(Third, First)],
            "invalid cleanup edge" => [After(cleanup, First)],
            _ => []
        };
        if (problem == "duplicate node")
            nodes = [First, First, Second];
        if (problem == "invalid cleanup edge")
            nodes = [First, cleanup];

        Assert.That(() => SequenceDependencyGraph.Build(nodes, edges),
            Throws.TypeOf<ArgumentException>().With.Message.Contains(diagnostic));
    }

    private static SequenceDependency After(SequenceNode predecessor, SequenceNode dependent) =>
        new(predecessor, dependent, SequenceDependencyKind.StepCompletion, null, "Finish the predecessor.");
}
