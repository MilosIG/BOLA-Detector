using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class GenerateExecutableSequence(ValidateOpenApiWorkflow workflow, IAuthorizationOracle oracle)
{
    public async Task<ExecutableSequenceGeneration> ExecuteAsync(string specificationPath, string mappingPath,
        LifecycleGenerationConfiguration? configuration, CancellationToken cancellationToken = default)
    {
        OpenApiWorkflowResult? report = null;
        var diagnostics = new List<OpenApiInspectionDiagnostic>();
        var selectedCases = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var validated = await workflow.ExecuteWithContextAsync(specificationPath, mappingPath, cancellationToken);
            report = validated.Report;
            diagnostics.AddRange(report.Diagnostics);
            if (!report.Succeeded || validated.Model is not { } model || report.Plan is not { } plan)
                return Finish(ExecutableGenerationOutcome.Invalid);
            if (configuration is null || !RunMultiIdentityReadSequence.TryValidateResources(configuration.Resources,
                configuration.Relationships, model, out var resources))
            {
                Add("EG_RESOURCES", "$", "Resources require unique logical identities, configured local owners and prerequisite-first relationships.", error: true);
                return Finish(ExecutableGenerationOutcome.Invalid);
            }

            var intents = configuration.AttachmentMutations.IsDefault ? [] : configuration.AttachmentMutations;
            var intentResources = new HashSet<string>(StringComparer.Ordinal);
            foreach (var intent in intents)
            {
                if (intent is null || string.IsNullOrWhiteSpace(intent.Resource) || !intentResources.Add(intent.Resource) ||
                    !resources.Definitions.TryGetValue(intent.Resource, out var resource) || resource.Type != RelatedResourceType.Attachment ||
                    (!intent.WriteValue.HasValue && !intent.Delete) || intent.WriteValue == resource.Value ||
                    (intent.Delete && configuration.Relationships.Any(edge => edge.Target == intent.Resource)))
                {
                    Add("EG_MUTATION_INTENT", "$.attachmentMutations", "Mutation intent requires a unique attachment, a changed value or deletion, and no dependents for deletion.", error: true);
                    return Finish(ExecutableGenerationOutcome.Invalid);
                }
            }

            var ranked = new Dictionary<string, int>(StringComparer.Ordinal);
            var prerequisites = configuration.Relationships.ToLookup(edge => edge.Source, edge => edge.Target, StringComparer.Ordinal);
            foreach (var resource in configuration.Resources)
                ranked.Add(resource.Id, prerequisites[resource.Id].Select(id => ranked[id] + 1).DefaultIfEmpty(0).Max());
            var orderedResources = configuration.Resources.OrderBy(item => ranked[item.Id]).ThenBy(item => item.Id, StringComparer.Ordinal).ToImmutableArray();
            var relationships = configuration.Relationships.OrderBy(edge => edge.Source, StringComparer.Ordinal)
                .ThenBy(edge => edge.Target, StringComparer.Ordinal).ToImmutableArray();
            var steps = ImmutableArray.CreateBuilder<IdentityReadStep>();
            var provenance = ImmutableArray.CreateBuilder<GeneratedStepPlan>();
            var incomplete = report.Outcome == OpenApiWorkflowOutcome.Incomplete;

            foreach (var key in report.Discovery!.OperationKeys.Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var profile = LocalOpenApiDocumentReadProfile.Select(report, validated.Discovery, model, key);
                if (profile is null)
                {
                    Add("EG_UNSUPPORTED_OPERATION", key, "The operation has no supported mapped owner Read profile.");
                    incomplete = true;
                    continue;
                }

                var documents = orderedResources.Where(item => item.Type == RelatedResourceType.Document).OrderBy(item => item.Id, StringComparer.Ordinal);
                var before = steps.Count;
                foreach (var resource in documents)
                {
                    var owner = resources.Owners[resource.Id];
                    if (!Permitted(resource, owner, profile.Case.Rule))
                    {
                        Add("EG_AUTHORIZATION", resource.Id, "The configured owner is not permitted for this logical resource and operation.");
                        incomplete = true;
                        continue;
                    }

                    var id = $"read:{Uri.EscapeDataString(resource.Id)}:{Uri.EscapeDataString(key)}";
                    steps.Add(new(id, owner.Name, resource.Id, key, IdentityReadMode.OwnerRead, []));
                    provenance.Add(new(id, GeneratedOperationOrigin.OpenApiRead, Describe(owner), profile.Case.Rule, profile, []));
                    selectedCases.Add(profile.Case.Id);
                }

                if (steps.Count == before)
                {
                    incomplete = true;
                    Add("EG_NO_RESOURCE", key, "No configured resource is eligible for the owner Read.");
                }
            }

            if (steps.Count == 0)
            {
                Add("EG_NO_EXECUTABLE_READ", "$", "The current generation profile requires at least one mapped, permitted owner Read.");
                return Finish(ExecutableGenerationOutcome.Incomplete);
            }

            foreach (var intent in intents.OrderBy(item => item.Resource, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resource = resources.Definitions[intent.Resource];
                var owner = resources.Owners[intent.Resource];
                var resourceId = Uri.EscapeDataString(resource.Id);
                var writeId = $"write:{resourceId}";
                var writeAllowed = !intent.WriteValue.HasValue || Permitted(resource, owner, RuntimeAttachmentEvidence.RuleFor(AssessmentOperation.Write));
                var deleteAllowed = !intent.Delete || Permitted(resource, owner, RuntimeAttachmentEvidence.RuleFor(AssessmentOperation.Delete));
                if (!writeAllowed || !deleteAllowed)
                {
                    Add("EG_MUTATION_AUTHORIZATION", resource.Id, "The oracle did not permit every requested owner mutation.", error: true);
                    return Finish(ExecutableGenerationOutcome.Invalid);
                }

                if (intent.WriteValue.HasValue)
                    AddMutation(writeId, AssessmentOperation.Write, RuntimeAttachmentEvidence.WriteKey, intent.WriteValue, []);
                if (intent.Delete)
                    AddMutation($"delete:{resourceId}", AssessmentOperation.Delete, RuntimeAttachmentEvidence.DeleteKey,
                        null, intent.WriteValue.HasValue ? [writeId] : []);

                void AddMutation(string id, AssessmentOperation operation, string key, int? value, ImmutableArray<string> dependencies)
                {
                    var write = operation == AssessmentOperation.Write;
                    steps.Add(new(id, owner.Name, resource.Id, key, IdentityReadMode.OwnerMutation, dependencies)
                    {
                        Operation = operation,
                        IntendedValue = value
                    });
                    provenance.Add(new(id, GeneratedOperationOrigin.ExplicitAttachmentIntent, Describe(owner),
                        RuntimeAttachmentEvidence.RuleFor(operation), null, [RelatedResourceOperation.Observe,
                            write ? RelatedResourceOperation.Update : RelatedResourceOperation.Delete,
                            write ? RelatedResourceOperation.Observe : RelatedResourceOperation.VerifyAbsent]));
                }
            }

            var sequence = new MultiIdentityReadSequence(orderedResources, relationships, steps.ToImmutable());
            if (!RunMultiIdentityReadSequence.TryPlan(sequence, report, validated.Discovery, model, supportsMutations: true, out var prepared, out var dependencyError))
            {
                Add("EG_SEQUENCE", "$", dependencyError ?? "The generated steps did not satisfy the existing runtime validator.", error: true);
                return Finish(ExecutableGenerationOutcome.Invalid);
            }

            return Finish(incomplete ? ExecutableGenerationOutcome.Incomplete : ExecutableGenerationOutcome.Generated,
                sequence, prepared.Lifecycle, provenance.ToImmutable(), validated.Discovery, model, prepared.DependencyGraph);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Add("EG_CANCELLED", "$", "Sequence generation was cancelled.", error: true);
            return Finish(ExecutableGenerationOutcome.Cancelled);
        }

        bool Permitted(OwnedReadResource resource, ConfiguredIdentity owner, AccessRule rule) =>
            oracle.IsAllowed(owner.Identity,
                new TestResource(resource.Id, owner.Identity.Id, owner.Identity.OrganizationId, rule.ResourceType), rule);

        void Add(string code, string location, string message, bool error = false) =>
            diagnostics.Add(new(code, error ? OpenApiDiagnosticSeverity.Error : OpenApiDiagnosticSeverity.Warning, location, message));

        ExecutableSequenceGeneration Finish(ExecutableGenerationOutcome outcome, MultiIdentityReadSequence? sequence = null,
            RelatedResourceSequence? lifecycle = null, ImmutableArray<GeneratedStepPlan> steps = default, OpenApiDiscoveryResult? discovery = null,
            ValidatedDetectionConfiguration? model = null, SequenceDependencyGraph? dependencyGraph = null) =>
            new(outcome, report, sequence, lifecycle, steps.IsDefault ? [] : steps,
                report?.Plan is { } plan ? [.. plan.Cases.Where(item => sequence is null || !selectedCases.Contains(item.Id))] : [],
                [.. diagnostics], discovery, model, dependencyGraph);
    }

    private static ReadSequenceActor Describe(ConfiguredIdentity owner) =>
        new(owner.Name, owner.Identity.Id, owner.Identity.OrganizationId);
}
