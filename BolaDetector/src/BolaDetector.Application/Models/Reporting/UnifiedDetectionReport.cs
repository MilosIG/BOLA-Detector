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
        AccessRule? recordedRule = null, Guid? actorOrganizationId = null, LifecycleReadHistory? lifecycle = null)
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
        ActorOrganizationId = actorOrganizationId ?? read?.ExecutionTrace?.Actor?.OrganizationId;
        Lifecycle = lifecycle;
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
    public Guid? ActorId => Write?.ActorId ?? Delete?.ActorId ?? Read?.ExecutionTrace?.Actor?.Id;
    public Guid? ActorOrganizationId { get; }
    public Guid? FindingId => Read?.ExecutionTrace?.Finding?.Id;
    public ExecutionStatus? ExecutionStatus => Read?.ExecutionTrace?.Status;
    public TestResource? Resource => Scope?.Resource ?? Read?.ExecutionTrace?.Resource;
    public AccessRule? Rule => RecordedRule;
    public AuthorizationContext? AuthorizationContext => ActorId is { } actor && ActorOrganizationId is { } organization && Resource is { } resource
        ? AnalyzeOpenApiCoverage.Classify(actor, organization, resource) : null;
    public LifecycleReadHistory? Lifecycle { get; }
    public bool? ExpectedAllowed => Read?.ExpectedAllowed ?? Write?.ExpectedAllowed ?? Delete?.ExpectedAllowed;
    public WriteEvidenceIssue? EvidenceIssue => Write?.Issue ?? Delete?.Issue;
    public bool? HasUnresolvedCleanup { get; }
    internal AccessRule? RecordedRule { get; }
}

public sealed record AssessmentCount(AssessmentOperation Operation, AssessmentSource Source, FindingVerdict Verdict, int Count);

public sealed class UnifiedDetectionReport
{
    internal UnifiedDetectionReport(string id, ImmutableArray<UnifiedAssessment> assessments, UnifiedReportSections? sections = null)
    {
        Id = id;
        Assessments = assessments;
        Sections = sections;
        Counts = assessments.GroupBy(item => (item.Operation, item.Source, item.Finding.Verdict))
            .OrderBy(group => group.Key.Operation).ThenBy(group => group.Key.Source).ThenBy(group => group.Key.Verdict)
            .Select(group => new AssessmentCount(group.Key.Operation, group.Key.Source, group.Key.Verdict, group.Count()))
            .ToImmutableArray();
        Coverage = UnifiedReportCoverage.From(assessments, sections?.Verification ?? []);
    }

    public string Id { get; }
    public int Total => Assessments.Length;
    public ImmutableArray<UnifiedAssessment> Assessments { get; }
    public ImmutableArray<AssessmentCount> Counts { get; }
    public UnifiedReportCoverage Coverage { get; }
    public UnifiedReportSections? Sections { get; }
    public string Consistency => "Validated supplied associations; unavailable metadata remains unset.";
    public string Limitation => "Counts describe assessments by evidence source. Synthetic and recorded classifications do not establish newly discovered live vulnerabilities. NoViolationObserved does not establish API security.";
}
