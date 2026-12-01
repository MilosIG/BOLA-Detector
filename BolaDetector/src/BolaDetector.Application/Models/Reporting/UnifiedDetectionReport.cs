using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum AssessmentOperation { Read, Write, Delete }
public enum AssessmentSource { Synthetic, Recorded, AuthorizedInMemoryLifecycle, AuthorizedHttpLifecycle, ReadExecution }
public enum LifecycleObservationOrigin { InMemory, Http }

public abstract record DetectionAssessmentInput(string Id);
public sealed record ReadAssessmentInput(string Id, ScenarioResult Result, AssessmentSource Source,
    Guid? ScenarioId = null, Guid? ExecutionId = null) : DetectionAssessmentInput(Id);
public sealed record WriteAssessmentInput(string Id, RecordedWriteOperation Operation, ScopedWriteObservation? Before,
    ScopedWriteObservation? After, string ProtectedField, string IntendedValue, bool Synthetic = false) : DetectionAssessmentInput(Id);
public sealed record DeleteAssessmentInput(string Id, RecordedDeleteOperation Operation, ScopedDeleteObservation? Before,
    ScopedDeleteObservation? After, bool Synthetic = false) : DetectionAssessmentInput(Id);
public sealed record LifecycleWriteAssessmentInput(string Id, RelatedResourceResult Lifecycle, string Resource, int UpdateOrder,
    ConfiguredIdentity Owner, string Organization, AccessRule Rule, int IntendedValue, LifecycleObservationOrigin Origin,
    bool Isolated) : DetectionAssessmentInput(Id);
public sealed record LifecycleDeleteAssessmentInput(string Id, RelatedResourceResult Lifecycle, string Resource, int DeleteOrder,
    ConfiguredIdentity Owner, string Organization, AccessRule? Rule, LifecycleObservationOrigin Origin,
    bool Isolated) : DetectionAssessmentInput(Id);

public sealed class UnifiedAssessment
{
    internal UnifiedAssessment(string id, AssessmentOperation operation, AssessmentSource source, FindingAnalysis finding,
        Guid? scenarioId = null, Guid? executionId = null, ScenarioResult? read = null,
        RecordedWriteAssessment? write = null, RecordedDeleteAssessment? delete = null, bool? unresolvedCleanup = null,
        AccessRule? recordedRule = null)
    {
        Id = id;
        Operation = operation;
        Source = source;
        Finding = finding;
        ScenarioId = scenarioId;
        ExecutionId = executionId;
        Read = read;
        Write = write;
        Delete = delete;
        HasUnresolvedCleanup = unresolvedCleanup;
        RecordedRule = recordedRule;
    }

    public string Id { get; }
    public AssessmentOperation Operation { get; }
    public AssessmentSource Source { get; }
    public Guid? ScenarioId { get; }
    public Guid? ExecutionId { get; }
    public FindingAnalysis Finding { get; }
    public ScenarioResult? Read { get; }
    public RecordedWriteAssessment? Write { get; }
    public RecordedDeleteAssessment? Delete { get; }
    public WriteObservationScope? Scope => Write?.Scope ?? Delete?.Scope;
    public string? ActualResourceId => Read?.ResourceId ?? Scope?.Resource.Id;
    public Guid? ActorId => Write?.ActorId ?? Delete?.ActorId;
    public bool? ExpectedAllowed => Read?.ExpectedAllowed ?? Write?.ExpectedAllowed ?? Delete?.ExpectedAllowed;
    public WriteEvidenceIssue? EvidenceIssue => Write?.Issue ?? Delete?.Issue;
    public bool? HasUnresolvedCleanup { get; }
    internal AccessRule? RecordedRule { get; }
}

public sealed record AssessmentCount(AssessmentOperation Operation, AssessmentSource Source, FindingVerdict Verdict, int Count);

public sealed class UnifiedDetectionReport
{
    internal UnifiedDetectionReport(string id, ImmutableArray<UnifiedAssessment> assessments)
    {
        Id = id;
        Assessments = assessments;
        Counts = assessments.GroupBy(item => (item.Operation, item.Source, item.Finding.Verdict))
            .OrderBy(group => group.Key.Operation).ThenBy(group => group.Key.Source).ThenBy(group => group.Key.Verdict)
            .Select(group => new AssessmentCount(group.Key.Operation, group.Key.Source, group.Key.Verdict, group.Count()))
            .ToImmutableArray();
    }

    public string Id { get; }
    public int Total => Assessments.Length;
    public ImmutableArray<UnifiedAssessment> Assessments { get; }
    public ImmutableArray<AssessmentCount> Counts { get; }
    public string Limitation => "Counts describe assessments by evidence source. Synthetic and recorded classifications do not establish newly discovered live vulnerabilities.";
}
