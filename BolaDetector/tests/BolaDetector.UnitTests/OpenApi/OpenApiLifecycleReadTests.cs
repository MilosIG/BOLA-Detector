using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class OpenApiLifecycleReadTests
{
    private const string OperationKey = "GET /documents/{documentId}";
    private const string Document = "/documents";
    private const string Attachment = "/documents/attachments";

    [TestCase("execution", LifecycleReadStage.Binding)]
    [TestCase("ambiguous", LifecycleReadStage.Binding)]
    [TestCase("observation", LifecycleReadStage.Binding)]
    [TestCase("parent", LifecycleReadStage.Binding)]
    [TestCase("organization", LifecycleReadStage.Binding)]
    [TestCase("route", LifecycleReadStage.Prerequisites)]
    [TestCase("required-header", LifecycleReadStage.Prerequisites)]
    public async Task Observe_RejectsInvalidCorrespondenceBeforeRead(string fault, LifecycleReadStage failedStage)
    {
        var inputs = new Boundaries(fault);
        var oracle = new AuthorizationOracle();
        var mapper = new MapOpenApiAuthorization(oracle);
        var validation = new ValidateOpenApiWorkflow(inputs, new(), inputs, mapper, new(mapper, oracle), new(), new());
        var workflow = new ObserveOpenApiLifecycleRead(validation, inputs, oracle, inputs, inputs);

        var result = await workflow.ExecuteAsync("fixture.yaml", "mapping.json", OperationKey);

        Assert.That(result.Stages.Single(item => item.Stage == failedStage).Status, Is.EqualTo(LifecycleReadStageStatus.Failed));
        Assert.That(result.Stages.Single(item => item.Stage == LifecycleReadStage.Read).Status, Is.EqualTo(LifecycleReadStageStatus.NotExecuted));
        Assert.That(result.ReadBinding, Is.Null);
        Assert.That(inputs.Sequences, Is.EqualTo(failedStage == LifecycleReadStage.Binding ? 1 : 0));
        Assert.That(result.Outcome, Is.Not.EqualTo(OpenApiLifecycleReadOutcome.Verified));
        Assert.That(inputs.Model.Resources.Single().Id, Is.EqualTo("planning-document"));
    }

    private sealed class Boundaries(string fault) : IOpenApiInspector, IOpenApiMappingLoader,
        ILiveRelatedResourceSequenceExecutor, IScenarioRequestExecutor, ILifecycleReadEvidenceVerifier
    {
        public int Sequences { get; private set; }
        public ValidatedDetectionConfiguration Model { get; } = CreateModel(fault);

        public OpenApiInspectionResult Inspect(string document, OpenApiDocumentFormat format, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected inline inspection.");

        public Task<OpenApiInspectionResult> InspectFileAsync(string path, CancellationToken cancellationToken = default)
        {
            OpenApiSchemaMetadata text = new("string", null, null, null);
            var parameters = new List<OpenApiParameterMetadata>
            {
                new("documentId", "path", true, OpenApiParameterOrigin.Operation, text, null)
            };
            if (fault == "required-header")
                parameters.Add(new("X-Required", "header", true, OpenApiParameterOrigin.Operation, text, null));

            OpenApiSecurityAlternative security = new([new("fixtureOwner", [])]);
            OpenApiOperationMetadata operation = new("GET", "lifecycleDocumentRead", null, [], [.. parameters], null,
                [new("200", null, [new("application/json", new("object", null, null, null))])], OpenApiSecurityMode.Inherited, [security]);
            return Task.FromResult(new OpenApiInspectionResult(new("3.0.3", "Fixture", "1", ["/"],
                [new("/documents/{documentId}", [], [operation])], [],
                [new("fixtureOwner", "ApiKey", null, null, "X-Test-User", "header", null, [], null)], [security]), []));
        }

        public Task<(OpenApiMappingConfiguration Mapping, ValidatedDetectionConfiguration Model)> LoadAsync(string path,
            CancellationToken cancellationToken = default) =>
            Task.FromResult((new OpenApiMappingConfiguration(1, "model.json", [new(Document, "document")], [],
                [new(OperationKey, OpenApiOperationMeaning.Read, Document, Document, new("document", "read"),
                    [new("documentId", "path", Document, OpenApiIdentifierRole.Target)])]), Model));

        public Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The live lifecycle port is required.");

        public async Task<RelatedResourceResult> ExecuteAsync(RelatedResourceSequence sequence,
            Func<RelatedResourceResult, CancellationToken, Task> observeBeforeCleanup, CancellationToken cancellationToken)
        {
            Sequences++;
            var document = new ResourceIdentity(Guid.NewGuid(), RelatedResourceType.Document);
            var attachment = new ResourceIdentity(fault == "ambiguous" ? document.Id : Guid.NewGuid(), RelatedResourceType.Attachment);
            var resources = sequence.Resources.Select((definition, index) =>
            {
                var id = index == 0 ? document : attachment;
                var parent = index == 0 ? null : document;
                var value = sequence.Steps[index].Value!.Value;
                var state = new ResourceState(id, "alice", index == 1 && fault == "organization" ? "other-org" : "org-a",
                    fault == "parent" ? null : parent, value);
                var snapshot = new RelatedResourceSnapshot(index + 3, id, parent, value,
                    new(ResourceAvailability.Present, state), ResourceComparison.Initial);
                return new TrackedRelatedResource(definition, Guid.NewGuid(), id, false, ResourceCleanupStatus.Required,
                    snapshot, fault == "observation" ? [] : [snapshot]);
            }).ToArray();
            var result = new RelatedResourceResult(fault == "execution" ? Guid.Empty : Guid.NewGuid(), "alice", "org-a",
                sequence.Relationships, [.. resources],
                [new(1, Document, "Create", "Succeeded"),
                    new(2, Attachment, "Create", "Succeeded"),
                    new(3, Document, "Observe", "Succeeded"),
                    new(4, Attachment, "Observe", "Succeeded")], null, false);
            await observeBeforeCleanup(result, cancellationToken);
            return result with { Resources = [.. resources.Select(item => item with { Cleanup = ResourceCleanupStatus.Completed })] };
        }

        public Task<ObservedResponse> ExecuteAsync(ApiOperation operation, TestResource resource, TestIdentity identity,
            ValidatedDetectionConfiguration configuration, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected runtime dispatch.");

        public ReadEvidence VerifyDocument(ResourceState baseline, ObservedResponse actual, ValidatedDetectionConfiguration configuration) =>
            throw new InvalidOperationException("Unexpected evidence verification.");

        private static ValidatedDetectionConfiguration CreateModel(string fault)
        {
            var owner = new TestIdentity(new("00000000-0000-0000-0000-00000000000a"),
                new("00000000-0000-0000-0000-000000000001"), "member", "env:ALICE_TEST_USER");
            return ValidatedDetectionConfiguration.Create(new DetectionConfiguration
            {
                Identities = [new("alice", owner)],
                Resources = [new("planning-document", owner.Id, owner.OrganizationId, "document")],
                Operations = [new(new("lifecycleDocumentRead", "GET", fault == "route" ? "/secure/documents/{id}" : "/documents/{id}"),
                    "document", "read")],
                Rules = [new("document", "read", true, true)],
                ProtectedProperties = ["title"]
            });
        }
    }
}
