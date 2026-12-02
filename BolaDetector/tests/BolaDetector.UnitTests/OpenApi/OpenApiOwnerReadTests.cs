using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class OpenApiOwnerReadTests
{
    [Test]
    public async Task FailedInspection_PreservesDiagnosticsWithoutRuntimeObservation()
    {
        var boundary = new UnavailableInput();
        var observation = Create(boundary);

        var result = await observation.ExecuteAsync("fixture.yaml", "mapping.json", "GET /documents/{documentId}",
            AuthorizationContext.Owner);

        Assert.That(result.Outcome, Is.EqualTo(OpenApiOwnerReadOutcome.Rejected));
        Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("OA_VERSION"));
        Assert.That(result.Trace, Is.Null);
        Assert.That(boundary.Inspections, Is.EqualTo(1));
    }

    [Test]
    public void Cancellation_PreventsInspectionAndRuntimeObservation()
    {
        var boundary = new UnavailableInput();
        Assert.ThrowsAsync<OperationCanceledException>(() => Create(boundary).ExecuteAsync(
            "fixture.yaml", "mapping.json", "GET /documents/{documentId}", AuthorizationContext.Owner, new CancellationToken(true)));
        Assert.That(boundary.Inspections, Is.Zero);
    }

    private static ObserveOpenApiOwnerRead Create(UnavailableInput input)
    {
        var oracle = new AuthorizationOracle();
        var mapper = new MapOpenApiAuthorization(oracle);
        return new(new(input, new(), input, mapper, new(mapper, oracle), new(), new()), oracle, input, input);
    }

    private sealed class UnavailableInput : IOpenApiInspector, IOpenApiMappingLoader, IScenarioRequestExecutor, IReadEvidenceVerifier
    {
        public int Inspections { get; private set; }

        public Task<OpenApiInspectionResult> InspectFileAsync(string path, CancellationToken cancellationToken = default)
        {
            Inspections++;
            return Task.FromResult(new OpenApiInspectionResult(null,
                [new("OA_VERSION", OpenApiDiagnosticSeverity.Error, "$", "Unsupported version.")]));
        }

        public OpenApiInspectionResult Inspect(string document, OpenApiDocumentFormat format, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected inline inspection.");

        public Task<(OpenApiMappingConfiguration Mapping, ValidatedDetectionConfiguration Model)> LoadAsync(string path,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected mapping load.");

        public Task<ObservedResponse> ExecuteAsync(ApiOperation operation, TestResource resource, TestIdentity identity,
            ValidatedDetectionConfiguration configuration, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected runtime dispatch.");

        public ReadEvidence Verify(string resourceId, ObservedResponse baseline, ObservedResponse actual,
            ValidatedDetectionConfiguration configuration) => throw new InvalidOperationException("Unexpected evidence verification.");
    }
}
