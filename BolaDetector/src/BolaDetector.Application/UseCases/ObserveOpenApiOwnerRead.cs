using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class ObserveOpenApiOwnerRead(ValidateOpenApiWorkflow workflow, IAuthorizationOracle oracle,
    IScenarioRequestExecutor requests, IReadEvidenceVerifier verifier)
{
    public async Task<OpenApiOwnerReadResult> ExecuteAsync(string specificationPath, string mappingPath, string operationKey,
        AuthorizationContext context, CancellationToken cancellationToken = default)
    {
        var (report, discovery, model) = await workflow.ExecuteWithContextAsync(specificationPath, mappingPath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!report.Succeeded)
            return new(OpenApiOwnerReadOutcome.Rejected, report, null, null, null, null, report.Diagnostics);

        if (context != AuthorizationContext.Owner)
            return Reject("OR_CONTEXT", "Select the permitted owner-baseline context.");

        var policy = report.Plan?.Cases.SingleOrDefault(item => item.OperationKey == operationKey &&
            item.Context == context && item.ExpectedAllowed && item.Objective == ReadVerificationObjective.VerifyLegitimateRead);
        var operation = discovery?.Operations.SingleOrDefault(item => item.Key == operationKey);
        if (policy is null || operation is null || model is null || operation.Metadata.OperationId is not { Length: > 0 } operationId ||
            operation.Metadata.Method != "GET" || policy.ResourceType != "document" ||
            !operation.Metadata.Responses.Any(response => response.Status == "200" &&
                response.Content.Any(media => media is { ContentType: "application/json", Schema.Type: "object" })) ||
            report.Consistency?.Succeeded != true)
            return Reject("OR_ELIGIBILITY", "Select an explicitly mapped and permitted Read operation with an operation identifier.");

        var parameters = report.Consistency.ParameterContracts.Single(item => item.OperationKey == operationKey);
        var identifier = parameters.Parameters.SingleOrDefault(item => item is
        { Required: true, Support: OpenApiParameterSupport.ConfirmedIdentifier, Identifier.Role: OpenApiIdentifierRole.Target });
        if (identifier?.Identifier is not { } binding)
            return Reject("OR_IDENTIFIER", "A confirmed target path parameter is required.");

        var path = operation.Path.Replace("{" + binding.ParameterName + "}", "{id}", StringComparison.Ordinal);
        var runtimeOperation = new ApiOperation(operationId, operation.Metadata.Method, "/secure" + path);
        if (path != "/documents/{id}" ||
            !model.Operations.Contains(new ConfiguredOperation(runtimeOperation, policy.ResourceType, policy.Action)))
            return Reject("OR_CORRESPONDENCE", "The selected operation must correspond to the secure fixture Read in the validated model.");

        var resource = model.Resources.SingleOrDefault(item => item.Id == "doc-1" && item.ResourceType == policy.ResourceType);
        var owner = model.Identities.SingleOrDefault(item => item.Name == "alice" && item.Identity.Id == resource?.OwnerId);
        if (resource is null || owner is null || !model.ProtectedProperties.Contains("title", StringComparer.Ordinal))
            return Reject("OR_FIXTURE", "The validated model must contain the seeded owner, document and protected title.");

        if (!oracle.IsAllowed(owner.Identity, resource, policy.Rule))
            return Reject("OR_CONTEXT", "The authorization model must permit the selected fixture owner.");

        var trace = new OpenApiOwnerReadTrace(operationId, operation.Metadata.Method, operation.Path, runtimeOperation.Path, policy, binding, resource.Id, owner.Name);
        var observed = await requests.ExecuteAsync(runtimeOperation, resource, owner.Identity, model, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        // The observed response is the baseline. This case requires no second identity or request.
        var evidence = verifier.Verify(resource.Id, observed, observed, model);
        var verdict = FindingAnalyzer.AnalyzeRead(policy.ExpectedAllowed, observed.Observation.StatusCode,
            evidence.BaselineVerified, evidence.ProtectedDataMatched, evidence.Fingerprint, observed.Observation.Error).Verdict;
        if (observed.Observation is not { Error: null, StatusCode: >= 200 and < 300 })
            return new(OpenApiOwnerReadOutcome.ObservationFailed, report, trace, observed.Observation, evidence.BaselineVerified, verdict,
                [.. report.Diagnostics, Error("OR_OBSERVATION", "The authorized local Read failed.")])
            { ReadEvidence = evidence.Details };

        if (!evidence.BaselineVerified || verdict != FindingVerdict.NoViolationObserved)
            return new(OpenApiOwnerReadOutcome.EvidenceIncomplete, report, trace, observed.Observation, evidence.BaselineVerified, verdict,
                [.. report.Diagnostics, Error("OR_EVIDENCE", "The response did not establish a verified owner baseline.")])
            { ReadEvidence = evidence.Details };

        return new(OpenApiOwnerReadOutcome.Verified, report, trace, observed.Observation, evidence.BaselineVerified, verdict, report.Diagnostics)
        { ReadEvidence = evidence.Details };

        OpenApiOwnerReadResult Reject(string code, string message) =>
            new(OpenApiOwnerReadOutcome.Rejected, report, null, null, null, null, [.. report.Diagnostics, Error(code, message)]);
    }

    private static OpenApiInspectionDiagnostic Error(string code, string message) =>
        new(code, OpenApiDiagnosticSeverity.Error, "$", message);
}
