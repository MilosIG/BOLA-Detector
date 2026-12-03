using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum AuthorizationEvidenceSource { LogicalPlan, OwnerRuntime, ControlledIntegrationTest, Synthetic }
public enum AuthorizationVerificationOutcome { Unexecuted, Unsupported, Authorized, Enforced, Limited, PotentialViolation, ConfirmedViolation }

public sealed record AuthorizationVerification(string CaseId, string OperationKey, string ResourceType, AccessRule Rule,
    AuthorizationContext Context, bool ExpectedAllowed, AuthorizationEvidenceSource Source, AuthorizationVerificationOutcome Outcome,
    Guid? ExecutionId = null, string? OccurrenceId = null, string? LogicalResource = null, string? ResourceId = null,
    ReadSequenceActor? Actor = null, ReadSequenceActor? Owner = null, LifecycleReadOperation? Operation = null,
    FindingVerdict? Verdict = null, TraceEvidenceStatus EvidenceStatus = TraceEvidenceStatus.Incomplete,
    ResponseObservation? Observation = null, ReadEvidenceDetails? Evidence = null, TraceDiagnostic? Diagnostic = null);

// Transient input supplied by a project-owned fixture. This use case never dispatches a request.
public sealed record FixtureReadObservation(Guid ExecutionId, string Actor, string ResourceId, ObservedResponse Response);

public sealed class VerifyControlledAuthorization(IAuthorizationOracle oracle, IReadEvidenceVerifier evidence, TraceFindingEvidence tracer)
{
    public ImmutableArray<AuthorizationVerification> FromExecution(ExecutableSequenceGeneration generation, MultiIdentityReadResult? execution)
    {
        var trace = execution is null ? null : tracer.FromRuntime("generated-owner-sequence", execution);
        var sameDefinition = execution is not null && ReferenceEquals(execution.Workflow, generation.Workflow) &&
            ReferenceEquals(execution.ExecutedDefinition, generation.Sequence);
        var results = ImmutableArray.CreateBuilder<AuthorizationVerification>();
        foreach (var planned in generation.Steps.Where(step => step.OpenApiOperation is not null))
        {
            var profile = planned.OpenApiOperation!;
            var item = trace?.Steps.SingleOrDefault(step => step.Step.Id == planned.StepId);
            var valid = sameDefinition &&
                trace is not null && trace.Diagnostics.IsEmpty && item is { EvidenceStatus: TraceEvidenceStatus.Complete } &&
                item.OpenApiOperation == profile && item.Actor == planned.Actor && item.ExpectedAllowed == true &&
                item.Verdict is not null && item.Evidence?.Assessment.Read is not null;
            if (!valid)
            {
                var observed = sameDefinition ? item?.Evidence?.Assessment.Read?.Response : null;
                results.Add(Logical(profile.Case, observed is null ? AuthorizationVerificationOutcome.Unexecuted : AuthorizationVerificationOutcome.Limited,
                    "CV_RUNTIME", "A complete matching runtime observation is unavailable.") with
                {
                    Source = observed is null ? AuthorizationEvidenceSource.LogicalPlan : AuthorizationEvidenceSource.OwnerRuntime,
                    Observation = observed,
                    Operation = profile
                });
                continue;
            }

            var read = item!.Evidence!.Assessment.Read!;
            results.Add(new(profile.Case.Id, profile.Case.OperationKey, profile.Case.ResourceType, profile.Case.Rule,
                profile.Case.Context, true, AuthorizationEvidenceSource.OwnerRuntime, Outcome(true, item.Verdict!.Value),
                trace!.ExecutionId, item.OccurrenceId, item.Step.Resource, read.ResourceId, item.Actor, item.Owner, profile,
                item.Verdict, item.EvidenceStatus, read.Response, read.ReadEvidence));
        }
        foreach (var item in generation.LogicalOnlyCases)
            results.Add(Logical(item, AuthorizationVerificationOutcome.Unexecuted, "CV_LOGICAL", "The generated sequence contains no observation for this case."));
        return results.ToImmutable();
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
        var emptyRejection = !allowed && response.StatusCode is 401 or 403 or 404 &&
            response.BodyBytes == 0 && actual.Response.Body == "";
        var comparable = compared.BaselineVerified && response.Error is null &&
            (emptyRejection || (semantic && response.StatusCode is >= 200 and < 300));
        var verdict = FindingAnalyzer.AnalyzeRead(allowed, response.StatusCode, compared.BaselineVerified,
            compared.ProtectedDataMatched, null, !comparable).Verdict;
        return new(expected.Id, expected.OperationKey, expected.ResourceType, expected.Rule, expected.Context, allowed, source,
            Outcome(allowed, verdict), actual.ExecutionId, $"{actual.ExecutionId:N}/{expected.Id}/{actor.Identity.Id:N}/{runtimeId:N}",
            logicalResource, actual.ResourceId, Describe(actor), Describe(owner), profile with { Case = expected }, verdict,
            comparable ? TraceEvidenceStatus.Complete : TraceEvidenceStatus.Incomplete, response, details,
            comparable ? null : new("CV_EVIDENCE", null, "The fixture responses lack a sufficient scoped baseline or measured comparison."));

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
