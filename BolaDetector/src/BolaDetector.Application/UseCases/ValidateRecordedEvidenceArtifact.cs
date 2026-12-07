using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class ValidateRecordedEvidenceArtifact
{
    public const int CurrentVersion = 1;

    public RecordedEvidenceArtifactResult Execute(RecordedEvidenceArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var errors = ImmutableArray.CreateBuilder<ArtifactDiagnostic>();
        if (artifact.Version != CurrentVersion)
            return new(null, [new("RA_VERSION", "version", "Only artifact version 1 is supported.")]);

        if (!IsLabel(artifact.AssessmentId) || artifact.ScenarioId == Guid.Empty || artifact.ExecutionId == Guid.Empty ||
            (artifact.LogicalResource is not null && !IsLabel(artifact.LogicalResource)) ||
            (artifact.ResourceType is not null && !IsLabel(artifact.ResourceType)))
            Error("RA_REFERENCE", "assessmentId", "Use a valid assessment reference and logical scope labels.");
        if (!Enum.IsDefined(artifact.Source) || !Enum.IsDefined(artifact.OriginalVerdict) ||
            (artifact.Operation == AssessmentOperation.Read
                ? artifact.Source is AssessmentSource.AuthorizedHttpLifecycle or AssessmentSource.AuthorizedInMemoryLifecycle
                : artifact.Source == AssessmentSource.ReadExecution))
            Error("RA_SOURCE", "source", "The original verdict and provenance must be valid for this operation.");

        var compatible = (artifact.Operation, artifact.Evidence) is
            (AssessmentOperation.Read, ArtifactReadEvidence) or (AssessmentOperation.Write, ArtifactWriteEvidence) or
            (AssessmentOperation.Delete, ArtifactDeleteEvidence);
        if (!compatible)
            Error("RA_EVIDENCE_CATEGORY", "evidence", "The evidence category must match the operation.");
        else
        {
            if (artifact.Evidence.StatusCode is < 100 or > 599 ||
                (artifact.Evidence.Issue is { } issue && !Enum.IsDefined(issue)) ||
                (artifact.Evidence.Issue == WriteEvidenceIssue.None && artifact.ExpectedAllowed is null) ||
                !IsSupportedEvidence(artifact.Evidence))
                Error("RA_EVIDENCE", "evidence", "Evidence metadata is missing or contradictory.");
        }

        if ((artifact.Rule is { } rule && (rule.ResourceType != artifact.ResourceType ||
            rule.Action != artifact.Operation.ToString().ToLowerInvariant())) ||
            (artifact.Operation != AssessmentOperation.Read && artifact.ExpectedAllowed is not null && artifact.Rule is null))
            Error("RA_RULE", "rule", "The recorded rule must match the resource type and action.");
        if (artifact.Limitations.IsDefault || !artifact.Limitations.SequenceEqual(GetLimitations(artifact)))
            Error("RA_LIMITATIONS", "limitations", "Limitations must describe the evidence available in this artifact.");

        if (artifact.Sequence is { } sequence)
            CheckSequence(artifact, sequence, errors);

        if (errors.Count == 0 && artifact.Id != ComputeIdentity(artifact))
            Error("RA_ID", "id", "The identity must match the versioned artifact content.");
        return errors.Count == 0 ? new(artifact, []) : new(null, errors.ToImmutable());

        void Error(string code, string location, string message) => errors.Add(new(code, location, message));
    }

    private static bool IsSupportedEvidence(ArtifactEvidence evidence) => evidence switch
    {
        ArtifactReadEvidence read => read.Issue is null && read.BodyBytes >= 0 &&
            (read.BaselineVerified.HasValue == read.ProtectedDataMatched.HasValue) &&
            (read.ProtectedDataMatched != true || (read.BaselineVerified == true && !read.ResponseError)) &&
            (read.ProtectedDataFingerprint is null || IsFingerprint(read.ProtectedDataFingerprint)),
        ArtifactWriteEvidence write => write.Issue is not null && Enum.IsDefined(write.Comparison) && (write.Issue != WriteEvidenceIssue.None ||
            (Ordered(write.BeforeOrder, write.OperationOrder, write.AfterOrder, write.Isolated) &&
                write.BeforeAvailable && write.AfterAvailable && write.Comparison != RecordedWriteEvidence.Unavailable)),
        ArtifactDeleteEvidence delete => delete.Issue is not null && Enum.IsDefined(delete.Comparison) && Enum.IsDefined(delete.ResultingState) &&
            (delete.Comparison switch
            {
                RecordedDeleteEvidence.VerifiedAbsence => delete.BaselineVerified && delete.BeforeAvailable && delete.AfterAvailable &&
                    delete.ResultingState == DeleteResultingState.VerifiedAbsent,
                RecordedDeleteEvidence.StillPresent => delete.BaselineVerified && delete.BeforeAvailable && delete.AfterAvailable &&
                    delete.ResultingState == DeleteResultingState.Present,
                _ => delete.Issue != WriteEvidenceIssue.None
            }) && (delete.Issue != WriteEvidenceIssue.None || Ordered(delete.BeforeOrder, delete.OperationOrder, delete.AfterOrder, delete.Isolated)),
        _ => false
    };

    private static bool Ordered(int? before, int operation, int? after, bool? isolated) =>
        isolated == true && before is > 0 && before < operation && operation < after;

    private static void CheckSequence(RecordedEvidenceArtifact artifact, ArtifactSequence sequence,
        ImmutableArray<ArtifactDiagnostic>.Builder errors)
    {
        if (sequence.ExecutionId != artifact.ExecutionId || sequence.Source != artifact.Source ||
            sequence.Source is not (AssessmentSource.AuthorizedInMemoryLifecycle or AssessmentSource.AuthorizedHttpLifecycle))
            errors.Add(new("RA_SCOPE", "sequence", "Sequence provenance and execution must match the lifecycle assessment."));
        if (sequence.Resources.IsDefaultOrEmpty || sequence.Relationships.IsDefault || sequence.Steps.IsDefaultOrEmpty ||
            sequence.Resources.Any(item => item is null) || sequence.Relationships.Any(item => item is null) ||
            sequence.Steps.Any(item => item is null))
        {
            errors.Add(new("RA_SEQUENCE", "sequence", "A recorded sequence requires resources, relationships and ordered steps."));
            return;
        }

        var resources = new Dictionary<string, RelatedResourceType>(StringComparer.Ordinal);
        foreach (var resource in sequence.Resources)
        {
            if (!IsLabel(resource.Id) || !Enum.IsDefined(resource.Type) || !resources.TryAdd(resource.Id, resource.Type))
                errors.Add(new("RA_RESOURCE", "sequence.resources", "Logical resources must have unique labels and known types."));
        }
        if (artifact.LogicalResource is null || !resources.TryGetValue(artifact.LogicalResource, out var type) ||
            type.ToString().ToLowerInvariant() != artifact.ResourceType)
            errors.Add(new("RA_SCOPE", "logicalResource", "The sequence must contain the assessed logical resource and type."));

        var edges = sequence.Relationships.ToLookup(item => item.Source, item => item.Target, StringComparer.Ordinal);
        var seenEdges = new HashSet<ResourceRelationship>();
        var children = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edge in sequence.Relationships)
        {
            if (!seenEdges.Add(edge) || !Enum.IsDefined(edge.Kind) || !IsLabel(edge.Source) || !IsLabel(edge.Target) ||
                !resources.TryGetValue(edge.Source, out var child) ||
                !resources.TryGetValue(edge.Target, out var parent) || Reaches(edge.Target, edge.Source) ||
                (edge.Kind == ResourceRelationshipKind.ParentChild &&
                    (child != RelatedResourceType.Attachment || parent != RelatedResourceType.Document || !children.Add(edge.Source))))
                errors.Add(new("RA_RELATIONSHIP", "sequence.relationships", "Relationship endpoints, roles and dependencies must be consistent and acyclic."));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var previous = 0;
        for (var index = 0; index < sequence.Steps.Length; index++)
        {
            var step = sequence.Steps[index];
            var location = $"sequence.steps[{index}]";
            if (step.Order <= previous || !IsLabel(step.Id) || seen.Contains(step.Id))
                errors.Add(new("RA_STEP_ORDER", location, "Step identifiers must be unique and order must increase."));
            if (step.Dependencies.IsDefault || step.Dependencies.Any(id => id == step.Id || !seen.Contains(id)) ||
                step.Dependencies.Distinct(StringComparer.Ordinal).Count() != step.Dependencies.Length)
                errors.Add(new("RA_STEP_DEPENDENCY", location, "Dependencies must uniquely refer to earlier steps."));
            if (!IsLabel(step.LogicalResource) || !resources.ContainsKey(step.LogicalResource) ||
                !Enum.IsDefined(step.Category) || !Enum.IsDefined(step.Outcome) ||
                (step.Availability is { } availability && !Enum.IsDefined(availability)) ||
                (step.Comparison is { } comparison && !Enum.IsDefined(comparison)) ||
                (step.Availability is null && (step.Comparison is not null || step.ParentVerified is not null)))
                errors.Add(new("RA_STEP_EVIDENCE", location, "A step must refer to a known logical resource and consistent observation metadata."));
            seen.Add(step.Id);
            previous = step.Order;
        }

        var operationOrder = artifact.Evidence switch
        {
            ArtifactWriteEvidence write => write.OperationOrder,
            ArtifactDeleteEvidence delete => delete.OperationOrder,
            _ => 0
        };
        var category = artifact.Operation == AssessmentOperation.Write ? ArtifactStepCategory.Update : ArtifactStepCategory.Delete;
        if (!sequence.Steps.Any(step => step.Order == operationOrder && step.LogicalResource == artifact.LogicalResource &&
            (step.Category == category || (step.Category == ArtifactStepCategory.CleanupDelete &&
                artifact.Evidence is ArtifactDeleteEvidence { Issue: WriteEvidenceIssue.ObservationOrder, Comparison: RecordedDeleteEvidence.Unavailable }))))
            errors.Add(new("RA_SCOPE", "sequence.steps", "The sequence must contain the assessed operation in the recorded scope."));

        // Complete comparisons with a supplied lifecycle must refer to the operation's observations.
        // Incomplete historical artifacts can still record cleanup separately from a failed Delete.
        var windowMatches = artifact.Evidence switch
        {
            ArtifactWriteEvidence { Issue: WriteEvidenceIssue.None } write =>
                MatchesObservation(write.BeforeOrder, ArtifactStepCategory.Observe, ResourceAvailability.Present) &&
                MatchesObservation(write.AfterOrder, ArtifactStepCategory.Observe, ResourceAvailability.Present),
            ArtifactDeleteEvidence { Issue: WriteEvidenceIssue.None } delete =>
                MatchesObservation(delete.BeforeOrder, ArtifactStepCategory.Observe, ResourceAvailability.Present) &&
                MatchesObservation(delete.AfterOrder, ArtifactStepCategory.VerifyAbsent,
                    delete.ResultingState == DeleteResultingState.VerifiedAbsent ? ResourceAvailability.Absent : ResourceAvailability.Present),
            _ => true
        };
        if (!windowMatches)
            errors.Add(new("RA_WINDOW", "sequence.steps", "The before and after steps must match the recorded operation window."));

        bool MatchesObservation(int? order, ArtifactStepCategory expectedCategory, ResourceAvailability availability) =>
            sequence.Steps.Any(step => step.Order == order && step.LogicalResource == artifact.LogicalResource &&
                step.Category == expectedCategory && step.Availability == availability);

        bool Reaches(string start, string target)
        {
            var pending = new Stack<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            pending.Push(start);
            while (pending.TryPop(out var node))
            {
                if (node == target)
                    return true;
                if (visited.Add(node))
                    foreach (var next in edges[node])
                        pending.Push(next);
            }
            return false;
        }
    }

    internal static ImmutableArray<ArtifactLimitation> GetLimitations(RecordedEvidenceArtifact artifact)
    {
        var limitations = ImmutableArray.CreateBuilder<ArtifactLimitation>();
        if (artifact.ExecutionId is null) limitations.Add(ArtifactLimitation.MissingExecutionScope);
        if (artifact.ResourceType is null) limitations.Add(ArtifactLimitation.MissingResourceType);
        if (artifact.Rule is null) limitations.Add(ArtifactLimitation.MissingRule);
        if (artifact.ExpectedAllowed is null) limitations.Add(ArtifactLimitation.MissingExpectedDecision);
        if (artifact.Operation != AssessmentOperation.Read)
            limitations.Add(ArtifactLimitation.PreparedComparisonsOnly);
        else if (artifact.Evidence is ArtifactReadEvidence { BaselineVerified: null })
            limitations.Add(ArtifactLimitation.ReadComparisonNotRecorded);
        if ((artifact.Evidence?.Issue is not null and not WriteEvidenceIssue.None) ||
            artifact.Evidence is ArtifactReadEvidence { ResponseError: true } or ArtifactReadEvidence { BaselineVerified: false })
            limitations.Add(ArtifactLimitation.ObservationWindowIncomplete);
        if (artifact.Sequence is null) limitations.Add(ArtifactLimitation.SequenceNotRecorded);
        return limitations.ToImmutable();
    }

    internal static bool IsFingerprint(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
    private static bool IsLabel(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');

    internal static string ComputeIdentity(RecordedEvidenceArtifact artifact)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        Add("recorded-evidence", artifact.Version, artifact.AssessmentId, artifact.Operation, artifact.Source, artifact.OriginalVerdict,
            artifact.ExecutionId, artifact.ScenarioId, artifact.LogicalResource, artifact.ResourceType, artifact.ExpectedAllowed,
            artifact.Rule?.Action, artifact.Rule?.RequireOwner, artifact.Rule?.RequireSameOrganization, artifact.UnresolvedCleanup,
            artifact.Evidence.StatusCode, artifact.Evidence.Issue);
        switch (artifact.Evidence)
        {
            case ArtifactReadEvidence read:
                Add(read.BodyBytes, read.ResponseError, read.ProtectedDataFingerprint?.ToLowerInvariant(), read.BaselineVerified, read.ProtectedDataMatched);
                break;
            case ArtifactWriteEvidence write:
                Add(write.OperationOrder, write.BeforeAvailable, write.AfterAvailable, write.Comparison,
                    write.BeforeOrder, write.AfterOrder, write.Isolated, write.LifecycleOutcome);
                break;
            case ArtifactDeleteEvidence delete:
                Add(delete.OperationOrder, delete.BeforeAvailable, delete.AfterAvailable, delete.BaselineVerified, delete.ResultingState, delete.Comparison,
                    delete.BeforeOrder, delete.AfterOrder, delete.Isolated, delete.LifecycleOutcome);
                break;
        }

        Add(artifact.Sequence is not null);
        if (artifact.Sequence is { } sequence)
        {
            Add(sequence.Resources.Length, sequence.Relationships.Length, sequence.Steps.Length);
            foreach (var resource in sequence.Resources.OrderBy(item => item.Id, StringComparer.Ordinal))
                Add(resource.Id, resource.Type);
            foreach (var edge in sequence.Relationships.OrderBy(item => item.Source, StringComparer.Ordinal)
                .ThenBy(item => item.Target, StringComparer.Ordinal).ThenBy(item => item.Kind))
                Add(edge.Source, edge.Target, edge.Kind);
            foreach (var step in sequence.Steps)
            {
                Add(step.Id, step.Order, step.Category, step.LogicalResource, step.Outcome, step.Availability, step.Comparison, step.ParentVerified, step.Dependencies.Length);
                foreach (var dependency in step.Dependencies.Order(StringComparer.Ordinal))
                    Add(dependency);
            }
        }

        writer.Flush();
        return "evidence-v1-" + Convert.ToHexString(SHA256.HashData(buffer.ToArray())).ToLowerInvariant();

        void Add(params object?[] values)
        {
            foreach (var value in values)
            {
                writer.Write(value is not null);
                if (value is not null)
                    writer.Write(Convert.ToString(value, CultureInfo.InvariantCulture)!);
            }
        }
    }
}
