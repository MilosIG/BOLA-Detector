# Phase 7.4.1 · Authorization policy coverage

The offline coverage command shows which ownership and organization contexts the synthetic model represents and which decisions its policy predicts. Policy coverage analysis does not execute authorization tests or detect vulnerabilities.

## Architecture and validation

The Demo shares local inspection, discovery and loading with the mapping command. Infrastructure's existing loader validates the referenced model and returns an immutable snapshot alongside the mapping configuration. Application's `AnalyzeOpenApiCoverage` invokes `MapOpenApiAuthorization` with that snapshot and evaluates coverage only after a valid mapping. Keeping both steps within one call prevents an independently obtained mapping report from being paired with a different model. The existing mapping API and report shape are preserved.

The coverage composition registers the existing `IAuthorizationOracle` and local input adapters. The Engine oracle delegates to Domain's `AccessRule.Allows`. Domain stays independent of OpenAPI and file formats. Coverage DI has no request executor or credential provider.

## Coverage algorithm

For each Phase 7.3 eligible operation, Application selects configured resources of the resolved rule's type and visits each configured identity for each compatible resource. Each logical case contributes one count to its method-and-template key, ownership context and oracle decision. Owner means the configured resource owner. For non-owners, equal organization IDs produce the same-organization context and unequal IDs produce the cross-organization context. A category describes the relationship. The rule determines the expected decision.

The result contains immutable operation summaries, rule flags, coverage gaps, exclusions and diagnostics. Operation keys sort ordinally, and counts sort by context and then expected decision. A category is globally missing only when no eligible operation represents it. Per-operation gaps show where coverage varies. A valid all-excluded mapping reports `NoEligibleOperations`; invalid or review-required mapping reports `Failed` and no coverage records or inferred gaps. Results are independent across calls.

Work grows with the number of identities times the number of compatible resources per eligible operation. The analysis retains aggregate counters and checks cancellation for each logical case. It inherits the existing local input limits and applies no additional case cap. Specification identity consists of title, API version and OpenAPI version. The report uses original operation templates and omits server metadata, concrete identifiers, actor-resource pairs and credential references.

## CLI and demonstrated results

Run from the solution directory. Exit 0 means `Analyzed` or `NoEligibleOperations`, exit 1 means invalid usage or input requiring correction, and exit 130 means cancellation.

```powershell
$app = 'src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll'
$map = 'configs/openapi-example-mapping.json'
dotnet $app --analyze-openapi-coverage configs/openapi-example.json $map
dotnet $app --analyze-openapi-coverage configs/openapi-example.yaml $map

$invalid = Join-Path ([IO.Path]::GetTempPath()) ('bola-coverage-' + [guid]::NewGuid().ToString('N') + '.json')
try {
    [IO.File]::WriteAllText($invalid, '{"version":999}')
    dotnet $app --analyze-openapi-coverage configs/openapi-example.json $invalid
    $LASTEXITCODE
} finally {
    Remove-Item -LiteralPath $invalid
}
```

The JSON and YAML CLI runs both exited 0 and printed identical reports with `Valid` mapping, `Analyzed` coverage and zero diagnostics. The existing fixture has three identities and one document compatible with the one eligible Read operation. Its attachment is a different resource type. Three identities multiplied by one document and one operation gives three cases. The rule requires ownership and the same organization.

| Context | Logical cases | Expected allowed | Expected denied |
| --- | ---: | ---: | ---: |
| Owner | 1 | 1 | 0 |
| Same-organization non-owner | 1 | 0 | 1 |
| Cross-organization | 1 | 0 | 1 |
| Total | 3 | 1 | 2 |

All three categories were represented. The report retained two explicit exclusions. `HEAD /documents/{documentId}` is outside the current Read model, and `POST /documents/{documentId}/attachments` requires unsupported parent-scoped creation. Mapping version 999 exited 1 with `OM_VERSION`, `Failed` and zero coverage records. The checked-in fixtures required no changes.

## Source inventory

- Added Application workflow and immutable results. [AnalyzeOpenApiCoverage.cs](../src/BolaDetector.Application/UseCases/AnalyzeOpenApiCoverage.cs), [OpenApiCoverageResult.cs](../src/BolaDetector.Application/Models/Detection/OpenApiCoverageResult.cs)
- Updated Infrastructure registration and Demo composition. [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [OpenApiMappingDemo.cs](../src/BolaDetector.Demo/OpenApiMappingDemo.cs)
- Added unit, integration and process coverage to the existing suites. [OpenApiAuthorizationMappingTests.cs](../tests/BolaDetector.UnitTests/OpenApi/OpenApiAuthorizationMappingTests.cs), [OpenApiInspectionIntegrationTests.cs](../tests/BolaDetector.IntegrationTests/Configuration/OpenApiInspectionIntegrationTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs)
- Updated the [README](../README.md).

## Verification

Unit tests exercise all four combinations of the ownership and organization flags, injected oracle decisions, resource-type filtering, multiple operation keys, missing categories, result immutability, repeatability, cancellation and failed or all-excluded mappings. The integration test composes the registered local services, compares both input formats and verifies that request and credential services are absent. The CLI process test checks policy counts, exclusions, report redaction, invalid mappings and invalid models. Its loopback listener observed no connection to the server declared in the specification.

| Suite | Historical Phase 7.3 passes | Phase 7.4.1 passes |
| --- | ---: | ---: |
| Unit, including architecture | 242 | 249 |
| Integration | 47 | 48 |
| End-to-end | 15 | 16 |
| Total | 304 | 313 |

The full suite passed with zero failures and zero skips. The standard Release build exited 1 with zero reported warnings and errors and no actionable diagnostic. The single-node Release build and the final incremental rebuild both passed with zero warnings and errors. Formatting verification exited 0. The earlier whitespace diagnostic was corrected. The initial CLI test also tried to change the model's fixed local origin and was rejected by configuration validation. The final test keeps that origin and monitors the OpenAPI-declared address.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1
dotnet build BolaDetector.sln -c Release -m:1 --no-restore
dotnet test BolaDetector.sln -c Release --no-build -m:1
dotnet format BolaDetector.sln --verify-no-changes --no-restore
```

## Remaining work

Coverage inherits the target-scoped Read semantics from Phase 7.3. Resource-type compatibility denotes membership in the configured model. This analysis does not validate concrete values against operation parameter schemas. The broader Phase 7.4 scenario-generation objective remains separate from this aggregate reporting contract.
