using System.Collections.Immutable;
using System.Globalization;

namespace BolaDetector.Application;

public sealed class BuildRecordedEvidenceArtifact(ValidateRecordedEvidenceArtifact validator)
{
    public RecordedEvidenceArtifactResult Execute(UnifiedAssessment assessment, RelatedResourceResult? lifecycle = null,
        int version = ValidateRecordedEvidenceArtifact.CurrentVersion)
    {
        var built = Construct(assessment, lifecycle, version);
        return built.Succeeded ? validator.Execute(built.Artifact!) : built;
    }

    internal static RecordedEvidenceArtifactResult Construct(UnifiedAssessment assessment, RelatedResourceResult? lifecycle, int version)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        if (version != ValidateRecordedEvidenceArtifact.CurrentVersion)
            return Fail("RA_VERSION", "version", "Only artifact version 1 is supported.");

        ArtifactEvidence? evidence = assessment.Operation switch
        {
            AssessmentOperation.Read when assessment.Read is { } read => new ArtifactReadEvidence(
                read.Response.StatusCode, read.Response.BodyBytes, read.Response.Error is not null,
                read.PreparedEvidence?.Fingerprint?.ToLowerInvariant() ?? Fingerprint(read.Evidence),
                read.PreparedEvidence?.BaselineVerified, read.PreparedEvidence?.ProtectedDataMatched),
            AssessmentOperation.Write when assessment.Write is { } write => new ArtifactWriteEvidence(
                write.StatusCode, write.Issue, write.OperationOrder, write.BeforeAvailable, write.AfterAvailable,
                write.StateEvidence, write.BeforeOrder, write.AfterOrder, write.Isolated, Outcome(write.LifecycleOutcome)),
            AssessmentOperation.Delete when assessment.Delete is { } delete => new ArtifactDeleteEvidence(
                delete.StatusCode, delete.Issue, delete.OperationOrder, delete.BeforeAvailable, delete.AfterAvailable, delete.BaselineVerified,
                delete.ResultingState, delete.StateEvidence, delete.BeforeOrder, delete.AfterOrder, delete.Isolated, Outcome(delete.LifecycleOutcome)),
            _ => null
        };
        if (evidence is null)
            return Fail("RA_EVIDENCE_CATEGORY", "evidence", "The assessment has no supported recorded evidence.");

        ArtifactSequence? sequence = null;
        if (lifecycle is not null)
        {
            if (!MatchesScope(assessment, lifecycle))
                return Fail("RA_SCOPE", "sequence", "The supplied lifecycle does not match the recorded assessment scope.");
            sequence = ProjectSequence(assessment.Source, lifecycle);
            if (sequence is null)
                return Fail("RA_SEQUENCE", "sequence", "The recorded sequence contains unrecognized or ambiguous history.");
        }

        var scope = assessment.Scope;
        var artifact = new RecordedEvidenceArtifact(version, "", assessment.Id, assessment.Operation, assessment.Source,
            assessment.Finding.Verdict, assessment.ExecutionId, assessment.ScenarioId, scope?.LogicalResource,
            scope?.Resource.ResourceType ?? assessment.Read?.ExecutionTrace?.Resource?.ResourceType,
            assessment.RecordedRule, assessment.ExpectedAllowed, evidence, sequence, assessment.HasUnresolvedCleanup, []);
        artifact = artifact with { Limitations = ValidateRecordedEvidenceArtifact.GetLimitations(artifact) };
        return new(artifact with { Id = ValidateRecordedEvidenceArtifact.ComputeIdentity(artifact) }, []);
    }

    private static bool MatchesScope(UnifiedAssessment assessment, RelatedResourceResult lifecycle)
    {
        if (assessment.Source is not (AssessmentSource.AuthorizedInMemoryLifecycle or AssessmentSource.AuthorizedHttpLifecycle) ||
            assessment.Scope is not { } scope || lifecycle.ExecutionId != scope.ExecutionId ||
            lifecycle.Resources.IsDefaultOrEmpty || lifecycle.Relationships.IsDefault || lifecycle.History.IsDefaultOrEmpty ||
            lifecycle.Resources.Any(item => item is null || item.Definition is null || item.Observations.IsDefault ||
                item.Observations.Any(observation => observation is null || observation.Observation is null)) ||
            lifecycle.Relationships.Any(item => item is null) || lifecycle.History.Any(item => item is null))
            return false;
        var matching = lifecycle.Resources.Where(item => item.Definition.Id == scope.LogicalResource).Take(2).ToArray();
        var parents = lifecycle.Relationships.Where(item => item.Kind == ResourceRelationshipKind.ParentChild &&
            item.Source == scope.LogicalResource).Take(2).ToArray();
        var parent = parents.Length == 1
            ? lifecycle.Resources.FirstOrDefault(item => item.Definition.Id == parents[0].Target)?.Identity?.Id.ToString("N")
            : null;
        return matching.Length == 1 && (matching[0].Identity?.Id.ToString("N") ?? "") == scope.Resource.Id &&
            matching[0].Definition.Type.ToString().ToLowerInvariant() == scope.Resource.ResourceType &&
            parents.Length <= 1 && parent == scope.ParentId;
    }

    private static ArtifactSequence? ProjectSequence(AssessmentSource source, RelatedResourceResult lifecycle)
    {
        var observations = lifecycle.Resources.SelectMany(resource => resource.Observations
            .Select(observation => (resource.Definition.Id, Observation: observation)))
            .ToLookup(item => (item.Id, item.Observation.Order), item => item.Observation);
        var recordedKeys = lifecycle.History.Select(item => (item.Resource, item.Order)).ToHashSet();
        if (observations.Any(group => !recordedKeys.Contains(group.Key)))
            return null;
        var steps = ImmutableArray.CreateBuilder<ArtifactSequenceStep>();
        foreach (var entry in lifecycle.History)
        {
            if (!Enum.TryParse<ArtifactStepCategory>(entry.Operation, out var category) || category.ToString() != entry.Operation)
                return null;
            var snapshots = observations[(entry.Resource, entry.Order)].Take(2).ToArray();
            if (snapshots.Length > 1)
                return null;
            var snapshot = snapshots.FirstOrDefault();
            steps.Add(new("step-" + entry.Order.ToString(CultureInfo.InvariantCulture), entry.Order, category, entry.Resource,
                [], Outcome(entry.Outcome) ?? ArtifactStepOutcome.Unrecognized, snapshot?.Observation.Availability,
                snapshot?.Comparison, snapshot?.ExpectedParent is not null ? snapshot.ParentVerified : null));
        }

        return new(lifecycle.ExecutionId, source, [.. lifecycle.Resources.Select(item => item.Definition)], lifecycle.Relationships, steps.ToImmutable());
    }

    internal static ArtifactStepOutcome? Outcome(string? value) => value is null ? null :
        Enum.TryParse<ArtifactStepOutcome>(value, out var outcome) && outcome.ToString() == value ? outcome : ArtifactStepOutcome.Unrecognized;

    private static string? Fingerprint(string? evidence)
    {
        const string prefix = "Resource ID and protected fields matched; SHA-256=";
        const string suffix = ". Response content omitted.";
        if (evidence is null || !evidence.StartsWith(prefix, StringComparison.Ordinal) || !evidence.EndsWith(suffix, StringComparison.Ordinal))
            return null;
        var value = evidence[prefix.Length..^suffix.Length];
        return ValidateRecordedEvidenceArtifact.IsFingerprint(value) ? value.ToLowerInvariant() : null;
    }

    private static RecordedEvidenceArtifactResult Fail(string code, string location, string message) =>
        new(null, [new(code, location, message)]);
}
