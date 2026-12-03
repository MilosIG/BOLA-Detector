using System.Net;
using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public partial class MultiIdentityReadSequenceTests
{
    internal static async Task<ExecutableSequenceGeneration> GenerateFixtureForVerification()
    {
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().BuildServiceProvider();
        return await Generate(new(provider.GetRequiredService<ValidateOpenApiWorkflow>(), new AuthorizationOracle()), await LoadGenerationAsync());
    }

    [TestCase("match", AuthorizationVerificationOutcome.ConfirmedViolation)]
    [TestCase("wrong-identity", AuthorizationVerificationOutcome.Limited)]
    [TestCase("wrong-execution", AuthorizationVerificationOutcome.Limited)]
    [TestCase("malformed", AuthorizationVerificationOutcome.Limited)]
    [TestCase("missing-baseline", AuthorizationVerificationOutcome.Limited)]
    [TestCase("unauthenticated", AuthorizationVerificationOutcome.Limited)]
    [TestCase("not-found", AuthorizationVerificationOutcome.Limited)]
    [TestCase("server-error", AuthorizationVerificationOutcome.Limited)]
    public async Task ControlledVerification_ClassifiesScopedSyntheticEvidence(string mode, AuthorizationVerificationOutcome outcome)
    {
        var generated = await GenerateFixtureForVerification();
        var policy = generated.LogicalOnlyCases.Single(item => item.Context == AuthorizationContext.CrossOrganization);
        var execution = Guid.NewGuid();
        var id = Guid.NewGuid().ToString("N");
        var path = "/documents/" + id;
        var body = JsonSerializer.Serialize(new { id, title = "synthetic title" });
        var actualBody = mode switch
        {
            "wrong-identity" => body.Replace(id, Guid.NewGuid().ToString("N"), StringComparison.Ordinal),
            "malformed" => "{",
            "missing-baseline" or "unauthenticated" or "not-found" or "server-error" => "",
            _ => body
        };
        var status = mode switch
        {
            "missing-baseline" => 403,
            "unauthenticated" => 401,
            "not-found" => 404,
            "server-error" => 500,
            _ => 200
        };
        var baseline = new FixtureReadObservation(execution, "alice", id,
            mode == "missing-baseline" ? new(path, new(null, 0, "Unavailable"), null) : new(path, new(200, body.Length, null), body));
        var actual = new FixtureReadObservation(mode == "wrong-execution" ? Guid.NewGuid() : execution, "carol", id,
            new(path, new(status, actualBody.Length, null), actualBody));
        var verifier = new VerifyControlledAuthorization(new AuthorizationOracle(), new JsonReadEvidenceVerifier(), new());
        var result = verifier.FromFixture(generated, policy, "alice-document", AuthorizationEvidenceSource.Synthetic, baseline, actual);

        Assert.That(result.Outcome, Is.EqualTo(outcome));
        Assert.That(result.ExpectedAllowed, Is.False);
        Assert.That(JsonSerializer.Serialize(result), Is.EqualTo(JsonSerializer.Serialize(
            verifier.FromFixture(generated, policy, "alice-document", AuthorizationEvidenceSource.Synthetic, baseline, actual))));
        Assert.That(verifier.FromFixture(generated, policy, "unknown", AuthorizationEvidenceSource.Synthetic, baseline, actual).Outcome,
            Is.EqualTo(AuthorizationVerificationOutcome.Unsupported));
        if (mode == "match")
        {
            Assert.That(result.Source, Is.EqualTo(AuthorizationEvidenceSource.Synthetic));
            Assert.That(result.OccurrenceId, Is.Not.Null);
            Assert.That(result.Verdict, Is.EqualTo(BolaDetector.Domain.FindingVerdict.ConfirmedViolation));
        }
        if (mode == "wrong-execution")
            Assert.That(result.Diagnostic!.Code, Is.EqualTo("CV_SCOPE"));
    }

    [Test]
    public async Task Generate_UsesExplicitResourcesAndProducesDeterministicOwnerSteps()
    {
        var input = await LoadGenerationAsync();
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().BuildServiceProvider();
        var generator = new GenerateExecutableSequence(provider.GetRequiredService<ValidateOpenApiWorkflow>(), new AuthorizationOracle());

        var first = await Generate(generator, input);
        var reordered = input with
        {
            Resources = [input.Resources[0], input.Resources[2], input.Resources[1]],
            Relationships = [.. input.Relationships.Reverse()]
        };
        var second = await Generate(generator, reordered);

        Assert.That(first.Outcome, Is.EqualTo(ExecutableGenerationOutcome.Generated), string.Join(", ", first.Diagnostics.Select(item => item.Code)));
        Assert.That(first.SequenceValidated, Is.True);
        var sequence = first.Sequence!;
        Assert.That(JsonSerializer.Serialize(second.Sequence), Is.EqualTo(JsonSerializer.Serialize(sequence)));
        Assert.That(JsonSerializer.Serialize(second.Steps), Is.EqualTo(JsonSerializer.Serialize(first.Steps)));
        Assert.That(sequence.Resources.Select(item => item.Id), Is.EqualTo(new[] { "alice-document", "alice-attachment", "bob-document" }));
        Assert.That(sequence.Relationships, Is.EqualTo(input.Relationships));
        Assert.That(sequence.Steps.Select(step => step.Operation), Is.EqualTo(new[] { AssessmentOperation.Read, AssessmentOperation.Read,
            AssessmentOperation.Write, AssessmentOperation.Delete }));
        Assert.That(sequence.Steps.Select(step => step.Actor), Is.EqualTo(new[] { "alice", "bob", "alice", "alice" }));
        Assert.That(sequence.Steps.Take(3).Select(step => step.DependsOn.IsEmpty), Is.All.True);
        Assert.That(sequence.Steps[3].DependsOn, Is.EqualTo(new[] { sequence.Steps[2].Id }));
        Assert.That(sequence.Steps.All(step => step.Mode != IdentityReadMode.PolicyOnly), Is.True);
        Assert.That(sequence.Steps.All(step => sequence.Resources.Any(resource => resource.Id == step.Resource)), Is.True);
        Assert.That(first.Steps.Take(2).Select(step => step.Origin), Is.All.EqualTo(GeneratedOperationOrigin.OpenApiRead));
        Assert.That(first.Steps.Take(2).Select(step => step.OpenApiOperation!.Case),
            Is.All.EqualTo(first.Workflow!.Plan!.Cases.Single(item => item.Context == AuthorizationContext.Owner)));
        Assert.That(first.Steps.Skip(2).Select(step => step.OpenApiOperation), Is.All.Null);
        Assert.That(first.Steps[3].MutationObservationWindow, Is.EqualTo(new[] { RelatedResourceOperation.Observe,
            RelatedResourceOperation.Delete, RelatedResourceOperation.VerifyAbsent }));
        Assert.That(first.Lifecycle!.Steps.Select(step => step.Operation), Is.EqualTo(new[]
        {
            RelatedResourceOperation.Create, RelatedResourceOperation.Create, RelatedResourceOperation.Create,
            RelatedResourceOperation.Observe, RelatedResourceOperation.Observe, RelatedResourceOperation.Observe
        }));
        var graph = first.DependencyGraph!;
        Assert.That(second.DependencyGraph!.Dependencies, Is.EqualTo(graph.Dependencies));
        Assert.That(second.DependencyGraph.TopologicalOrder, Is.EqualTo(graph.TopologicalOrder));
        var parent = new SequenceNode(SequenceNodeKind.Create, "alice-document");
        var child = new SequenceNode(SequenceNodeKind.Create, "alice-attachment");
        var childCleanup = child with { Kind = SequenceNodeKind.Cleanup };
        var parentCleanup = parent with { Kind = SequenceNodeKind.Cleanup };
        Assert.That(graph.DirectPredecessors(child), Does.Contain(parent));
        Assert.That(graph.DirectPredecessors(parentCleanup), Does.Contain(childCleanup));
        var read = new SequenceNode(SequenceNodeKind.Step, sequence.Steps[0].Id);
        Assert.That(graph.TransitiveDependencies(read), Does.Contain(parent with { Kind = SequenceNodeKind.Available }));
        var write = new SequenceNode(SequenceNodeKind.Step, sequence.Steps[2].Id);
        var delete = new SequenceNode(SequenceNodeKind.Step, sequence.Steps[3].Id);
        Assert.That(graph.Dependencies.Any(edge => edge.Predecessor == write && edge.Dependent == delete &&
            edge.Kind == SequenceDependencyKind.WriteBeforeDelete), Is.True);
        Assert.That(first.RequiresVerifiedCleanup, Is.True);
        Assert.That(first.LogicalOnlyCases.Select(item => item.Context), Is.EquivalentTo(new[]
            { AuthorizationContext.SameOrganizationNonOwner, AuthorizationContext.CrossOrganization }));
        Assert.That(first.LogicalOnlyCases.Select(item => item.ExpectedAllowed), Is.All.False);
    }

    [Test]
    public async Task LoadLifecycle_RejectsAnImplicitResourceType()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, """
                {"resources":[{"id":"document-a","owner":"alice","value":17}],"relationships":[]}
                """);
            Assert.ThrowsAsync<JsonException>(() =>
                new JsonMultiIdentityReadSequenceLoader().LoadGenerationAsync(path, CancellationToken.None));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestCase("missing-input", "EG_RESOURCES")]
    [TestCase("unknown-owner", "EG_RESOURCES")]
    [TestCase("wrong-order", "EG_RESOURCES")]
    [TestCase("unknown-dependency", "EG_RESOURCES")]
    [TestCase("missing-parent", "EG_RESOURCES")]
    [TestCase("unchanged-value", "EG_MUTATION_INTENT")]
    public async Task Generate_InvalidLifecycleInputProducesNoSteps(string fault, string diagnostic)
    {
        var input = await LoadGenerationAsync();
        var configuration = fault switch
        {
            "missing-input" => null,
            "unknown-owner" => input with { Resources = input.Resources.SetItem(0, input.Resources[0] with { Owner = "unknown" }) },
            "wrong-order" => input with { Resources = [input.Resources[1], input.Resources[0], input.Resources[2]] },
            "unknown-dependency" => input with
            {
                Relationships = [.. input.Relationships,
                    new("bob-document", "unavailable", ResourceRelationshipKind.Dependency)]
            },
            "missing-parent" => input with { Relationships = [input.Relationships[1]] },
            _ => input with { AttachmentMutations = [new("alice-attachment", input.Resources[1].Value, false)] }
        };
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().BuildServiceProvider();
        var result = await Generate(new(provider.GetRequiredService<ValidateOpenApiWorkflow>(), new AuthorizationOracle()), configuration);

        Assert.That(result.Outcome, Is.EqualTo(ExecutableGenerationOutcome.Invalid));
        Assert.That(result.Sequence, Is.Null);
        Assert.That(result.Diagnostics.Select(item => item.Code), Does.Contain(diagnostic));
    }

    [Test]
    public async Task Generate_UnsupportedMappedReadRemainsLogical()
    {
        var input = await LoadGenerationAsync();
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().BuildServiceProvider();
        var generator = new GenerateExecutableSequence(provider.GetRequiredService<ValidateOpenApiWorkflow>(), new AuthorizationOracle());
        var unsupported = await generator.ExecuteAsync(Fixture("openapi-owner-read.yaml"), Fixture("openapi-owner-read-mapping.json"), input);

        Assert.That(unsupported.Workflow!.Succeeded, Is.True);
        Assert.That(unsupported.Outcome, Is.EqualTo(ExecutableGenerationOutcome.Incomplete));
        Assert.That(unsupported.Sequence, Is.Null);
        Assert.That(unsupported.LogicalOnlyCases, Is.Not.Empty);
        Assert.That(unsupported.Diagnostics.Select(item => item.Code), Does.Contain("EG_UNSUPPORTED_OPERATION"));

        var invalid = await generator.ExecuteAsync(Fixture("absent.yaml"), Fixture("multi-identity-read-mapping.json"), input);
        Assert.That(invalid.Outcome, Is.EqualTo(ExecutableGenerationOutcome.Invalid));
        Assert.That(invalid.SequenceValidated, Is.False);
    }

    [Test]
    public async Task GeneratedSequence_ExecutesTwiceFromOneValidatedSnapshotWithFreshResources()
    {
        var input = await LoadGenerationAsync();
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var client = factory.CreateClient();
        var loader = new CountingMappingLoader();
        using var provider = new ServiceCollection().AddOpenApiWorkflowValidation().AddUnifiedDetectionAnalysis()
            .AddSingleton<IOpenApiMappingLoader>(loader).BuildServiceProvider();
        var workflow = provider.GetRequiredService<ValidateOpenApiWorkflow>();
        var oracle = new AuthorizationOracle();
        var generated = await Generate(new(workflow, oracle), input);
        var credentials = new Credentials(false);
        var sessions = new LocalHttpRelatedResourceSessions(client, credentials);
        var runner = new RunMultiIdentityReadSequence(workflow, new RelatedResourceSequenceExecutor(sessions, sessions),
            oracle, new HttpScenarioRequestExecutor(client, credentials, new()), new JsonReadEvidenceVerifier(),
            provider.GetRequiredService<RunUnifiedDetectionAnalysis>());

        var first = await runner.ExecuteGeneratedAsync(generated);
        var second = await runner.ExecuteGeneratedAsync(generated);

        Assert.That(loader.Calls, Is.EqualTo(1));
        Assert.That(first.Workflow, Is.SameAs(generated.Workflow));
        Assert.That(second.Workflow, Is.SameAs(generated.Workflow));
        Assert.That(new[] { first.Outcome, second.Outcome }, Is.All.EqualTo(OpenApiLifecycleReadOutcome.Verified));
        Assert.That(first.Lifecycle!.ExecutionId, Is.Not.EqualTo(second.Lifecycle!.ExecutionId));
        Assert.That(first.Bindings.Select(item => item.Identity.Id).Intersect(second.Bindings.Select(item => item.Identity.Id)), Is.Empty);
        foreach (var run in new[] { first, second })
        {
            Assert.That(run.Steps.Select(item => item.Step.Id), Is.EqualTo(generated.Steps.Select(item => item.StepId)));
            Assert.That(run.Steps.Take(2).Select(item => item.Binding!.Selection.Case),
                Is.EqualTo(generated.Steps.Take(2).Select(item => item.OpenApiOperation!.Case)));
            Assert.That(run.RuntimeAnalysis!.Total, Is.EqualTo(4));
            Assert.That(run.Lifecycle!.HasUnresolvedCleanup, Is.False);
            foreach (var binding in run.Bindings)
            {
                using var observer = DocumentCrudTests.CreateClient(factory, binding.Owner);
                var prefix = binding.Identity.Type == RelatedResourceType.Attachment ? "/documents/attachments/" : "/documents/";
                using var response = await observer.GetAsync(prefix + binding.Identity.Id.ToString("N"));
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            }
        }

        var sequence = generated.Sequence!;
        var cycle = sequence with
        {
            Steps = sequence.Steps
                .SetItem(0, sequence.Steps[0] with { DependsOn = [sequence.Steps[1].Id] })
                .SetItem(1, sequence.Steps[1] with { DependsOn = [sequence.Steps[0].Id] })
        };
        var invalid = await runner.ExecuteAsync(Fixture("openapi-lifecycle-read.yaml"),
            Fixture("multi-identity-read-mapping.json"), cycle);
        Assert.That(invalid.Outcome, Is.EqualTo(OpenApiLifecycleReadOutcome.Invalid));
        Assert.That(invalid.Lifecycle, Is.Null);
        Assert.That(invalid.Steps, Is.Empty);
        Assert.That(invalid.Diagnostics.Any(item => item.Code == "MS_DEFINITION" &&
            item.Message == "Circular sequence dependency."), Is.True);
    }

    private static Task<LifecycleGenerationConfiguration> LoadGenerationAsync() =>
        new JsonMultiIdentityReadSequenceLoader().LoadGenerationAsync(Fixture("executable-sequence-lifecycle.json"), CancellationToken.None);

    private static Task<ExecutableSequenceGeneration> Generate(GenerateExecutableSequence generator, LifecycleGenerationConfiguration? configuration) =>
        generator.ExecuteAsync(Fixture("openapi-lifecycle-read.yaml"), Fixture("multi-identity-read-mapping.json"), configuration);

    private sealed class CountingMappingLoader : IOpenApiMappingLoader
    {
        public int Calls { get; private set; }

        public Task<(OpenApiMappingConfiguration Mapping, ValidatedDetectionConfiguration Model)> LoadAsync(string path,
            CancellationToken cancellationToken)
        {
            Calls++;
            return new JsonOpenApiMappingLoader().LoadAsync(path, cancellationToken);
        }
    }
}
