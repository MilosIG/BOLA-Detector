using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed record DetectionExecutionTrace(
    Guid ExecutionId, Guid ScenarioId, ExecutionStatus Status, VulnerabilityFinding? Finding,
    ApiOperation? Operation, TestResource? Resource, ReadSequenceActor? Actor, ReadSequenceActor? Owner, AccessRule? Rule,
    ReadEvidence? Evidence);
