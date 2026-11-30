using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class OpenApiAuthorizationMappingTests
{
    private const string Document = "/documents";
    private const string Attachment = "/documents/{documentId}/attachments";
    private const string Get = "GET /documents/{documentId}";
    private const string Head = "HEAD /documents/{documentId}";
    private const string Post = "POST /documents/{documentId}/attachments";
    private static readonly OpenApiIdentifierBinding Target = new("documentId", "path", Document, OpenApiIdentifierRole.Target);
    private static readonly OpenApiIdentifierBinding Parent = Target with { Role = OpenApiIdentifierRole.Parent };
    private static readonly OpenApiMappingConfiguration Mapping = new(1, "model.json",
        [new(Document, "document"), new(Attachment, "attachment")], [new(Document, Attachment)],
        [
            new(Get, OpenApiOperationMeaning.Read, Document, Document, new("document", "read"), [Target]),
            new(Head, OpenApiOperationMeaning.Metadata, Document, null, null, [Target], "Metadata is unsupported."),
            new(Post, OpenApiOperationMeaning.Create, Attachment, Document, null, [Parent], "Parent-scoped Create is unsupported.")
        ]);

    [Test]
    public void Execute_ConfirmsOnlyTheSupportedSubsetAndPreservesSeparateSecurityAndPolicy()
    {
        var oracle = new AuthorizationOracle();
        var model = ValidatedDetectionConfiguration.Create(CreateModel());
        var discovery = Discover();
        var mapper = new MapOpenApiAuthorization(oracle);
        var result = mapper.Execute(discovery, Mapping, model);
        var reordered = mapper.Execute(discovery, Mapping with { Operations = [.. Mapping.Operations.Reverse()] }, model);

        Assert.That(result.Succeeded, Is.True);
        Assert.That(result.EligibleForScenarioGeneration, Is.True);
        Assert.That(JsonSerializer.Serialize(reordered), Is.EqualTo(JsonSerializer.Serialize(result)));
        Assert.That(result.Resources.Select(item => item.ResourceType), Is.EqualTo(new[] { "document", "attachment" }));
        Assert.That(result.Relationships.Single(), Is.EqualTo(new OpenApiRelationshipMapping(Document, Attachment)));
        Assert.That(result.Operations.Select(item => item.Excluded), Is.EqualTo(new[] { false, true, true }));
        Assert.That(result.Operations[1].Discovery.Metadata.OperationId, Is.Null);
        Assert.That(result.Operations[2].Mapping.Identifiers.Single(), Is.EqualTo(Parent));
        Assert.That(result.Operations[2].Mapping.AuthorizationResourceKey, Is.EqualTo(Document));
        Assert.That(result.Operations[2].Rule, Is.Null);
        var read = result.Operations[0];
        Assert.That(read.Discovery.Metadata.SecurityMode, Is.EqualTo(OpenApiSecurityMode.ExplicitEmpty));
        Assert.That(model.Identities.Select(item => oracle.IsAllowed(item.Identity, model.Resources[0], read.Rule!)),
            Is.EqualTo(new[] { true, false, false }));
        Assert.That(result.Operations.RemoveAt(0), Has.Length.EqualTo(2));
        Assert.That(result.Operations, Has.Length.EqualTo(3));
    }

    [TestCase("unknown-operation", "OM_OPERATION")]
    [TestCase("duplicate-operation", "OM_DUPLICATE_OPERATION")]
    [TestCase("unknown-resource", "OM_RESOURCE")]
    [TestCase("unknown-type", "OM_RESOURCE_TYPE")]
    [TestCase("duplicate-resource", "OM_DUPLICATE_RESOURCE")]
    [TestCase("invalid-location", "OM_IDENTIFIER")]
    [TestCase("unknown-identifier", "OM_IDENTIFIER")]
    [TestCase("contradictory-role", "OM_IDENTIFIER")]
    [TestCase("missing-rule", "OM_RULE_REQUIRED")]
    [TestCase("rule-context", "OM_RULE_SCOPE")]
    [TestCase("head-as-read", "OM_UNSUPPORTED")]
    [TestCase("unsupported-parent-create", "OM_UNSUPPORTED")]
    [TestCase("missing-relationship", "OM_AUTH_CONTEXT")]
    [TestCase("reversed-relationship", "OM_RELATIONSHIP")]
    [TestCase("missing-operation", "OM_UNMAPPED_OPERATION")]
    [TestCase("version", "OM_VERSION")]
    public void Execute_ReportsInvalidOrIncompleteMappingsWithoutEligibleOperations(string fault, string diagnostic)
    {
        var read = Mapping.Operations[0];
        var head = Mapping.Operations[1];
        var post = Mapping.Operations[2];
        var candidate = fault switch
        {
            "unknown-operation" => Mapping with { Operations = [read with { OperationKey = "GET /unknown" }, head, post] },
            "duplicate-operation" => Mapping with { Operations = [.. Mapping.Operations, read] },
            "unknown-resource" => Mapping with { Resources = [new("/unknown", "document"), Mapping.Resources[1]] },
            "unknown-type" => Mapping with { Resources = [new(Document, "unknown"), Mapping.Resources[1]] },
            "duplicate-resource" => Mapping with { Resources = [.. Mapping.Resources, new(Document, "attachment")] },
            "invalid-location" => Mapping with { Operations = [read with { Identifiers = [Target with { Location = "query" }] }, head, post] },
            "unknown-identifier" => Mapping with { Operations = [read with { Identifiers = [Target with { ParameterName = "otherId" }] }, head, post] },
            "contradictory-role" => Mapping with { Operations = [read, head, post with { Identifiers = [Target] }] },
            "missing-rule" => Mapping with { Operations = [read with { Rule = null }, head, post] },
            "rule-context" => Mapping with { Operations = [read with { Rule = new("attachment", "read") }, head, post] },
            "head-as-read" => Mapping with { Operations = [read, read with { OperationKey = Head }, post] },
            "unsupported-parent-create" => Mapping with { Operations = [read, head, post with { ExclusionReason = null }] },
            "missing-relationship" => Mapping with { Relationships = [] },
            "reversed-relationship" => Mapping with { Relationships = [new(Attachment, Document)] },
            "missing-operation" => Mapping with { Operations = [read, post] },
            _ => Mapping with { Version = 9 }
        };

        var result = new MapOpenApiAuthorization(new AuthorizationOracle()).Execute(Discover(), candidate,
            ValidatedDetectionConfiguration.Create(CreateModel()));

        Assert.That(result.Diagnostics.Select(item => item.Code), Does.Contain(diagnostic));
        Assert.That(result.EligibleForScenarioGeneration, Is.False);
        Assert.That(result.Operations, Is.Empty);
        Assert.That(result.Outcome, Is.EqualTo(fault == "missing-operation" ? OpenApiMappingOutcome.RequiresReview : OpenApiMappingOutcome.Failed));
    }

    [Test]
    public void MissingPolicyReferenceAndAmbiguousModelRulesRemainConfigurationErrors()
    {
        var input = CreateModel();
        var rule = new AccessRule("document", "read", true, true);
        input.Rules.Add(rule);
        var ambiguous = Assert.Throws<ConfigurationValidationException>(() => ValidatedDetectionConfiguration.Create(input))!;
        Assert.That(ambiguous.Errors.Select(item => item.Code), Does.Contain("CFG_AMBIGUOUS_RULE"));

        var mapping = Mapping with
        {
            Operations = [Mapping.Operations[0] with { ExclusionReason = "Fixture exclusion" }, .. Mapping.Operations.Skip(1)]
        };
        var withoutDocumentRule = CreateModel("attachment");
        var result = new MapOpenApiAuthorization(new AuthorizationOracle()).Execute(Discover(), mapping,
            ValidatedDetectionConfiguration.Create(withoutDocumentRule));
        Assert.That(result.Diagnostics.Select(item => item.Code), Does.Contain("OM_UNKNOWN_RULE"));
    }

    private static OpenApiDiscoveryResult Discover()
    {
        var parameter = new OpenApiParameterMetadata("documentId", "path", true, OpenApiParameterOrigin.PathItem,
            new("string", "uuid", null, null), null);
        var read = new OpenApiOperationMetadata("GET", "getDocument", null, [], [parameter], null, [],
            OpenApiSecurityMode.ExplicitEmpty, []);
        var body = new OpenApiBodyMetadata(true, null, [new("application/json", new("object", null, "#/components/schemas/Attachment", null))]);
        var spec = new OpenApiSpecification("3.0.3", "Fixture", "1", [],
            [
                new("/documents/{documentId}", [], [read, read with { Method = "HEAD", OperationId = null }]),
                new(Attachment, [], [read with { Method = "POST", OperationId = "create", RequestBody = body }])
            ], [], [], []);
        return new DiscoverOpenApi().Execute(new(spec, []));
    }

    private static DetectionConfiguration CreateModel(string ruleType = "document")
    {
        var org = new Guid("00000000-0000-0000-0001-000000000001");
        var other = new Guid("00000000-0000-0000-0001-000000000002");
        var owner = new TestIdentity(new("00000000-0000-0000-0000-000000000001"), org, "member", "env:OWNER_FIXTURE");
        return new()
        {
            Identities =
            [
                new("owner", owner),
                new("peer", owner with { Id = new("00000000-0000-0000-0000-000000000002") }),
                new("external", owner with { Id = new("00000000-0000-0000-0000-000000000003"), OrganizationId = other })
            ],
            Resources = [new("document", owner.Id, org, "document"), new("attachment", owner.Id, org, "attachment")],
            Operations = [new(new("baseline", "GET", "/resources/{id}"), ruleType, "read")],
            Rules = [new(ruleType, "read", true, true)]
        };
    }
}
