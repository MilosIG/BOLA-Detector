using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class RunMultiIdentityReadSequence(ValidateOpenApiWorkflow workflow, IOwnerRelatedResourceSequenceExecutor lifecycle,
    IAuthorizationOracle oracle, IScenarioRequestExecutor requests, ILifecycleReadEvidenceVerifier evidenceVerifier,
    RunUnifiedDetectionAnalysis? unified)
{
    public RunMultiIdentityReadSequence(ValidateOpenApiWorkflow workflow, IOwnerRelatedResourceSequenceExecutor lifecycle,
        IAuthorizationOracle oracle, IScenarioRequestExecutor requests, ILifecycleReadEvidenceVerifier evidenceVerifier)
        : this(workflow, lifecycle, oracle, requests, evidenceVerifier, null) { }

    public Task<MultiIdentityReadResult> ExecuteAsync(string specificationPath, string mappingPath, MultiIdentityReadSequence sequence,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(specificationPath, mappingPath, sequence, null, cancellationToken);

    internal Task<MultiIdentityReadResult> ExecuteAsync(string specificationPath, string mappingPath, MultiIdentityReadSequence sequence,
        Func<OpenApiWorkflowResult, OpenApiDiscoveryResult?, ValidatedDetectionConfiguration, bool>? validateContext,
        CancellationToken cancellationToken) =>
        ExecuteCoreAsync(sequence, () => workflow.ExecuteWithContextAsync(specificationPath, mappingPath, cancellationToken),
            validateContext, cancellationToken);

    public Task<MultiIdentityReadResult> ExecuteGeneratedAsync(ExecutableSequenceGeneration generated,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(generated);
        if (generated.Sequence is not { } sequence || generated.Workflow is not { } report || generated.Model is null)
            return Task.FromResult(new MultiIdentityReadResult(OpenApiLifecycleReadOutcome.Invalid, generated.Workflow, [], [], [],
                null, [new("MS_GENERATION", OpenApiDiagnosticSeverity.Error, "$", "A validated generated sequence is required.")]));

        return ExecuteCoreAsync(sequence,
            () => Task.FromResult<(OpenApiWorkflowResult, OpenApiDiscoveryResult?, ValidatedDetectionConfiguration?)>(
                (report, generated.Discovery, generated.Model)), null, cancellationToken);
    }

    private async Task<MultiIdentityReadResult> ExecuteCoreAsync(MultiIdentityReadSequence sequence,
        Func<Task<(OpenApiWorkflowResult Report, OpenApiDiscoveryResult? Discovery, ValidatedDetectionConfiguration? Model)>> loadContext,
        Func<OpenApiWorkflowResult, OpenApiDiscoveryResult?, ValidatedDetectionConfiguration, bool>? validateContext,
        CancellationToken cancellationToken)
    {
        OpenApiWorkflowResult? report = null;
        LifecycleReadHistory? history = null;
        ImmutableArray<ReadSequenceResourceOwner> resourceOwners = [];
        ImmutableArray<LifecycleResourceBinding> bindings = [];
        var diagnostics = new List<OpenApiInspectionDiagnostic>();
        var steps = new List<IdentityReadStepResult>();
        var completed = new HashSet<string>(StringComparer.Ordinal);
        ValidatedDetectionConfiguration? executionModel = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var validated = await loadContext();
            report = validated.Report;
            diagnostics.AddRange(report.Diagnostics);
            var runtime = lifecycle as IOwnerRuntimeResourceSequenceExecutor;
            var supportsMutations = runtime is not null && unified is not null;
            string? dependencyError = null;
            if (validated.Model is not { } model || !report.Succeeded ||
                !TryPlan(sequence, report, validated.Discovery, model, supportsMutations, out var plan, out dependencyError))
            {
                Error("MS_DEFINITION", dependencyError ?? "The sequence requires unique identities, ordered dependencies, and supported local owner operations.");
                return Finish(OpenApiLifecycleReadOutcome.Invalid);
            }

            if (validateContext is not null && !validateContext(report, validated.Discovery, model))
            {
                Error("MS_CONTEXT", "The validated owner identities, rules or mapped operations differ from the reproduction definition.");
                return Finish(OpenApiLifecycleReadOutcome.Invalid);
            }

            executionModel = model;
            resourceOwners = [.. sequence.Resources.Select(resource => new ReadSequenceResourceOwner(resource.Id,
                Describe(plan.Owners[resource.Id])))];
            for (var index = 0; index < sequence.Steps.Length; index++)
            {
                var step = sequence.Steps[index];
                steps.Add(new(index + 1, step with { IntendedValue = null }, Describe(plan.Identities[step.Actor]), IdentityReadOutcome.NotExecuted));
            }

            var result = sequence.Steps.Any(step => step.Operation != AssessmentOperation.Read)
                ? await runtime!.ExecuteRuntimeAsync(plan.Lifecycle, plan.Owners, model, ObserveAsync, cancellationToken)
                : await lifecycle.ExecuteAsync(plan.Lifecycle, plan.Owners, model,
                    (live, token) => ObserveAsync(live, null, token), cancellationToken);
            history = new(result.ExecutionId, result.Relationships,
                [.. result.Resources.Select(item => new LifecycleReadResource(item.Definition, item.Identity, item.Recovered, item.Cleanup))],
                result.History, result.Failure, result.HasUnresolvedCleanup);
            var cleanupConfirmed = bindings.All(binding => binding.ExecutionId == result.ExecutionId &&
                result.Resources.Count(item => item.Definition.Id == binding.LogicalResourceId &&
                    item.Identity == binding.Identity && item.CreationKey == binding.CreationKey &&
                    item.Cleanup == ResourceCleanupStatus.Completed) == 1);
            if (!result.Succeeded)
                Error("MS_LIFECYCLE", "The lifecycle did not complete successfully.");
            if (result.HasUnresolvedCleanup || !cleanupConfirmed)
                Error("MS_CLEANUP", "One or more resources have unresolved creation or cleanup.");
            return Finish(result.Cancelled ? OpenApiLifecycleReadOutcome.Cancelled :
                result.Succeeded && cleanupConfirmed && completed.Count == steps.Count
                    ? OpenApiLifecycleReadOutcome.Verified : OpenApiLifecycleReadOutcome.Incomplete);

            async Task ObserveAsync(RelatedResourceResult live, Func<LiveAttachmentMutation, Task<LiveMutationWindow>>? mutate,
                CancellationToken token)
            {
                if (!LiveReadResourceBindings.TryBind(live, plan.Lifecycle, id => plan.Owners[id].Name, out var resources))
                {
                    Error("MS_BINDING", "The shared lifecycle did not establish unique, verified owner bindings.");
                    return;
                }

                bindings = [.. plan.Lifecycle.Resources.Select(resource => resources[resource.Id].Binding)];
                for (var index = 0; index < steps.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var pending = steps[index];
                    var step = sequence.Steps[index];
                    if (step.DependsOn.Any(id => !completed.Contains(id)))
                    {
                        steps[index] = pending with { Outcome = IdentityReadOutcome.Blocked, Diagnostic = "PrerequisiteFailed" };
                        continue;
                    }

                    var owner = plan.Owners[step.Resource];
                    var actor = plan.Identities[step.Actor];
                    var (provenance, baseline) = resources[step.Resource];
                    if (step.Operation != AssessmentOperation.Read)
                    {
                        try
                        {
                            steps[index] = await RuntimeAttachmentEvidence.ExecuteAsync(pending, step.IntendedValue, provenance,
                                owner, actor, oracle, mutate!, unified!);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            steps[index] = pending with { Outcome = IdentityReadOutcome.Cancelled };
                            throw;
                        }
                        if (steps[index].Outcome == IdentityReadOutcome.Verified)
                            completed.Add(step.Id);
                        continue;
                    }

                    var selection = plan.Operations[step.OperationKey];
                    var target = new TestResource(provenance.Identity.Id.ToString("N"), owner.Identity.Id,
                        owner.Identity.OrganizationId, selection.Case.ResourceType);
                    var allowed = oracle.IsAllowed(actor.Identity, target, selection.Case.Rule);
                    var context = AnalyzeOpenApiCoverage.Classify(actor.Identity, target);
                    var policyCase = report.Plan!.Cases.SingleOrDefault(item => item.OperationKey == step.OperationKey &&
                        item.Context == context && item.ExpectedAllowed == allowed);
                    if (policyCase is null)
                    {
                        steps[index] = pending with { Outcome = IdentityReadOutcome.Failed, ExpectedAllowed = allowed, Diagnostic = "LogicalCaseUnavailable" };
                        continue;
                    }

                    selection = selection with { Case = policyCase };
                    var resolved = pending with { ExpectedAllowed = allowed, Binding = new(provenance, target, selection) };
                    if (step.Mode == IdentityReadMode.PolicyOnly)
                        steps[index] = resolved with { Outcome = IdentityReadOutcome.PolicyEvaluated };
                    else if (!allowed || actor != owner)
                        steps[index] = resolved with { Outcome = IdentityReadOutcome.Failed, Diagnostic = "OwnerReadNotPermitted" };
                    else
                    {
                        try
                        {
                            steps[index] = await ReadAsync(resolved, selection.Operation, target, actor.Identity, baseline, model, token);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            steps[index] = resolved with { Outcome = IdentityReadOutcome.Cancelled };
                            throw;
                        }
                    }

                    if (steps[index].Outcome is IdentityReadOutcome.Verified or IdentityReadOutcome.PolicyEvaluated)
                        completed.Add(step.Id);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Error("MS_CANCELLED", "Execution was cancelled.");
            return Finish(OpenApiLifecycleReadOutcome.Cancelled);
        }
        catch (InvalidOperationException) when (!resourceOwners.IsEmpty && history is null && bindings.IsEmpty)
        {
            Error("MS_SESSION", "The configured owner sessions could not be established.");
            return Finish(OpenApiLifecycleReadOutcome.Incomplete);
        }

        void Error(string code, string message) => diagnostics.Add(new(code, OpenApiDiagnosticSeverity.Error, "$", message));

        MultiIdentityReadResult Finish(OpenApiLifecycleReadOutcome outcome)
        {
            var assessments = steps.Select(step => step.RuntimeEvidence?.Assessment).OfType<UnifiedAssessment>().ToImmutableArray();
            return new(outcome, report, resourceOwners, bindings, [.. steps], history, [.. diagnostics])
            {
                ExecutedDefinition = executionModel is null ? null : sequence,
                ExecutionModel = executionModel,
                RuntimeAnalysis = assessments.IsEmpty || history is null ||
                    assessments.Any(assessment => assessment.ExecutionId != history.ExecutionId)
                    ? null : new(history.ExecutionId.ToString("N"), assessments)
            };
        }
    }

    private static ReadSequenceActor Describe(ConfiguredIdentity identity) =>
        new(identity.Name, identity.Identity.Id, identity.Identity.OrganizationId);

    private async Task<IdentityReadStepResult> ReadAsync(IdentityReadStepResult step, ApiOperation operation, TestResource resource,
        TestIdentity actor, ResourceState baseline, ValidatedDetectionConfiguration model, CancellationToken token)
    {
        ObservedResponse observed;
        try
        {
            observed = await requests.ExecuteAsync(operation, resource, actor, model, token);
            token.ThrowIfCancellationRequested();
        }
        catch (Exception error) when (error is IOException or TimeoutException or InvalidOperationException or ArgumentException)
        {
            return step with { Outcome = IdentityReadOutcome.Failed, Diagnostic = "ReadExecutionFailed" };
        }

        ReadEvidence evidence;
        try
        {
            evidence = evidenceVerifier.VerifyDocument(baseline, observed, model);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            return step with { Outcome = IdentityReadOutcome.Failed, Observation = observed.Observation, Diagnostic = "EvidenceUnavailable" };
        }

        var observation = observed.Observation;
        var httpVerified = observation is { Error: null, StatusCode: 200 } &&
            observed.Path == operation.Path.Replace("{id}", resource.Id, StringComparison.Ordinal);
        var finding = FindingAnalyzer.AnalyzeRead(true, observation.StatusCode, evidence.BaselineVerified,
            evidence.ProtectedDataMatched, evidence.Fingerprint, !httpVerified);
        var verified = httpVerified && evidence.ProtectedDataMatched && finding.Verdict == FindingVerdict.NoViolationObserved;
        var binding = step.Binding!;
        var redacted = evidence with { Fingerprint = null };
        var result = new ScenarioResult(step.Step.Id, step.Step.Actor, resource.Id, operation.Method, observed.Path, true,
            observation, finding.Verdict, finding.Explanation, finding.Evidence).WithReadEvidence(redacted);
        return step with
        {
            Outcome = verified ? IdentityReadOutcome.Verified : IdentityReadOutcome.Failed,
            Observation = observation,
            Evidence = redacted,
            Verdict = finding.Verdict,
            Diagnostic = verified ? null : "ReadEvidenceIncomplete",
            RuntimeEvidence = new(binding.Provenance, binding.Selection.Case.Rule, "OpenApi",
                RunUnifiedDetectionAnalysis.IncludeRead(new(step.Step.Id, result, AssessmentSource.ReadExecution,
                    ExecutionId: binding.Provenance.ExecutionId)))
        };
    }

    internal static bool TryPlan(MultiIdentityReadSequence sequence, OpenApiWorkflowResult report, OpenApiDiscoveryResult? discovery,
        ValidatedDetectionConfiguration model, bool supportsMutations, out SequencePlan plan, out string? dependencyError)
    {
        plan = null!;
        dependencyError = null;
        if (sequence is null || sequence.Steps.IsDefaultOrEmpty ||
            !TryValidateResources(sequence.Resources, sequence.Relationships, model, out var resources))
            return false;

        var (identities, owners, definitions) = resources;

        SequenceDependencyGraph graph;
        try
        {
            graph = SequenceDependencyGraph.FromSequence(sequence);
        }
        catch (ArgumentException exception)
        {
            dependencyError = exception.Message;
            return false;
        }

        var mutations = new Dictionary<string, IdentityReadStep>(StringComparer.Ordinal);
        var operations = new Dictionary<string, LifecycleReadOperation>(StringComparer.Ordinal);
        foreach (var step in sequence.Steps)
        {
            if (step is null || string.IsNullOrWhiteSpace(step.Id) || string.IsNullOrWhiteSpace(step.Actor) ||
                string.IsNullOrWhiteSpace(step.Resource) || string.IsNullOrWhiteSpace(step.OperationKey) ||
                !Enum.IsDefined(step.Mode) || !identities.TryGetValue(step.Actor, out var actor) ||
                !definitions.TryGetValue(step.Resource, out var resource) ||
                (step.Mode != IdentityReadMode.PolicyOnly && actor != owners[step.Resource]))
                return false;

            if (step.Operation != AssessmentOperation.Read)
            {
                if (!supportsMutations || !RuntimeAttachmentEvidence.Supports(step, resource.Type) ||
                    (mutations.TryGetValue(step.Resource, out var prior) &&
                        (prior.Operation == AssessmentOperation.Delete || !step.DependsOn.Contains(prior.Id))) ||
                    (step.Operation == AssessmentOperation.Delete && sequence.Relationships.Any(edge => edge.Target == step.Resource)))
                    return false;
                mutations[step.Resource] = step;
                continue;
            }

            if (resource.Type != RelatedResourceType.Document || step.IntendedValue.HasValue || step.Mode == IdentityReadMode.OwnerMutation)
                return false;

            if (!operations.ContainsKey(step.OperationKey))
            {
                var operation = LocalOpenApiDocumentReadProfile.Select(report, discovery, model, step.OperationKey);
                if (operation is null)
                    return false;
                operations.Add(step.OperationKey, operation);
            }
        }

        plan = new(new([.. sequence.Resources.Select(item => new RelatedResource(item.Id, item.Type))], sequence.Relationships,
                [.. sequence.Resources.Select(item => new RelatedResourceStep(item.Id, RelatedResourceOperation.Create, item.Value)),
                    .. sequence.Resources.Select(item => new RelatedResourceStep(item.Id, RelatedResourceOperation.Observe))]),
            identities, owners, operations, graph);
        return true;
    }

    internal static bool TryValidateResources(ImmutableArray<OwnedReadResource> resources, ImmutableArray<ResourceRelationship> relationships,
        ValidatedDetectionConfiguration model, out SequenceResources result)
    {
        result = null!;
        if (resources.IsDefaultOrEmpty || relationships.IsDefault || !model.ProtectedProperties.SequenceEqual(["title"]) ||
            model.Identities.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != model.Identities.Count)
            return false;

        var identities = model.Identities.ToImmutableDictionary(item => item.Name, StringComparer.Ordinal);
        var owners = ImmutableDictionary.CreateBuilder<string, ConfiguredIdentity>(StringComparer.Ordinal);
        var definitions = ImmutableDictionary.CreateBuilder<string, OwnedReadResource>(StringComparer.Ordinal);
        foreach (var resource in resources)
        {
            if (resource is null || string.IsNullOrWhiteSpace(resource.Id) || string.IsNullOrWhiteSpace(resource.Owner) ||
                !Enum.IsDefined(resource.Type) || !identities.TryGetValue(resource.Owner, out var owner) ||
                !LocalCrudOwnerProfile.Supports(owner) || !definitions.TryAdd(resource.Id, resource))
                return false;
            owners.Add(resource.Id, owner);
        }

        var resourceOrder = resources.Select((resource, index) => (resource.Id, index)).ToDictionary(item => item.Id, item => item.index);
        var edges = new HashSet<(string Source, string Target)>();
        var parents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edge in relationships)
        {
            if (edge is null || string.IsNullOrWhiteSpace(edge.Source) || string.IsNullOrWhiteSpace(edge.Target) ||
                !resourceOrder.TryGetValue(edge.Source, out var source) || !resourceOrder.TryGetValue(edge.Target, out var target) ||
                source <= target || !Enum.IsDefined(edge.Kind) || !edges.Add((edge.Source, edge.Target)))
                return false;
            if (edge.Kind == ResourceRelationshipKind.ParentChild &&
                (definitions[edge.Source].Type != RelatedResourceType.Attachment ||
                    definitions[edge.Target].Type != RelatedResourceType.Document ||
                    owners[edge.Source] != owners[edge.Target] || !parents.Add(edge.Source)))
                return false;
        }
        if (definitions.Values.Any(resource => resource.Type == RelatedResourceType.Attachment && !parents.Contains(resource.Id)))
            return false;

        result = new(identities, owners.ToImmutable(), definitions.ToImmutable());
        return true;
    }

    internal sealed record SequenceResources(ImmutableDictionary<string, ConfiguredIdentity> Identities,
        ImmutableDictionary<string, ConfiguredIdentity> Owners, ImmutableDictionary<string, OwnedReadResource> Definitions);

    internal sealed record SequencePlan(RelatedResourceSequence Lifecycle, ImmutableDictionary<string, ConfiguredIdentity> Identities,
        ImmutableDictionary<string, ConfiguredIdentity> Owners, Dictionary<string, LifecycleReadOperation> Operations, SequenceDependencyGraph DependencyGraph);
}
