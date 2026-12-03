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
            selection = LocalOpenApiDocumentReadProfile.Select(report, validated.Discovery, model, operationKey);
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
                if (live.Owner != Owner || live.Organization != Organization ||
                    !LiveReadResourceBindings.TryBind(live, sequence, _ => Owner, out var verifiedBindings))
                {
                    Fail(LifecycleReadStage.Binding, "LR_BINDING", "Live observations do not establish a unique document and attachment binding for this execution.");
                    return;
                }

                bindings = [.. sequence.Resources.Select(item => verifiedBindings[item.Id].Binding)];
                var (binding, baseline) = verifiedBindings[selection.Identifier.ResourceKey];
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
}
