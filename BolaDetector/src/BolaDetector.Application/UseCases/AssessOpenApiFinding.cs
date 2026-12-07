using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum OpenApiFindingCorrespondence { Verified, Missing, Inconsistent, IncompleteEvidence, Unexecuted, Unsupported }

public sealed record OpenApiFindingEvidence(
    Guid? FindingId, Guid? ExecutionId, Guid? ScenarioId, string? OccurrenceId,
    ApiOperation? Operation, string? ResourceType, string? ResourceId, ReadSequenceActor? Actor,
    ReadSequenceActor? Owner, AccessRule? Rule, bool? ExpectedAllowed, AuthorizationEvidenceSource? Source,
    FindingVerdict? Verdict, ResponseObservation? Observation, ReadEvidenceDetails? Evidence,
    LifecycleReadResource? Lifecycle = null, PreparedCaptureComparison? CaptureComparison = null);

public sealed record OpenApiFindingAssessment(
    OpenApiFindingCorrespondence Correspondence, string? OperationKey, string? VerificationCaseId,
    OpenApiFindingEvidence Evidence, ImmutableArray<TraceDiagnostic> Diagnostics)
{
    public string Limitation => "Correspondence concerns existing evidence. It does not establish that OpenAPI generated the observed request.";
}

public sealed class AssessOpenApiFinding(VerifyControlledAuthorization verification)
{
    public OpenApiFindingAssessment FromConfigured(OpenApiWorkflowResult workflow, ScenarioResult scenario, bool recorded = false)
    {
        var trace = scenario.ExecutionTrace;
        var resource = trace?.Resource;
        var operation = trace?.Operation;
        var evidence = new OpenApiFindingEvidence(trace?.Finding?.Id, trace?.ExecutionId, trace?.ScenarioId, null,
            operation, resource?.ResourceType, resource?.Id, trace?.Actor, trace?.Owner, trace?.Rule,
            scenario.ExpectedAllowed, recorded ? AuthorizationEvidenceSource.Recorded
                : trace is null ? null : AuthorizationEvidenceSource.ConfiguredRuntime,
            scenario.Verdict, scenario.Response, trace?.Evidence?.Details ?? scenario.ReadEvidence);
        if (trace is not { Actor: { } actor, Owner: { } owner, Rule: { } rule } || resource is null || operation is null ||
            trace.ExecutionId == Guid.Empty || trace.ScenarioId == Guid.Empty)
            return Result(OpenApiFindingCorrespondence.Missing, evidence, "OF_METADATA", "Configured execution metadata is unavailable.");

        if (resource.Id != scenario.ResourceId || owner.Id != resource.OwnerId || owner.OrganizationId != resource.OrganizationId ||
            actor.Name != scenario.TestUser || operation.Method != scenario.Method ||
            operation.Method != "GET" || !DetectionInputPolicy.IsSupportedRoute(operation.Path) ||
            !DetectionInputPolicy.IsSupportedResourceId(resource.Id) ||
            operation.Path.Replace("{id}", Uri.EscapeDataString(resource.Id), StringComparison.Ordinal) != scenario.Path ||
            (trace.Finding is { } finding && (finding.ExecutionId != trace.ExecutionId || finding.Id == Guid.Empty ||
                finding.Verdict != scenario.Verdict || !IsFinding(finding.Verdict))) ||
            (scenario.ExpectedAllowed && IsFinding(scenario.Verdict)))
            return Result(OpenApiFindingCorrespondence.Inconsistent, evidence, "OF_EXECUTION", "Operation, resource, actor or finding does not match the execution.");

        var context = AnalyzeOpenApiCoverage.Classify(actor.Id, actor.OrganizationId, resource);
        return Match(workflow, evidence, $"{operation.Method} {operation.Path}", null, context, null,
            trace.Status == ExecutionStatus.Completed && scenario.Response.Error is null &&
            trace.Evidence is { BaselineVerified: true } && scenario.Verdict != FindingVerdict.LimitedVerification &&
            (scenario.Verdict != FindingVerdict.ConfirmedViolation || trace.Evidence.ProtectedDataMatched) &&
            (!IsFinding(scenario.Verdict) || trace.Finding is not null));
    }

    public OpenApiFindingAssessment FromCapture(ExecutableSequenceGeneration generation, FixtureReadCapture capture) =>
        FromCorrelation(generation, verification.FromCapture(generation, capture), capture.Source);

    public OpenApiFindingAssessment FromRecorded(ExecutableSequenceGeneration generation, RedactedCapturePayload capture) =>
        FromCorrelation(generation, verification.FromRedactedCapture(generation, capture),
            capture.Source == AuthorizationEvidenceSource.ControlledIntegrationTest ? AuthorizationEvidenceSource.Recorded : capture.Source);

    public ImmutableArray<OpenApiFindingAssessment> FromExecution(ExecutableSequenceGeneration generation, MultiIdentityReadResult? execution) =>
        [.. verification.FromExecution(generation, execution).Select(item =>
        {
            var lifecycle = item.ExecutionId is { } id && execution?.Lifecycle is { } history && history.ExecutionId == id
                ? history.Resources.SingleOrDefault(resource => resource.Definition.Id == item.LogicalResource &&
                    resource.Identity?.Id.ToString("N") == item.ResourceId)
                : null;
            return FromVerification(generation.Workflow, item, lifecycle);
        })];

    private static OpenApiFindingAssessment FromCorrelation(ExecutableSequenceGeneration generation,
        FixtureReadCorrelation correlation, AuthorizationEvidenceSource suppliedSource)
    {
        var source = suppliedSource is AuthorizationEvidenceSource.ControlledIntegrationTest or
            AuthorizationEvidenceSource.Recorded or AuthorizationEvidenceSource.Synthetic ? suppliedSource : (AuthorizationEvidenceSource?)null;
        if (correlation.Verification is { } item)
        {
            var assessment = FromVerification(generation.Workflow, item);
            return assessment with { Evidence = assessment.Evidence with { Source = source } };
        }

        return Result(OpenApiFindingCorrespondence.Missing,
            new(null, null, null, null, null, null, null, null, null, null, null, source, null, null, null),
            correlation.Diagnostic?.Code ?? "OF_METADATA", "A scoped verification result is unavailable.");
    }

    private static OpenApiFindingAssessment FromVerification(OpenApiWorkflowResult? workflow, AuthorizationVerification item,
        LifecycleReadResource? lifecycle = null)
    {
        var evidence = new OpenApiFindingEvidence(null, item.ExecutionId, null, item.OccurrenceId,
            item.Operation?.Operation, item.ResourceType, item.ResourceId, item.Actor, item.Owner, item.Rule,
            item.ExpectedAllowed, item.Source, item.Verdict, item.Observation, item.Evidence, lifecycle, item.PreparedCapture);

        if (item.Diagnostic?.Code is "CV_SCOPE" or "CV_CAPTURE_SCOPE" or "CV_PAIR")
            return Result(OpenApiFindingCorrespondence.Inconsistent, evidence, item.Diagnostic.Code, item.Diagnostic.Message);
        if (item.Outcome == AuthorizationVerificationOutcome.Unsupported || item.OperationType != AssessmentOperation.Read)
            return Result(OpenApiFindingCorrespondence.Unsupported, evidence, "OF_PROFILE", "The case is outside the supported OpenAPI Read profile.");

        return Match(workflow, evidence, item.OperationKey, item.CaseId, item.Context, item.Diagnostic,
            item.EvidenceStatus == TraceEvidenceStatus.Complete && item.ExecutionId is not null &&
            item.ResourceId is not null && item.Actor is not null && item.Owner is not null && item.Observation is not null,
            item.Outcome == AuthorizationVerificationOutcome.Unexecuted);
    }

    private static OpenApiFindingAssessment Match(OpenApiWorkflowResult? workflow, OpenApiFindingEvidence evidence,
        string operationKey, string? caseId, AuthorizationContext context, TraceDiagnostic? diagnostic,
        bool complete, bool unexecuted = false)
    {
        if (workflow is not
            {
                Succeeded: true, Mapping: { Outcome: OpenApiMappingOutcome.Valid } mapping,
                Plan: { Succeeded: true } plan, Consistency.Succeeded: true
            })
            return Result(OpenApiFindingCorrespondence.Missing, evidence, "OF_MAPPING", "A validated OpenAPI mapping and plan are unavailable.");
        var operations = mapping.Operations.Where(item => item.OperationKey == operationKey ||
            (caseId is null && MatchesConfiguredRoute(workflow.Consistency, item.OperationKey, operationKey))).Take(2).ToArray();
        if (operations.Length == 0)
            return Result(OpenApiFindingCorrespondence.Missing, evidence, "OF_OPERATION", "No matching OpenAPI operation is mapped.");
        if (operations.Length > 1)
            return Result(OpenApiFindingCorrespondence.Inconsistent, evidence, "OF_AMBIGUOUS", "The OpenAPI operation is ambiguous.");
        var operation = operations[0];
        operationKey = operation.OperationKey;
        if (operation.Action != OpenApiOperationMeaning.Read || operation.ExclusionReason is not null)
            return Result(OpenApiFindingCorrespondence.Unsupported, evidence, "OF_PROFILE", "The mapped operation is outside the supported Read profile.");
        if (operation.Rule != evidence.Rule || operation.TargetResourceType != evidence.ResourceType)
            return Result(OpenApiFindingCorrespondence.Inconsistent, evidence, "OF_POLICY", "The resource type or rule differs from the validated mapping.");
        var cases = plan.Cases.Where(item => item.OperationKey == operationKey && item.Context == context).Take(2).ToArray();
        if (cases.Length == 0)
            return Result(OpenApiFindingCorrespondence.Missing, evidence, "OF_CASE", "The plan has no matching authorization context.", operationKey);
        if (cases.Length > 1 || cases[0].Rule != evidence.Rule || cases[0].ExpectedAllowed != evidence.ExpectedAllowed ||
            (caseId is not null && cases[0].Id != caseId))
            return Result(OpenApiFindingCorrespondence.Inconsistent, evidence, "OF_CASE", "The authorization case is inconsistent or ambiguous.", operationKey);

        var status = unexecuted ? OpenApiFindingCorrespondence.Unexecuted
            : complete ? OpenApiFindingCorrespondence.Verified : OpenApiFindingCorrespondence.IncompleteEvidence;
        if (!complete)
            diagnostic ??= new("OF_EVIDENCE", null, "Complete observed evidence is unavailable.");
        return new(status, operationKey, cases[0].Id, evidence, diagnostic is null ? [] : [diagnostic]);
    }

    internal static bool MatchesConfiguredRoute(OpenApiWorkflowConsistency consistency, string mappedKey, string configuredKey)
    {
        var identifiers = consistency.ParameterContracts.Where(contract => contract.OperationKey == mappedKey && contract.Consistent)
            .SelectMany(contract => contract.Parameters)
            .Where(parameter => parameter is
            {
                Support: OpenApiParameterSupport.ConfirmedIdentifier,
                Identifier: { Location: "path", Role: OpenApiIdentifierRole.Target }
            }).Take(2).ToArray();
        return identifiers.Length == 1 &&
            mappedKey.Replace("{" + identifiers[0].Name + "}", "{id}", StringComparison.Ordinal) == configuredKey;
    }

    private static OpenApiFindingAssessment Result(OpenApiFindingCorrespondence status, OpenApiFindingEvidence evidence,
        string code, string message, string? operationKey = null) =>
        new(status, operationKey, null, evidence, [new(code, null, message)]);

    private static bool IsFinding(FindingVerdict verdict) =>
        verdict is FindingVerdict.ConfirmedViolation or FindingVerdict.PotentialViolation;
}
