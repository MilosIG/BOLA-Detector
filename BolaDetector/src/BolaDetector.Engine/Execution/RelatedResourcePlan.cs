using BolaDetector.Application;

namespace BolaDetector.Engine;

internal sealed class RelatedResourcePlan
{
    public RelatedResourcePlan(RelatedResourceSequence sequence)
    {
        if (sequence.Resources.IsDefaultOrEmpty || sequence.Steps.IsDefaultOrEmpty || sequence.Relationships.IsDefault)
            throw Error("SEQ_REQUIRED", "sequence", "Resource, relationship and step collections are required.");

        var resources = new Dictionary<string, RelatedResource>(StringComparer.Ordinal);
        foreach (var resource in sequence.Resources)
            if (resource is null || string.IsNullOrWhiteSpace(resource.Id) || !Enum.IsDefined(resource.Type) ||
                !resources.TryAdd(resource.Id, resource))
                throw Error("SEQ_RESOURCE", "sequence.resources", "Resources require unique identifiers and supported types.");

        var edges = new HashSet<(string, string)>();
        foreach (var relationship in sequence.Relationships)
        {
            if (relationship is null || string.IsNullOrWhiteSpace(relationship.Source) ||
                string.IsNullOrWhiteSpace(relationship.Target) || !resources.ContainsKey(relationship.Source) ||
                !resources.ContainsKey(relationship.Target) || relationship.Source == relationship.Target ||
                !Enum.IsDefined(relationship.Kind) || !edges.Add((relationship.Source, relationship.Target)))
                throw Error("SEQ_DEPENDENCY", "sequence.relationships", "Relationships require distinct known endpoints and unique dependencies.");

            if (relationship.Kind == ResourceRelationshipKind.ParentChild &&
                (resources[relationship.Source].Type != RelatedResourceType.Attachment ||
                 resources[relationship.Target].Type != RelatedResourceType.Document ||
                 !parents.TryAdd(relationship.Source, relationship.Target)))
                throw Error("SEQ_DEPENDENCY", "sequence.relationships", "An attachment may have exactly one document parent.");
        }

        if (resources.Values.Any(resource => resource.Type == RelatedResourceType.Attachment && !parents.ContainsKey(resource.Id)))
            throw Error("SEQ_DEPENDENCY", "sequence.relationships", "Each attachment requires a document parent.");

        prerequisites = sequence.Relationships.ToLookup(edge => edge.Source, edge => edge.Target);
        dependents = sequence.Relationships.ToLookup(edge => edge.Target, edge => edge.Source);
        var incoming = sequence.Resources.ToDictionary(resource => resource.Id, resource => Prerequisites(resource.Id).Count());
        var remaining = new Queue<string>(sequence.Resources.Select(resource => resource.Id).Where(id => incoming[id] == 0));
        var ordered = new List<string>();
        while (remaining.TryDequeue(out var id))
        {
            ordered.Add(id);
            foreach (var dependent in Dependents(id))
                if (--incoming[dependent] == 0)
                    remaining.Enqueue(dependent);
        }
        if (ordered.Count != resources.Count)
            throw Error("SEQ_DEPENDENCY", "sequence.relationships", "Resource dependencies contain a cycle.");

        CleanupOrder = ordered.AsEnumerable().Reverse().ToArray();
        ValidateSteps(sequence, resources);
    }

    private readonly Dictionary<string, string> parents = new(StringComparer.Ordinal);
    private readonly ILookup<string, string> prerequisites;
    private readonly ILookup<string, string> dependents;
    public IReadOnlyList<string> CleanupOrder { get; }
    public string? Parent(string id) => parents.GetValueOrDefault(id);
    public IEnumerable<string> Prerequisites(string id) => prerequisites[id];
    public IEnumerable<string> Dependents(string id) => dependents[id];

    private void ValidateSteps(RelatedResourceSequence sequence, Dictionary<string, RelatedResource> resources)
    {
        var created = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        var pendingAbsence = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < sequence.Steps.Length; index++)
        {
            var step = sequence.Steps[index];
            var path = $"sequence.steps[{index}]";
            if (step is null || string.IsNullOrWhiteSpace(step.Resource) || !resources.ContainsKey(step.Resource))
                throw Error("SEQ_RESOURCE", path, "The step must reference a declared resource.");
            if (!Enum.IsDefined(step.Operation) ||
                (step.Operation is RelatedResourceOperation.Create or RelatedResourceOperation.Update) != step.Value.HasValue)
                throw Error("SEQ_OPERATION", path, "The operation and synthetic value are incompatible.");

            var id = step.Resource;
            var valid = step.Operation switch
            {
                RelatedResourceOperation.Create => Prerequisites(id).All(active.Contains) && created.Add(id) && active.Add(id),
                RelatedResourceOperation.Delete => Dependents(id).All(child => !active.Contains(child) && !pendingAbsence.Contains(child))
                    && active.Remove(id) && pendingAbsence.Add(id),
                RelatedResourceOperation.VerifyAbsent => pendingAbsence.Remove(id),
                _ => active.Contains(id)
            };
            if (!valid)
                throw Error("SEQ_DEPENDENCY", path, "The step requires an available resource or prior verified dependent removal.");
        }

        if (created.Count != resources.Count)
            throw Error("SEQ_RESOURCE", "sequence.steps", "Each declared resource requires one Create step.");
    }

    private static ConfigurationValidationException Error(string code, string path, string message) =>
        new([new ConfigurationValidationError(code, path, message)]);
}
