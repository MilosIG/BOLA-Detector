using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum AuthorizationEvidenceSource { LogicalPlan, OwnerRuntime, ControlledIntegrationTest, Synthetic, Recorded }
public enum AuthorizationVerificationOutcome { Unexecuted, Unsupported, Authorized, Enforced, Limited, PotentialViolation, ConfirmedViolation }

public sealed record AuthorizationVerification(string CaseId, string OperationKey, string ResourceType, AccessRule Rule,
    AuthorizationContext Context, bool ExpectedAllowed, AuthorizationEvidenceSource Source, AuthorizationVerificationOutcome Outcome,
    Guid? ExecutionId = null, string? OccurrenceId = null, string? LogicalResource = null, string? ResourceId = null,
    ReadSequenceActor? Actor = null, ReadSequenceActor? Owner = null, LifecycleReadOperation? Operation = null,
    FindingVerdict? Verdict = null, TraceEvidenceStatus EvidenceStatus = TraceEvidenceStatus.Incomplete,
    ResponseObservation? Observation = null, ReadEvidenceDetails? Evidence = null, TraceDiagnostic? Diagnostic = null)
{
    public AssessmentOperation OperationType { get; init; }
    public string? OperationProvenance { get; init; }
    public string? LogicalId { get; init; }
    public string? StepId { get; init; }
    public RecordedWriteAssessment? Write { get; init; }
    public RecordedDeleteAssessment? Delete { get; init; }
    public RuntimeMutationOrders? MutationOrders { get; init; }
}

public sealed record PreparedStateChangeVerification(string AssessmentId, AuthorizationEvidenceSource Source,
    AuthorizationContext Context, Guid ActorOrganizationId, AccessRule? Rule, AuthorizationVerificationOutcome Outcome,
    UnifiedAssessment Assessment, int? BeforeOrder, int OperationOrder, int? AfterOrder)
{
    public TraceEvidenceStatus EvidenceStatus => Assessment.EvidenceIssue == WriteEvidenceIssue.None
        ? TraceEvidenceStatus.Complete : TraceEvidenceStatus.Incomplete;
}

// Transient input supplied by a project-owned fixture. This use case never dispatches a request.
public sealed record FixtureReadObservation(Guid ExecutionId, string Actor, string ResourceId, ObservedResponse Response);

public sealed class VerifyControlledAuthorization(IAuthorizationOracle oracle, IReadEvidenceVerifier evidence, TraceFindingEvidence tracer,
    RunUnifiedDetectionAnalysis? analysis)
{
    public VerifyControlledAuthorization(IAuthorizationOracle oracle, IReadEvidenceVerifier evidence, TraceFindingEvidence tracer)
        : this(oracle, evidence, tracer, null) { }

    public ImmutableArray<AuthorizationVerification> FromExecution(ExecutableSequenceGeneration generation, MultiIdentityReadResult? execution)
    {
        var trace = execution is null ? null : tracer.FromRuntime("generated-owner-sequence", execution);
        var sameDefinition = execution is not null && ReferenceEquals(execution.Workflow, generation.Workflow) &&
            ReferenceEquals(execution.ExecutedDefinition, generation.Sequence);
        var results = ImmutableArray.CreateBuilder<AuthorizationVerification>();
        foreach (var planned in generation.Steps)
        {
            var profile = planned.OpenApiOperation;
            var definition = generation.Sequence!.Steps.Single(step => step.Id == planned.StepId);
            var item = trace?.Steps.SingleOrDefault(step => step.Step.Id == planned.StepId);
            var observed = sameDefinition && item?.Evidence is not null;
            var matched = observed && trace!.Diagnostics.IsEmpty && item!.OpenApiOperation == profile &&
                item.Actor == planned.Actor && item.ExpectedAllowed == planned.ExpectedAllowed &&
                item.Evidence!.Assessment.Operation == definition.Operation && item.Evidence.Rule == planned.Rule &&
                item.Step.Resource == definition.Resource && item.Step.OperationKey == definition.OperationKey;
            var accepted = matched ? item!.Evidence : null;
            var verdict = matched ? item!.Verdict : null;
            var status = matched ? item!.EvidenceStatus : TraceEvidenceStatus.Incomplete;
            var occurred = sameDefinition && item?.Outcome is IdentityReadOutcome.Failed or IdentityReadOutcome.Cancelled;
            var outcome = verdict.HasValue && status == TraceEvidenceStatus.Complete
                ? Outcome(planned.ExpectedAllowed, verdict.Value)
                : observed || occurred ? AuthorizationVerificationOutcome.Limited : AuthorizationVerificationOutcome.Unexecuted;
            results.Add(new(profile?.Case.Id ?? planned.StepId, definition.OperationKey, planned.Rule.ResourceType, planned.Rule,
                planned.Context, planned.ExpectedAllowed, observed ? AuthorizationEvidenceSource.OwnerRuntime : AuthorizationEvidenceSource.LogicalPlan,
                outcome, matched ? trace!.ExecutionId : null, matched ? item!.OccurrenceId : null,
                definition.Resource, accepted?.Resource.Identity.Id.ToString("N"), planned.Actor, matched ? item!.Owner : null,
                profile, verdict, status, accepted?.Assessment.Read?.Response, accepted?.Assessment.Read?.ReadEvidence,
                status == TraceEvidenceStatus.Complete ? null : new("CV_RUNTIME", planned.StepId, "Complete matching runtime evidence is unavailable."))
            {
                OperationType = definition.Operation,
                OperationProvenance = accepted?.OperationProvenance ?? (profile is null ? definition.OperationKey : "OpenApi"),
                LogicalId = matched ? item!.LogicalId : null,
                StepId = planned.StepId,
                Write = accepted?.Assessment.Write,
                Delete = accepted?.Assessment.Delete,
                MutationOrders = accepted?.MutationOrders
            });
        }
        foreach (var item in generation.LogicalOnlyCases)
            results.Add(Logical(item, AuthorizationVerificationOutcome.Unexecuted, "CV_LOGICAL", "The generated sequence contains no observation for this case."));
        return results.ToImmutable();
    }

    public PreparedStateChangeVerification FromPrepared(DetectionAssessmentInput input)
    {
        var (actor, resource, rule) = input switch
        {
            WriteAssessmentInput write => (write.Operation.Actor, write.Operation.Scope.Resource, write.Operation.Rule),
            DeleteAssessmentInput delete => (delete.Operation.Actor, delete.Operation.Scope.Resource, delete.Operation.Rule),
            _ => throw new ArgumentException("A recorded or synthetic Write or Delete input is required.", nameof(input))
        };
        var assessment = (analysis ?? throw new InvalidOperationException("Unified evidence analysis is required."))
            .Execute(input.Id, [input]).Assessments.Single();
        var source = assessment.Source == AssessmentSource.Synthetic ? AuthorizationEvidenceSource.Synthetic : AuthorizationEvidenceSource.Recorded;
        var outcome = assessment.ExpectedAllowed is { } allowed && assessment.EvidenceIssue == WriteEvidenceIssue.None
            ? Outcome(allowed, assessment.Finding.Verdict)
            : AuthorizationVerificationOutcome.Limited;
        return new(input.Id, source, AnalyzeOpenApiCoverage.Classify(actor, resource), actor.OrganizationId, rule, outcome, assessment,
            assessment.Write?.BeforeOrder ?? assessment.Delete?.BeforeOrder,
            assessment.Write?.OperationOrder ?? assessment.Delete!.OperationOrder,
            assessment.Write?.AfterOrder ?? assessment.Delete?.AfterOrder);
    }

    public AuthorizationVerification FromFixture(ExecutableSequenceGeneration generation, LogicalReadVerificationCase expected,
        string logicalResource, AuthorizationEvidenceSource source, FixtureReadObservation baseline, FixtureReadObservation actual)
    {
        var model = generation.Model;
        var resource = generation.Sequence?.Resources.SingleOrDefault(item => item.Id == logicalResource);
        var profile = generation.Steps.FirstOrDefault(item => item.OpenApiOperation?.Case.OperationKey == expected.OperationKey)?.OpenApiOperation;
        if (source is not (AuthorizationEvidenceSource.ControlledIntegrationTest or AuthorizationEvidenceSource.Synthetic) ||
            model is null || resource is not { Type: RelatedResourceType.Document } || profile is null ||
            generation.Workflow?.Plan?.Cases.Contains(expected) != true)
            return Logical(expected, AuthorizationVerificationOutcome.Unsupported, "CV_PROFILE", "The observation does not refer to a supported fixture case.");

        var owner = model.Identities.SingleOrDefault(item => item.Name == resource.Owner);
        var actor = model.Identities.SingleOrDefault(item => item.Name == actual.Actor);
        if (owner is null || actor is null || !Guid.TryParseExact(actual.ResourceId, "N", out var runtimeId) || runtimeId == Guid.Empty ||
            baseline.ExecutionId == Guid.Empty || baseline.ExecutionId != actual.ExecutionId ||
            baseline.Actor != owner.Name || baseline.ResourceId != actual.ResourceId)
            return InvalidScope();

        var path = profile.Operation.Path.Replace("{id}", actual.ResourceId, StringComparison.Ordinal);
        var target = new TestResource(actual.ResourceId, owner.Identity.Id, owner.Identity.OrganizationId, expected.ResourceType);
        var allowed = oracle.IsAllowed(actor.Identity, target, expected.Rule);
        if (baseline.Response.Path != path || actual.Response.Path != path || allowed != expected.ExpectedAllowed ||
            AnalyzeOpenApiCoverage.Classify(actor.Identity, target) != expected.Context)
            return InvalidScope();

        var compared = evidence.Verify(actual.ResourceId, baseline.Response, actual.Response, model);
        var response = actual.Response.Observation;
        var details = compared.Details;
        var semantic = details is { Actual.ResourceIdentityVerified: true, ComparisonCompleteness: ReadEvidenceCompleteness.Complete };
        var emptyRejection = !allowed && response.StatusCode == 403 &&
            response.BodyBytes == 0 && actual.Response.Body == "";
        var comparable = compared.BaselineVerified && response.Error is null &&
            (emptyRejection || (semantic && response.StatusCode is >= 200 and < 300));
        var verdict = FindingAnalyzer.AnalyzeRead(allowed, response.StatusCode, compared.BaselineVerified,
            compared.ProtectedDataMatched, null, !comparable).Verdict;
        return new(expected.Id, expected.OperationKey, expected.ResourceType, expected.Rule, expected.Context, allowed, source,
            Outcome(allowed, verdict), actual.ExecutionId, $"{actual.ExecutionId:N}/{expected.Id}/{actor.Identity.Id:N}/{runtimeId:N}",
            logicalResource, actual.ResourceId, Describe(actor), Describe(owner), profile with { Case = expected }, verdict,
            comparable ? TraceEvidenceStatus.Complete : TraceEvidenceStatus.Incomplete, response, details,
            comparable ? null : new("CV_EVIDENCE", null, response.StatusCode switch
            {
                401 => "The observation does not establish that the requesting identity was authenticated.",
                404 => "The observation does not establish that authorization caused the resource to be unavailable.",
                _ => "The fixture responses lack a sufficient scoped baseline or measured comparison."
            }));

        AuthorizationVerification InvalidScope() =>
            Logical(expected, AuthorizationVerificationOutcome.Limited, "CV_SCOPE", "Fixture actor, resource, operation or execution references are inconsistent.")
                with
            { Source = source, EvidenceStatus = TraceEvidenceStatus.Incomplete };
    }

    private static ReadSequenceActor Describe(ConfiguredIdentity identity) =>
        new(identity.Name, identity.Identity.Id, identity.Identity.OrganizationId);

    private static AuthorizationVerification Logical(LogicalReadVerificationCase item, AuthorizationVerificationOutcome outcome,
        string code, string message) =>
        new(item.Id, item.OperationKey, item.ResourceType, item.Rule, item.Context, item.ExpectedAllowed,
            AuthorizationEvidenceSource.LogicalPlan, outcome, EvidenceStatus: TraceEvidenceStatus.PolicyOnly,
            Diagnostic: new(code, null, message));

    private static AuthorizationVerificationOutcome Outcome(bool expected, FindingVerdict verdict) => verdict switch
    {
        FindingVerdict.NoViolationObserved => expected ? AuthorizationVerificationOutcome.Authorized : AuthorizationVerificationOutcome.Enforced,
        FindingVerdict.ConfirmedViolation => AuthorizationVerificationOutcome.ConfirmedViolation,
        FindingVerdict.PotentialViolation => AuthorizationVerificationOutcome.PotentialViolation,
        _ => AuthorizationVerificationOutcome.Limited
    };
}
