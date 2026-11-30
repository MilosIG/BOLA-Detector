# Phase 7.3 · Authorization model mapping

Phase 7.2 reports candidate operations and resources. Phase 7.3 adds a versioned, explicit mapping against the existing validated authorization model. It works on metadata and does not generate scenarios or execute operations.

## Architecture and authorization semantics

Application owns immutable mapping contracts and the mapping use case. Infrastructure loads bounded local JSON and delegates authorization-model parsing and validation to the existing configuration code. The same validated snapshot supplies resource types, owners, identities, organizations, and rules. It remains outside DI and is omitted from the report. The Demo composes inspection, discovery, local input, and mapping. Domain, the current generator, and HTTP transport retain their contracts.

```mermaid
flowchart LR
    A[Local JSON or YAML OpenAPI] --> I[Existing inspector]
    I --> D[Existing metadata discovery]
    M[Local mapping JSON] --> L[Infrastructure loader]
    P[Existing model JSON] --> L
    L --> V[ValidatedDetectionConfiguration]
    D --> U[Application mapping and validation]
    L --> U
    V --> U
    U --> O[Existing oracle checks configured owner baseline]
    U --> R[Immutable mapping report]
```

The existing oracle delegates to `AccessRule.Allows`. It can check a supplied resource's type, ownership and organization for a rule selected by action. The existing configured detection model supports only Read. It has no claim for a child-creation permission evaluated through a parent, inherited ownership, relationship-based permission, or a general policy language. The mapping preserves a proposed parent authorization context on an excluded operation without resolving it to a Read rule.

OpenAPI security declarations specify authentication mechanisms, alternatives and scopes. They cannot establish which actor owns a specific object or which organization and action restrictions apply. The report preserves discovery security metadata separately from explicitly resolved object rules. Tests use the existing oracle to verify an allowed owner, denied same-organization non-owner, and denied cross-organization non-owner.

## Version 1 configuration

| Field | Meaning |
| --- | --- |
| `version` | Required version number, currently 1 |
| `authorizationModel` | JSON model filename in the mapping file's directory |
| `resources` | Unique discovery keys paired with types present in the existing model |
| `relationships` | Confirmed discovery parent and child keys with both resources mapped |
| `operations` | One row for each discovered method-and-path key, including exclusions |
| `operations[].meaning` | Explicit Read, Create, Update, Delete, List, Metadata or Custom |
| `operations[].targetResourceKey` | Mapped discovery target when confirmed |
| `operations[].authorizationResourceKey` | Explicit mapped target or confirmed ancestor |
| `operations[].rule` | Existing rule reference as an exact `resourceType` and `action` pair |
| `operations[].identifiers` | Explicit name, location, resource key and Target or Parent role |
| `operations[].exclusionReason` | Nonblank explanation for an explicitly excluded row |

An included operation must be an individual GET explicitly mapped to Read, with one confirmed target path identifier and a target-scoped Read rule. Required non-path inputs and required bodies cannot be supplied by the current Read model. Target placeholders retain their original names. The mapping confirms the binding without rewriting a route or substituting values. Parent bindings require a confirmed relationship and matching discovery identifier. Additional operations remain visible as exclusions where configured. An unresolved target in discovery may be excluded with a reason and an empty identifier array.

The [example mapping](../configs/openapi-example-mapping.json) references a [synthetic model in the existing configuration format](../configs/openapi-authorization-model.json). It confirms both resource types and the document–attachment relationship.

| Operation key | Meaning | Identifier | Authorization context and outcome |
| --- | --- | --- | --- |
| `GET /documents/{documentId}` | Read | Target `documentId` | Document, explicit `document/read` rule, eligible |
| `HEAD /documents/{documentId}` | Metadata | Target `documentId` | Excluded |
| `POST /documents/{documentId}/attachments` | Create | Parent `documentId` | Document context, excluded parent-scoped Create |

## Validation and CLI

Each local UTF-8 JSON file is limited to 1 MiB. Mapping deserialization rejects unknown fields, invalid enum values, malformed JSON, and duplicate keys. The model filename cannot traverse outside its mapping directory. Network paths and symbolic links or reparse points are rejected for the configuration files. Existing model errors retain their codes under the `authorizationModel` location.

Diagnostic codes include `OM_VERSION`, `OM_DISCOVERY`, `OM_OPERATION`, `OM_DUPLICATE_OPERATION`, `OM_RESOURCE_TYPE`, `OM_IDENTIFIER`, `OM_RELATIONSHIP`, `OM_AUTH_CONTEXT`, `OM_RULE_REQUIRED`, `OM_UNKNOWN_RULE`, `OM_UNSUPPORTED` and `OM_UNMAPPED_OPERATION`. Invalid mappings produce `Failed`. Missing operation rows produce `RequiresReview` when there are no fatal errors. Both outcomes keep eligibility false and expose unresolved operation keys. A complete validated map produces `Valid`. An all-excluded valid map has no eligible operations. Output orders resources, relationships, operations and diagnostics deterministically and does not expose configured identities or credential references.

From the solution directory:

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --map-openapi configs/openapi-example.json configs/openapi-example-mapping.json
dotnet run --project src/BolaDetector.Demo -c Release -- --map-openapi configs/openapi-example.yaml configs/openapi-example-mapping.json
```

Exit 0 indicates a valid mapping, 1 indicates fatal input or mapping errors or unresolved operations, and 130 indicates cancellation. No API process is required.

## Source inventory

- Application contracts, orchestration and validation. [OpenApiMappingConfiguration.cs](../src/BolaDetector.Application/Models/Configuration/OpenApiMappingConfiguration.cs), [IOpenApiMappingLoader.cs](../src/BolaDetector.Application/Abstractions/Importing/IOpenApiMappingLoader.cs), [MapOpenApiAuthorization.cs](../src/BolaDetector.Application/UseCases/MapOpenApiAuthorization.cs), [OpenApiOperationMappingValidation.cs](../src/BolaDetector.Application/UseCases/OpenApiOperationMappingValidation.cs)
- Infrastructure input and composition. [JsonOpenApiMappingLoader.cs](../src/BolaDetector.Infrastructure/Configuration/JsonOpenApiMappingLoader.cs), [JsonDetectionConfigurationLoader.cs](../src/BolaDetector.Infrastructure/Configuration/JsonDetectionConfigurationLoader.cs), [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs)
- Demo and fixtures. [OpenApiMappingDemo.cs](../src/BolaDetector.Demo/OpenApiMappingDemo.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [mapping](../configs/openapi-example-mapping.json), [model](../configs/openapi-authorization-model.json), [README](../README.md)
- Coverage. [OpenApiAuthorizationMappingTests.cs](../tests/BolaDetector.UnitTests/OpenApi/OpenApiAuthorizationMappingTests.cs), [OpenApiInspectionIntegrationTests.cs](../tests/BolaDetector.IntegrationTests/Configuration/OpenApiInspectionIntegrationTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs)

## Verification

The owner independently verified 224 Unit, 45 Integration and 14 End-to-End passes after Phase 7.2 (283 total). The current verification selected:

| Suite | Historical passes | Selected and passed | Failed | Skipped | New passes |
| --- | ---: | ---: | ---: | ---: | ---: |
| Unit | 224 | 62 | 0 | 0 | 18 |
| Integration | 45 | 19 | 0 | 0 | 2 |
| End-to-End | 14 | 4 | 0 | 0 | 1 |
| Total | 283 | 85 | 0 | 0 | 21 |

All seven architecture tests passed in the Unit selection. The process test observed no connection to the declared loopback server. The JSON and YAML CLI runs exited 0 and produced identical reports with three operations, one eligible Read, two explicit exclusions, two mapped resources, and one confirmed relationship. Unsupported mapping version 9 exited 1 with `OM_VERSION` and false eligibility. The default Read Detection demo and unfiltered suite were outside this run.

The standard Release command and diagnostic retry exited 1 without an actionable diagnostic. The single-node Release build passed with zero warnings and errors. Formatting exited 0.

Commands from the solution directory:

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -v:diag
dotnet build BolaDetector.sln -c Release -m:1

dotnet test tests/BolaDetector.UnitTests -c Release --no-build --filter 'FullyQualifiedName~OpenApi|FullyQualifiedName~DependencyRulesTests|FullyQualifiedName~ConfigurationValidatorTests|FullyQualifiedName~ValidatedDetectionConfigurationTests|FullyQualifiedName~AccessRuleTests'

dotnet test tests/BolaDetector.IntegrationTests -c Release --no-build --filter 'FullyQualifiedName~OpenApiInspectionIntegrationTests|FullyQualifiedName~ConfigurationFlowTests'

dotnet test tests/BolaDetector.EndToEndTests -c Release --no-build --filter 'FullyQualifiedName~OpenApiInspectionIsSelected|FullyQualifiedName~OpenApiDiscoveryIsSelected|FullyQualifiedName~OpenApiMappingIsSelected|FullyQualifiedName~Demo_WhenIdentitiesAreNull'

dotnet format BolaDetector.sln --verify-no-changes --no-restore

$app = 'src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll'
dotnet $app --map-openapi configs/openapi-example.json configs/openapi-example-mapping.json
dotnet $app --map-openapi configs/openapi-example.yaml configs/openapi-example-mapping.json
$invalid = Join-Path ([IO.Path]::GetTempPath()) ('mapping-' + [guid]::NewGuid().ToString('N') + '.json')
try {
    [IO.File]::WriteAllText($invalid, '{"version":9}')
    dotnet $app --map-openapi configs/openapi-example.json $invalid
    $LASTEXITCODE
} finally {
    Remove-Item -LiteralPath $invalid
}
```

## Phase 7.4

Phase 7.4 can review the validated Read subset and the explicit identifier bindings. Operation eligibility describes what the current model can express. It does not establish a transport allowlist or authorize executing an operation.
