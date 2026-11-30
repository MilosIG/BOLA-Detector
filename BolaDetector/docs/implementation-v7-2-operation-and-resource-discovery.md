# Phase 7.2 · Operation and resource discovery

Phase 7.1 established local OpenAPI inspection and immutable normalized metadata. Phase 7.2 consumes a successful inspection and reports operation, resource, identifier, and relationship **candidates**. Discovery has no HTTP, file, credential, or authorization dependency. It does not produce executable detection scenarios or confirm object-level mappings.

## Architecture and result model

`DiscoverOpenApi` is a stateless Application use case. `OpenApiDiscoveryStructure` interprets only normalized metadata. Infrastructure retains responsibility for the existing parser and registers the discovery use case. The Demo reuses local inspection, runs discovery only on eligible data, and serializes its outcome.

```mermaid
flowchart LR
    A[Local JSON or YAML] --> B[Existing Infrastructure inspector]
    B --> C[Immutable inspection result]
    C --> D[Application DiscoverOpenApi]
    D --> E[Immutable operations and candidates]
    D --> F[Structured diagnostics]
    E --> G[Demo JSON report]
    F --> G
```

The result includes the API versions, title, servers and security metadata, operations with their full normalized metadata, resource and identifier candidates, parent–child candidates, and diagnostics. Each operation key is the normalized HTTP method, a space, and the exact path template. An `operationId` is descriptive metadata. Missing or duplicate operation IDs never collapse distinct operations. A duplicate method-and-path key is fatal. Phase 7.1 rejects duplicate OpenAPI operation IDs in file input. Discovery can still report duplicates explicitly if provided in normalized metadata by another caller.

## Candidate rules

| Operation | Structurally supported item | Structurally supported collection |
| --- | --- | --- |
| GET | Read | List |
| POST | Ambiguous | Create |
| PUT or PATCH | Update | Ambiguous |
| DELETE | Delete | Ambiguous |
| HEAD | Metadata | Metadata |
| OPTIONS, TRACE, or unrecognized | Unsupported | Unsupported |

The method does not establish business semantics. Paths without a supported target are ambiguous for conventional methods. The original operation remains in the report even when no classification can be inferred.

The path walk recognizes one optional leading `api` and one optional `vN` prefix. These segments remain in resource keys. It then looks for alternating collection and item segments. An item requires a matching declared, required path parameter with absent type, string type, or integer type, plus an ID-style name or a string UUID format. Names recognized are `id`, camel-case suffix `Id` or `ID`, and underscore or hyphen suffixes. Query and header parameters remain in operation metadata. Identifier evidence includes the normalized parameter, the exact path segment and its zero-based index, and the inferred role when distinguishable.

A terminal collection needs either a corroborating item route or a named request/2xx response schema compatible with the literal collection segment. Schema compatibility uses an exact case-insensitive match, or the schema name plus `s`. This check does not singularize labels or merge distinct paths. Unsupported prefixes, custom suffixes and non-identifier path parameters remain ambiguous. For example, `POST /documents/{id}/publish` retains the document parameter but does not infer a target or Create candidate from an unsupported suffix. Nonmatching payload schema hints remain visible and trigger review rather than overriding structural evidence.

A nested resource produces a relationship candidate between adjacent resources in the supported path walk. A child collection can have a parent identifier and no child identifier. Item routes can expose separate parent and target identifiers. Relationships express structural evidence only. They imply no ownership, organization, cascade policy, authorization, or vulnerability classification.

## Diagnostics, ordering and limits

An unavailable or failed inspection yields `Failed` and no discovered operations. Empty operation sets, duplicate or missing operation IDs, ambiguous paths or classifications, non-resource path parameters, multiple identifiers, and conflicting schema hints raise review warnings. `Candidates` and `RequiresReview` both mean discovery completed. Neither certifies a mapping. All collections are immutable. Output is ordered by method-and-path key, resource key and relationship key using ordinal order. An invocation keeps no mutable state afterward.

The report preserves security mode, inherited requirements, explicit empty requirements, alternatives and scopes through the existing inspection models. Authentication metadata and declared servers never configure the executor or determine object-level access.

## CLI

From the solution directory:

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --discover-openapi configs/openapi-example.json
dotnet run --project src/BolaDetector.Demo -c Release -- --discover-openapi configs/openapi-example.yaml
```

The command exits 0 on completed candidate discovery, including results that require review. Invalid usage, failed inspection, or fatal discovery diagnostics exit 1. Cancellation exits 130. The original `--inspect-openapi` command is preserved. Discovery needs no running API.

## Source inventory

- Application discovery contracts, orchestration and structural candidate rules. [OpenApiDiscoveryResult.cs](../src/BolaDetector.Application/Models/Detection/OpenApiDiscoveryResult.cs), [DiscoverOpenApi.cs](../src/BolaDetector.Application/UseCases/DiscoverOpenApi.cs), [OpenApiDiscoveryStructure.cs](../src/BolaDetector.Application/UseCases/OpenApiDiscoveryStructure.cs)
- Opt-in DI and CLI composition. [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [OpenApiInspectionDemo.cs](../src/BolaDetector.Demo/OpenApiInspectionDemo.cs)
- Coverage for pure discovery, the existing inspection pipeline, and the CLI. [OpenApiDiscoveryTests.cs](../tests/BolaDetector.UnitTests/OpenApi/OpenApiDiscoveryTests.cs), [OpenApiInspectionIntegrationTests.cs](../tests/BolaDetector.IntegrationTests/Configuration/OpenApiInspectionIntegrationTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs)
- Usage documentation. [README](../README.md)

## Verification

The owner independently verified 220 Unit, 44 Integration and 13 End-to-End tests after Phase 7.1, for 277 total passes. This run selected the metadata and configuration regressions below.

| Suite | Historical passes | Selected and passed | Failed | Skipped | New passes |
| --- | ---: | ---: | ---: | ---: | ---: |
| Unit | 220 | 44 | 0 | 0 | 4 |
| Integration | 44 | 17 | 0 | 0 | 1 |
| End-to-End | 13 | 3 | 0 | 0 | 1 |
| Total | 277 | 64 | 0 | 0 | 6 |

All seven architecture tests passed in the Unit selection. The process test held open a local listener and observed no connection from either successful or rejected discovery. The default Read Detection demo and the unfiltered suite were outside this run.

The standard Release build and the diagnostic retry exited 1 without an actionable diagnostic. The single-node Release build exited 0 with zero warnings and errors. Formatting exited 0. An initial test run used an Application binary compiled before the final identifier-role change. Rebuilding before running the final filters resolved that mismatch.

Commands from the solution directory:

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -v:diag
dotnet build BolaDetector.sln -c Release -m:1

dotnet test tests/BolaDetector.UnitTests -c Release --no-build --filter 'FullyQualifiedName~OpenApi|FullyQualifiedName~DependencyRulesTests|FullyQualifiedName~ConfigurationValidatorTests|FullyQualifiedName~ValidatedDetectionConfigurationTests'

dotnet test tests/BolaDetector.IntegrationTests -c Release --no-build --filter 'FullyQualifiedName~OpenApiInspectionIntegrationTests|FullyQualifiedName~ConfigurationFlowTests'

dotnet test tests/BolaDetector.EndToEndTests -c Release --no-build --filter 'FullyQualifiedName~OpenApiInspectionIsSelected|FullyQualifiedName~OpenApiDiscoveryIsSelected|FullyQualifiedName~Demo_WhenIdentitiesAreNull'

dotnet format BolaDetector.sln --verify-no-changes --no-restore

dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --discover-openapi configs/openapi-example.json
dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --discover-openapi configs/openapi-example.yaml
```

The JSON and YAML CLI runs exited 0 and produced identical reports with two resource candidates, one relationship candidate and three operations. The GET is a Read candidate with `documentId` as a target identifier. HEAD is a Metadata candidate with no operation ID. POST is a Create candidate for the attachment collection with `documentId` as a parent identifier. A temporary OpenAPI 3.1 document exited 1 with `OA_VERSION` and `OD_INSPECTION_FAILED` and no discovered operations.

```powershell
$invalid = Join-Path ([IO.Path]::GetTempPath()) ('discovery-' + [guid]::NewGuid().ToString('N') + '.json')
try {
    [IO.File]::WriteAllText($invalid, '{"openapi":"3.1.0","info":{"title":"Example","version":"1"},"paths":{}}')
    dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --discover-openapi $invalid
    $LASTEXITCODE
} finally {
    Remove-Item -LiteralPath $invalid
}
```

## Phase 7.3

Phase 7.3 can use method-and-path keys and candidate resource keys as stable references in explicit mappings. Confirm operation meaning, identifier roles and relationship semantics against the explicit resource and authorization models. Placeholder renames can produce distinct resource keys. Alias resolution and irregular collection names need explicit configuration.
