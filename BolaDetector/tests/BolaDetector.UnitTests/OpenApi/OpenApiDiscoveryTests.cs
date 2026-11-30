using System.Text.Json;
using BolaDetector.Application;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class OpenApiDiscoveryTests
{
    [Test]
    public void Discover_UsesConventionalCandidatesAndRetainsUnsupportedOperations()
    {
        var id = Parameter("documentId", "path");
        var region = Parameter("region", "path");
        var input = Inspect(
            Path("/api/v2/documents", Operation("GET", "browse"), Operation("POST", "create"), Operation("OPTIONS", "options")),
            Path("/api/v2/documents/{documentId}", Operation("GET", "browse", id), Operation("PUT", "replace", id),
                Operation("PATCH", "patch", id), Operation("DELETE", "remove", id), Operation("HEAD", null, id)),
            Path("/api/v2/documents/{documentId}/publish", Operation("POST", "publish", id)),
            Path("/api/v2/regions/{region}", Operation("GET", "region", region)));

        var result = new DiscoverOpenApi().Execute(input);

        Assert.That(result.Outcome, Is.EqualTo(OpenApiDiscoveryOutcome.RequiresReview));
        Assert.That(result.Operations.ToDictionary(item => item.Key, item => item.Classification), Is.EquivalentTo(
            new Dictionary<string, OpenApiOperationCandidate>
            {
                ["GET /api/v2/documents"] = OpenApiOperationCandidate.List,
                ["POST /api/v2/documents"] = OpenApiOperationCandidate.Create,
                ["OPTIONS /api/v2/documents"] = OpenApiOperationCandidate.Unsupported,
                ["GET /api/v2/documents/{documentId}"] = OpenApiOperationCandidate.Read,
                ["PUT /api/v2/documents/{documentId}"] = OpenApiOperationCandidate.Update,
                ["PATCH /api/v2/documents/{documentId}"] = OpenApiOperationCandidate.Update,
                ["DELETE /api/v2/documents/{documentId}"] = OpenApiOperationCandidate.Delete,
                ["HEAD /api/v2/documents/{documentId}"] = OpenApiOperationCandidate.Metadata,
                ["POST /api/v2/documents/{documentId}/publish"] = OpenApiOperationCandidate.Ambiguous,
                ["GET /api/v2/regions/{region}"] = OpenApiOperationCandidate.Ambiguous
            }));
        Assert.That(result.Resources.Select(item => item.Key), Is.EqualTo(new[] { "/api/v2/documents" }));
        Assert.That(result.Operations.Single(item => item.Metadata.OperationId == "publish").TargetResourceKey, Is.Null);
        Assert.That(result.Operations.Single(item => item.Metadata.OperationId == "publish").IdentifierCandidates.Single().Role,
            Is.EqualTo(OpenApiIdentifierRole.Unassigned));
        Assert.That(result.Operations.Single(item => item.Metadata.OperationId == "region").IdentifierCandidates, Is.Empty);
        Assert.That(result.Diagnostics.Count(item => item.Code == "OD_DUPLICATE_OPERATION_ID"), Is.EqualTo(2));
        Assert.That(result.Diagnostics.Select(item => item.Code), Does.Contain("OD_MISSING_OPERATION_ID").And.Contain("OD_NON_RESOURCE_PARAMETER"));
    }

    [Test]
    public void Discover_SeparatesParentAndTargetIdentifiersAndPreservesMetadata()
    {
        var parent = Parameter("documentId", "path");
        var child = Parameter("token", "path") with { Schema = new("string", "uuid", null, null) };
        var query = Parameter("id", "query");
        var security = new OpenApiSecurityAlternative([new("scheme", ["example:read"])]);
        var read = Operation("GET", "attachment", parent, child, query) with
        {
            SecurityMode = OpenApiSecurityMode.Explicit,
            Security = [security],
            Responses = [new("200", null, [new("application/json", new("object", null, "#/components/schemas/Envelope", null))])]
        };
        var create = Operation("POST", "create", parent) with { SecurityMode = OpenApiSecurityMode.ExplicitEmpty };
        var input = Inspect(Path("/documents/{documentId}/attachments/{token}", read),
            Path("/documents/{documentId}/attachments", create));

        var result = new DiscoverOpenApi().Execute(input);

        var item = result.Operations.Single(operation => operation.Metadata.OperationId == "attachment");
        Assert.That(item.Metadata, Is.SameAs(read));
        Assert.That(item.IdentifierCandidates.Select(identifier => (identifier.Parameter.Name, identifier.Role, identifier.SegmentIndex)),
            Is.EqualTo(new[] { ("documentId", OpenApiIdentifierRole.Parent, 1), ("token", OpenApiIdentifierRole.Target, 3) }));
        Assert.That(item.IdentifierCandidates[1].Evidence.Select(evidence => evidence.Kind), Does.Contain(OpenApiDiscoveryEvidenceKind.UuidFormat));
        Assert.That(result.Diagnostics.Select(entry => entry.Code), Does.Contain("OD_SCHEMA_HINTS").And.Contain("OD_MULTIPLE_IDENTIFIERS"));
        var collection = result.Operations.Single(operation => operation.Metadata.OperationId == "create");
        Assert.That(collection.Classification, Is.EqualTo(OpenApiOperationCandidate.Create));
        Assert.That(collection.IdentifierCandidates.Select(identifier => identifier.Role), Is.EqualTo(new[] { OpenApiIdentifierRole.Parent }));
        Assert.That(collection.Metadata.SecurityMode, Is.EqualTo(OpenApiSecurityMode.ExplicitEmpty));
        Assert.That(result.Relationships.Single().ParentResourceKey, Is.EqualTo("/documents"));
        Assert.That(result.Relationships.Single().ChildResourceKey, Is.EqualTo("/documents/{documentId}/attachments"));
    }

    [Test]
    public void Discover_OrdersOperationsIndependentlyAndKeepsPreviousResultsImmutable()
    {
        var discover = new DiscoverOpenApi();
        var a = Path("/a/{id}", Operation("GET", "a", Parameter("id", "path")));
        var b = Path("/b/{id}", Operation("GET", "b", Parameter("id", "path")));
        var first = discover.Execute(Inspect(b, a));
        var repeated = discover.Execute(Inspect(a, b));
        var empty = discover.Execute(Inspect());

        Assert.That(JsonSerializer.Serialize(repeated), Is.EqualTo(JsonSerializer.Serialize(first)));
        Assert.That(first.Operations.Select(item => item.Key), Is.EqualTo(new[] { "GET /a/{id}", "GET /b/{id}" }));
        Assert.That(first.Operations.RemoveAt(0), Has.Length.EqualTo(1));
        Assert.That(first.Operations, Has.Length.EqualTo(2));
        Assert.That(empty.Outcome, Is.EqualTo(OpenApiDiscoveryOutcome.RequiresReview));
        Assert.That(empty.Diagnostics.Single().Code, Is.EqualTo("OD_NO_OPERATIONS"));
    }

    [Test]
    public void Discover_RejectsUnavailableOrFailedInspectionAndDuplicateMethodPath()
    {
        var discover = new DiscoverOpenApi();
        var complete = Inspect(Path("/health", Operation("GET", "health")));
        var error = new OpenApiInspectionDiagnostic("OA_VERSION", OpenApiDiagnosticSeverity.Error, "/openapi", "Unsupported.");
        var incomplete = discover.Execute(complete with { Diagnostics = [error] });
        var duplicate = discover.Execute(Inspect(Path("/health", Operation("GET", "one"), Operation("GET", "two"))));

        Assert.That(discover.Execute(null).Outcome, Is.EqualTo(OpenApiDiscoveryOutcome.Failed));
        Assert.That(incomplete.Operations, Is.Empty);
        Assert.That(incomplete.Diagnostics.Select(item => item.Code), Does.Contain("OA_VERSION").And.Contain("OD_INSPECTION_FAILED"));
        Assert.That(duplicate.Diagnostics.Single().Code, Is.EqualTo("OD_DUPLICATE_OPERATION"));
        Assert.That(duplicate.Succeeded, Is.False);
    }

    private static OpenApiInspectionResult Inspect(params OpenApiPathMetadata[] paths) =>
        new(new("3.0.3", "Discovery fixture", "1", [], [.. paths], [], [], []), []);
    private static OpenApiPathMetadata Path(string template, params OpenApiOperationMetadata[] operations) =>
        new(template, [], [.. operations]);
    private static OpenApiOperationMetadata Operation(string method, string? id, params OpenApiParameterMetadata[] parameters) =>
        new(method, id, null, [], [.. parameters], null, [], OpenApiSecurityMode.Inherited, []);
    private static OpenApiParameterMetadata Parameter(string name, string location) =>
        new(name, location, true, OpenApiParameterOrigin.PathItem, new("string", null, null, null), null);
}
