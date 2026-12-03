using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class ObserveOpenApiLifecycleRead(ValidateOpenApiWorkflow workflow, ILiveRelatedResourceSequenceExecutor lifecycle,
    IAuthorizationOracle oracle, IScenarioRequestExecutor requests, ILifecycleReadEvidenceVerifier verifier)
{
    private const string Document = "/documents";
    private const string Attachment = "/documents/attachments";
    private const string RuntimeRoute = "/documents/{id}";
    private const string Owner = "alice";
    private const string Organization = "org-a";
    private static readonly Guid OwnerId = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid OrganizationId = new("00000000-0000-0000-0000-000000000001");

    public async Task<OpenApiLifecycleReadResult> ExecuteAsync(string specificationPath, string mappingPath, string operationKey,
        CancellationToken cancellationToken = default)
    {
        var stages = new Dictionary<LifecycleReadStage, LifecycleReadStageStatus>();
        var diagnostics = new List<OpenApiInspectionDiagnostic>();
        OpenApiWorkflowResult? report = null;
        LifecycleReadOperation? selection = null;
        LifecycleReadHistory? history = null;
        ImmutableArray<LifecycleResourceBinding> bindings = [];
        LifecycleReadBinding? readBinding = null;
        bool? allowed = null;
        ResponseObservation? observation = null;
        ReadEvidence? evidence = null;
        FindingVerdict? verdict = null;

        try
        {
            var validated = await workflow.ExecuteWithContextAsync(specificationPath, mappingPath, cancellationToken);
            report = validated.Report;
            diagnostics.AddRange(report.Diagnostics);
            var model = validated.Model;
            var owners = model?.Identities.Where(item => item.Name == Owner).ToArray();
            var owner = owners is [var fixtureOwner] ? fixtureOwner.Identity : null;
            selection = Select(report, validated.Discovery, model, operationKey);
            if (selection is null || model is null || owner is not { CredentialReference: "env:ALICE_TEST_USER" } ||
                owner.Id != OwnerId || owner.OrganizationId != OrganizationId ||
                !model.ProtectedProperties.SequenceEqual(["title"]))
            {
                Fail(LifecycleReadStage.Prerequisites, "LR_PROFILE", "A mapped local CRUD document owner Read and the fixture owner and title projection are required.");
                return Finish(OpenApiLifecycleReadOutcome.Invalid);
            }

            Complete(LifecycleReadStage.Prerequisites);
            var sequence = CreateSequence();
            var result = await lifecycle.ExecuteAsync(sequence, ObserveAsync, cancellationToken);
            history = new(result.ExecutionId, result.Relationships,
                [.. result.Resources.Select(item => new LifecycleReadResource(item.Definition, item.Identity, item.Recovered, item.Cleanup))],
                result.History, result.Failure, result.HasUnresolvedCleanup);
            if (!stages.ContainsKey(LifecycleReadStage.Lifecycle))
                Fail(LifecycleReadStage.Lifecycle, "LR_LIFECYCLE", "The lifecycle sequence did not establish a live observation point.");
            var cleanupConfirmed = bindings.All(binding => binding.ExecutionId == result.ExecutionId &&
                result.Resources.Count(item => item.Definition.Id == binding.LogicalResourceId &&
                    item.Identity == binding.Identity && item.CreationKey == binding.CreationKey &&
                    item.Cleanup == ResourceCleanupStatus.Completed) == 1);
            if (result.HasUnresolvedCleanup || !cleanupConfirmed)
                Fail(LifecycleReadStage.Cleanup, "LR_CLEANUP", "One or more resources have unresolved creation or cleanup.");
            else if (result.Resources.Any(item => item.Cleanup == ResourceCleanupStatus.Completed))
                Complete(LifecycleReadStage.Cleanup);

            return Finish(result.Cancelled ? OpenApiLifecycleReadOutcome.Cancelled :
                stages.GetValueOrDefault(LifecycleReadStage.Evidence) == LifecycleReadStageStatus.Completed &&
                stages.GetValueOrDefault(LifecycleReadStage.Cleanup) == LifecycleReadStageStatus.Completed &&
                result.Succeeded ? OpenApiLifecycleReadOutcome.Verified : OpenApiLifecycleReadOutcome.Incomplete);

            async Task ObserveAsync(RelatedResourceResult live, CancellationToken token)
            {
                Complete(LifecycleReadStage.Lifecycle);
                if (!TryBind(live, sequence, out var verifiedBindings, out var baseline) || baseline is null)
                {
                    Fail(LifecycleReadStage.Binding, "LR_BINDING", "Live observations do not establish a unique document and attachment binding for this execution.");
                    return;
                }

                bindings = verifiedBindings;
                var binding = bindings.Single(item => item.LogicalResourceId == selection.Identifier.ResourceKey);
                var resource = new TestResource(binding.Identity.Id.ToString("N"), OwnerId, OrganizationId, selection.Case.ResourceType);
                readBinding = new(binding, resource, selection);
                Complete(LifecycleReadStage.Binding);

                allowed = oracle.IsAllowed(owner, resource, selection.Case.Rule);
                if (allowed != true)
                {
                    Fail(LifecycleReadStage.Authorization, "LR_AUTHORIZATION", "The authorization oracle did not permit the bound Read.");
                    return;
                }
                Complete(LifecycleReadStage.Authorization);

                ObservedResponse observed;
                try
                {
                    observed = await requests.ExecuteAsync(selection.Operation, resource, owner, model, token);
                    token.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    Fail(LifecycleReadStage.Read, "LR_READ_CANCELLED", "The owner Read was cancelled.");
                    throw;
                }
                catch (Exception error) when (error is IOException or TimeoutException or InvalidOperationException or ArgumentException)
                {
                    Fail(LifecycleReadStage.Read, "LR_READ", "The owner Read could not be executed.");
                    return;
                }

                observation = observed.Observation;
                var expectedPath = RuntimeRoute.Replace("{id}", resource.Id, StringComparison.Ordinal);
                var httpSucceeded = observation is { Error: null, StatusCode: 200 } && observed.Path == expectedPath;
                if (httpSucceeded)
                    Complete(LifecycleReadStage.Read);
                else
                    Fail(LifecycleReadStage.Read, "LR_READ", "The owner Read did not return HTTP 200 at the bound route.");

                try
                {
                    evidence = verifier.VerifyDocument(baseline, observed, model);
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                {
                    Fail(LifecycleReadStage.Evidence, "LR_EVIDENCE", "The Read evidence could not be prepared.");
                    return;
                }
                verdict = FindingAnalyzer.AnalyzeRead(selection.Case.ExpectedAllowed, observation.StatusCode,
                    evidence.BaselineVerified, evidence.ProtectedDataMatched, evidence.Fingerprint, observation.Error).Verdict;
                evidence = evidence with { Fingerprint = null };
                if (httpSucceeded && evidence.ProtectedDataMatched && verdict == FindingVerdict.NoViolationObserved)
                    Complete(LifecycleReadStage.Evidence);
                else
                    Fail(LifecycleReadStage.Evidence, "LR_EVIDENCE", "The Read did not verify the resource identity and expected protected title.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            diagnostics.Add(new("LR_CANCELLED", OpenApiDiagnosticSeverity.Error, "$", "Execution was cancelled."));
            return Finish(OpenApiLifecycleReadOutcome.Cancelled);
        }

        void Complete(LifecycleReadStage stage) => stages[stage] = LifecycleReadStageStatus.Completed;
        void Fail(LifecycleReadStage stage, string code, string message)
        {
            stages[stage] = LifecycleReadStageStatus.Failed;
            diagnostics.Add(new(code, OpenApiDiagnosticSeverity.Error, "$", message));
        }

        OpenApiLifecycleReadResult Finish(OpenApiLifecycleReadOutcome outcome) =>
            new(outcome, report, selection, bindings, readBinding, allowed, observation, evidence, verdict, history,
                [.. Enum.GetValues<LifecycleReadStage>().Select(stage => new LifecycleReadStageResult(stage, stages.GetValueOrDefault(stage)))],
                [.. diagnostics]);
    }

    private static RelatedResourceSequence CreateSequence() =>
        new([new(Document, RelatedResourceType.Document), new(Attachment, RelatedResourceType.Attachment)],
            [new(Attachment, Document, ResourceRelationshipKind.ParentChild)],
            [new(Document, RelatedResourceOperation.Create, 17),
                new(Attachment, RelatedResourceOperation.Create, 23),
                new(Document, RelatedResourceOperation.Observe),
                new(Attachment, RelatedResourceOperation.Observe)]);

    private static LifecycleReadOperation? Select(OpenApiWorkflowResult report, OpenApiDiscoveryResult? discovery,
        ValidatedDetectionConfiguration? model, string operationKey)
    {
        var policy = report.Plan?.Cases.SingleOrDefault(item => item.OperationKey == operationKey &&
            item.Context == AuthorizationContext.Owner && item.ExpectedAllowed &&
            item.Objective == ReadVerificationObjective.VerifyLegitimateRead);
        var operation = discovery?.Operations.SingleOrDefault(item => item.Key == operationKey);
        var mapping = report.Mapping?.Operations.SingleOrDefault(item => item.OperationKey == operationKey);
        var contract = report.Consistency?.ParameterContracts.SingleOrDefault(item => item.OperationKey == operationKey);
        if (!report.Succeeded || policy?.ResourceType != "document" || model is null ||
            operation?.Metadata is not { Method: "GET", OperationId: { Length: > 0 } operationId } metadata ||
            mapping is not { TargetResourceKey: Document, AuthorizationResourceKey: Document } ||
            contract is not { Consistent: true, RequiresBody: false } ||
            !metadata.Responses.Any(response => response.Status == "200" &&
                response.Content.Any(media => media is { ContentType: "application/json", Schema.Type: "object" })))
            return null;

        var required = contract.Parameters.Where(parameter => parameter.Required).ToArray();
        if (required is not [
            {
                Support: OpenApiParameterSupport.ConfirmedIdentifier, Schema.Type: "string",
                Identifier: { Role: OpenApiIdentifierRole.Target, Location: "path", ResourceKey: Document } identifier
            }])
            return null;

        var servers = !metadata.Servers.IsEmpty ? metadata.Servers :
            !operation.PathServers.IsEmpty ? operation.PathServers : discovery!.Specification!.Servers;
        if (servers.Any(server => server is not ("/" or DetectionInputPolicy.LocalOrigin or DetectionInputPolicy.LocalOrigin + "/")) ||
            report.Diagnostics.Any(item => item.Code == "OA_URL_REDACTED") ||
            metadata.Security is not [{ Schemes: [{ Scheme: var scheme, Scopes.IsEmpty: true }] }] ||
            !discovery!.Specification!.SecuritySchemes.Any(item =>
                item.Name == scheme && item is { Type: "ApiKey", ParameterLocation: "header", ParameterName: "X-Test-User" }) ||
            operation.Path != "/documents/{" + identifier.ParameterName + "}")
            return null;

        var runtime = new ApiOperation(operationId, "GET", RuntimeRoute);
        return model.Operations.Contains(new ConfiguredOperation(runtime, policy.ResourceType, policy.Action))
            ? new(runtime, operation.Path, policy, identifier) : null;
    }

    private static bool TryBind(RelatedResourceResult live, RelatedResourceSequence sequence,
        out ImmutableArray<LifecycleResourceBinding> bindings, out ResourceState? baseline)
    {
        bindings = [];
        baseline = null;
        if (live.ExecutionId == Guid.Empty || live.Owner != Owner || live.Organization != Organization ||
            live.Cancelled || live.Failure is not null || live.Relationships.IsDefault ||
            !live.Relationships.SequenceEqual(sequence.Relationships) || live.Resources.IsDefault ||
            live.Resources.Length != sequence.Resources.Length || live.History.IsDefault ||
            live.History.Length != sequence.Steps.Length ||
            live.Resources.Select(item => item.Identity?.Id).Distinct().Count() != live.Resources.Length ||
            live.Resources.Select(item => item.CreationKey).Distinct().Count() != live.Resources.Length)
            return false;

        var verified = ImmutableArray.CreateBuilder<LifecycleResourceBinding>(sequence.Resources.Length);
        ResourceIdentity? document = null;
        for (var index = 0; index < sequence.Resources.Length; index++)
        {
            var definition = sequence.Resources[index];
            var matches = live.Resources.Where(item => item.Definition == definition).ToArray();
            if (matches is not [
                {
                    Cleanup: ResourceCleanupStatus.Required, Recovered: false, Identity: { } id,
                    LastConfirmedState: { } snapshot
                } item])
                return false;

            var parent = definition.Type == RelatedResourceType.Attachment ? document : null;
            if (id.Id == Guid.Empty || id.Type != definition.Type || item.CreationKey == Guid.Empty ||
                snapshot.ExpectedIdentity != id || snapshot.ExpectedParent != parent ||
                snapshot.ExpectedValue != sequence.Steps[index].Value || snapshot.Order != sequence.Resources.Length + index + 1 ||
                snapshot.Comparison != ResourceComparison.Initial || !item.Observations.SequenceEqual([snapshot]) ||
                snapshot.Observation is not { Availability: ResourceAvailability.Present, State: { } state } ||
                state.Identity != id || state.Owner != live.Owner || state.Organization != live.Organization ||
                state.Parent != parent || state.Value != snapshot.ExpectedValue ||
                live.History[index] != new RelatedResourceEvent(index + 1, definition.Id, "Create", "Succeeded") ||
                live.History[snapshot.Order - 1] != new RelatedResourceEvent(snapshot.Order, definition.Id, "Observe", "Succeeded"))
                return false;

            if (definition.Type == RelatedResourceType.Document)
            {
                document = id;
                baseline = state;
            }

            verified.Add(new(live.ExecutionId, definition.Id, id, state.Owner, state.Organization, state.Parent,
                item.CreationKey, snapshot.Order));
        }

        bindings = verified.MoveToImmutable();
        return true;
    }
}
