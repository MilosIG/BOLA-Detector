# Phase 7.1 · OpenAPI specification parsing

The existing `IOpenApiImporter.Parse` contract returns a flat list of `ApiOperation` values using Microsoft.OpenApi.Readers. It remains available for existing callers. The previous contract did not expose normalized specification metadata, its diagnostic messages came directly from the parser, and it had no bounded local-file inspection path. The new `IOpenApiInspector` contract adds these capabilities without changing the detection configuration or executor.

## Architecture and supported input

Application owns the inspection port, immutable specification and diagnostic records. Infrastructure owns file loading, syntax checks, OpenAPI parsing, and projection. The existing importer implements both ports. DI resolves the same stateless instance for both. The CLI only selects the port and serializes its output.

This phase supports **OpenAPI 3.0.x**, including UTF-8 JSON and YAML. JSON is syntax-checked as strict JSON. YAML input must contain one document. OpenAPI 3.1 and Swagger 2.0 return an explicit version diagnostic through the inspection port. The installed Microsoft.OpenApi.Readers 1.6.30 remains the OpenAPI parser. Its existing SharpYaml 2.1.1 dependency supplies a syntax tree and an event preflight. The latter preserves distinctions such as omitted versus explicitly empty `security` and applies the parser limits before model traversal. Both packages supply .NET Standard 2.0 assets consumed by the .NET 8 build. No package was added or upgraded. The project contains no academic reference PDFs for this phase.

```mermaid
flowchart LR
    F[Local UTF-8 file] --> B[Infrastructure checks path and size]
    B --> S[Syntax and reference preflight]
    S --> P[Existing OpenAPI reader with external resolution disabled]
    P --> N[Validate and normalize]
    N --> I[Immutable Application specification and diagnostics]
    I --> C[Inspection CLI JSON]
```

## Model and normalization

The model preserves the OpenAPI and API versions, title, top-level server declarations, paths, operations, methods, verbatim operation identifiers, summaries, effective parameters, request bodies, response metadata, shallow schemas, and security metadata. It also keeps path and operation server declarations separate. Servers are metadata and never become transport targets.

Paths, operations, parameter keys, response statuses, component names, scheme names within each alternative, and scopes are sorted ordinally. Declared server preference and security alternative order are retained. All exposed collections are immutable, and parser objects stay inside Infrastructure.

Effective parameters are merged by location and name. Operation declarations override path declarations with the same key, and each normalized parameter records its origin. Duplicate declarations at one level are errors. Every templated path parameter must be declared, marked required, and match a placeholder. Inspection makes no claim that a path parameter identifies a business resource.

The reader does not load external references. The preflight accepts direct local pointers to schemas, parameters, request bodies, responses, and security schemes and checks that the target exists. Projection resolves supported references by component kind and preserves their identities. It retains a shallow schema description and direct property metadata for declared components. A recursive property references its schema by name without expanding the graph. Cyclic aliases are rejected when encountered during projection. OpenAPI request and response schemas are intended for inspection metadata, with no payload generation or ownership inference.

Omitted operation security inherits the global alternatives. An explicit empty array clears requirements. An explicit array can contain OR alternatives, each of which contains its ANDed schemes and scopes, and an empty requirement object remains an anonymous alternative. Supported representations include HTTP and bearer settings, API key names and locations, OAuth2 flow URLs and scope names, and the OpenID Connect discovery URL. They describe authentication metadata only. The authorization model remains independent.

## Input limits and diagnostics

The file adapter accepts .json, .yaml, and .yml paths with a 1 MiB ceiling. It rejects remote URI paths, Windows network and device paths, and symbolic links or filesystem reparse points. The syntax preflight caps nesting at 64 and parser events at 50,000. YAML anchors and aliases are excluded from this bounded profile. Cancellation propagates during asynchronous reads, preflight, and projection. The synchronous third-party reader is bounded but does not receive a cancellation token.

Diagnostics include a stable code, severity, safe section location, and fixed text. They omit parser error text, raw documents and file paths. Credential user information, query strings, and fragments are removed from reported URLs with a warning. Successful reports can include warnings. Failed reports carry no specification. Representative codes include `OA_FORMAT`, `OA_VERSION`, `OA_SYNTAX`, `OA_STRUCTURE`, `OA_PATH_PARAMETER`, `OA_EXTERNAL_REFERENCE`, `OA_UNRESOLVED_REFERENCE`, and `OA_LIMIT`.

The model intentionally omits callbacks, detailed parameter serialization and content settings, full schema constraints and composition, example bodies, and payload generation. Other component pointer types, external files, and nested JSON Pointers are outside the supported reference profile. Preflight treats a `$ref` key anywhere in the input conservatively as a reference. An example or extension that uses that key as literal data can therefore be rejected. Inline schema metadata is shallow, and no parser or projection provides exhaustive OpenAPI conformance validation.

## CLI and examples

From the solution directory:

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --inspect-openapi configs/openapi-example.json
dotnet run --project src/BolaDetector.Demo -c Release -- --inspect-openapi configs/openapi-example.yaml
```

The two fixtures describe the same document and attachment API. They include GET, HEAD, and POST, inherited and overridden parameters, resolved request and response references, recursive schema metadata, and inherited, empty, and explicit security. Exit 0 indicates a successful report, including a report with warnings. Exit 1 indicates invalid usage, unreadable input, or an invalid or unsupported specification. Caller cancellation returns 130. Inspection never runs an operation or connects to a declared server.

## Source inventory

- Application contracts and models. [IOpenApiInspector.cs](../src/BolaDetector.Application/Abstractions/Importing/IOpenApiInspector.cs), [OpenApiInspectionResult.cs](../src/BolaDetector.Application/Models/Detection/OpenApiInspectionResult.cs)
- Infrastructure parser, preflight, projection, local input, and DI. [OpenApiImporter.cs](../src/BolaDetector.Infrastructure/OpenApi/OpenApiImporter.cs), [OpenApiImporter.Inspection.cs](../src/BolaDetector.Infrastructure/OpenApi/OpenApiImporter.Inspection.cs), [OpenApiInputDocument.cs](../src/BolaDetector.Infrastructure/OpenApi/OpenApiInputDocument.cs), [OpenApiSpecificationProjection.cs](../src/BolaDetector.Infrastructure/OpenApi/OpenApiSpecificationProjection.cs), [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs)
- CLI and fixtures. [OpenApiInspectionDemo.cs](../src/BolaDetector.Demo/OpenApiInspectionDemo.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [JSON fixture](../configs/openapi-example.json), [YAML fixture](../configs/openapi-example.yaml)
- Verification. [OpenApiInspectionTests.cs](../tests/BolaDetector.UnitTests/OpenApi/OpenApiInspectionTests.cs), [OpenApiInspectionIntegrationTests.cs](../tests/BolaDetector.IntegrationTests/Configuration/OpenApiInspectionIntegrationTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs), [DependencyRulesTests.cs](../tests/BolaDetector.UnitTests/Architecture/DependencyRulesTests.cs)

## Verification

The owner's historical baseline was 203 Unit, 43 Integration, and 12 End-to-End tests (258 total), a clean Release build and formatting, and 35/35 offline and 40/40 complete evaluation cases. The current filtered run yielded:

| Suite | Historical passed | Current selected and passed | Failed | Skipped | New passes |
| --- | ---: | ---: | ---: | ---: | ---: |
| Unit | 203 | 126 | 0 | 0 | 17 |
| Integration | 43 | 27 | 0 | 0 | 1 |
| End-to-End | 12 | 12 | 0 | 0 | 1 |
| Total | 258 | 165 | 0 | 0 | 19 |

All seven architecture tests passed. The process test observed no pending connection to its loopback listener for either the declared server or the external reference. The existing flat importer tests and selected authorization-neutral regressions passed. The default Read Detection demo and the unfiltered suite were outside this run.

The standard Release build and diagnostic retry each exited 1 without an actionable diagnostic. The single-node Release build exited 0 with zero errors and zero warnings. Formatting exited 0. Both checked-in fixtures exited 0 and yielded identical structured reports with OpenAPI 3.0.3, two paths, three operations, and zero diagnostics. A temporary OpenAPI 3.1.0 JSON document exited 1 with `OA_VERSION`.

Commands from the solution directory:

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -v:diag

dotnet build BolaDetector.sln -c Release -m:1

dotnet test tests/BolaDetector.UnitTests -c Release --no-build --filter 'FullyQualifiedName~OpenApi|FullyQualifiedName~DependencyRulesTests|FullyQualifiedName~ConfigurationValidatorTests|FullyQualifiedName~ValidatedDetectionConfigurationTests|FullyQualifiedName~DocumentSequenceTests|FullyQualifiedName~RecordedWriteAssessmentTests|FullyQualifiedName~RecordedDeleteAssessmentTests|FullyQualifiedName~UnifiedDetectionAnalysisTests|FullyQualifiedName~DetectionEvaluationTests'

dotnet test tests/BolaDetector.IntegrationTests -c Release --no-build --filter 'FullyQualifiedName~OpenApiInspectionIntegrationTests|FullyQualifiedName~ConfigurationFlowTests|FullyQualifiedName~RelatedResourceHttpTests|FullyQualifiedName~OwnerCanCreateReadUpdateAndDeleteDocument'

dotnet test tests/BolaDetector.EndToEndTests -c Release --no-build --filter 'FullyQualifiedName~LocalRegressionTests&FullyQualifiedName!~Demo_WhenUsingDefaultReadConfiguration'

dotnet format BolaDetector.sln --verify-no-changes --no-restore

dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --inspect-openapi configs/openapi-example.json
dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --inspect-openapi configs/openapi-example.yaml

$invalid = Join-Path ([IO.Path]::GetTempPath()) ('openapi-' + [guid]::NewGuid().ToString('N') + '.json')
try {
    [IO.File]::WriteAllText($invalid, '{"openapi":"3.1.0","info":{"title":"Example","version":"1"},"paths":{}}')
    dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --inspect-openapi $invalid
    $LASTEXITCODE
} finally {
    Remove-Item -LiteralPath $invalid
}
```

## Phase 7.2

Phase 7.2 can build an explicit operation and resource mapping over the immutable metadata. Path parameters and authentication declarations can inform that mapping while object-level authorization remains tied to the configured access rules.
