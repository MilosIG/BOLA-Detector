# Phase 7.5 · OpenAPI integration and validation

The integrated workflow validates the internal consistency of the supported offline OpenAPI workflow. Its report connects inspection, discovery, explicit mapping, policy coverage and logical verification planning.

## Architecture review and decisions

Phases 7.1 and 7.2 already produced normalized inspection and discovery results. Phase 7.3 resolved explicit rules, Phase 7.4.1 evaluated them and Phase 7.4.2 projected the aggregate results into logical plans. The CLI previously owned model loading and failure translation. Coverage internally performed mapping, which made it impossible for a caller to retain the exact mapping it used without validating again.

Application now owns the fixed stage order, configuration failure translation and cross-stage validation. The coordinator calls inspection and discovery once, and loads one validated model snapshot. Coverage consumes the mapping validated against that snapshot through an internal entry point. Existing typed coverage APIs and CLI output contracts are preserved. The legacy map, coverage and plan commands share Application's mapping-load path and keep their established upstream diagnostic behavior. The integrated command stops dependent stages immediately at the first failed prerequisite.

Infrastructure registers the local adapters and the fixed pipeline. Demo selects commands, serializes results and supplies exit codes. Domain and the existing oracle retain authorization semantics. The coordinator and consistency validator have separate responsibilities. File ports support isolated tests, immutable stage data supports reproducible reporting, and the existing architecture tests verify actual assembly and project references. The fixed pipeline uses no workflow framework or package upgrade. The public stage records remain independently constructible, so tests also check malformed cross-stage combinations directly.

## Integrated result and traceability

`Stages` lists Inspection, Discovery, Mapping, Coverage, Planning and Consistency. Each entry reports `Completed`, `Failed` or `NotExecuted`, with a business outcome only when a stage ran. Discovery's `RequiresReview` is a completed stage with warnings. Mapping's `RequiresReview` ends processing because it cannot supply a validated mapping.

`Specification` identifies the input. `Discovery` holds operation keys plus resource and relationship candidates and counts. `Mapping` holds confirmed operation, resource and relationship mappings and unresolved keys. `Coverage` and `Plan` retain the existing aggregate contracts, including eligible and excluded counts, context gaps, decisions, represented counts, objectives and evidence requirements. `Consistency` supplies parameter contracts and any local consistency errors. `Diagnostics` is the canonical ordered collection with exact duplicates removed. Integrated coverage and plan sections leave their diagnostic arrays empty because their diagnostics appear at the top level. Failure suppresses the integrated plan, including when a consistency error invalidates a plan already built. The report projects discovery and mapping metadata without servers or security endpoints.

The existing case ID is preserved. Join a case to coverage by operation key, context and expected decision. The operation key identifies the discovery operation and mapping with its resource key, type and rule. Counts, objectives and evidence requirements remain in the case itself.

The consistency stage compares specification identity, operation-key multisets, resolved rules, exclusions, context gaps, case decisions and represented counts. It rejects duplicate case IDs and verifies that stage outcomes agree with eligibility. Parameter checks compare effective declarations across inspection, discovery and mapping and confirm that a mapped identifier matches the discovered resource role and parameter metadata. The stage does not repeat parser or mapping validation.

## Parameter contracts and limits

Each mapped operation reports effective names, locations, requiredness, origin, schema type and format when available, parameter reference, and confirmed target or parent identifier declarations. Unbound parameters are marked optional or required outside the logical model. Required body metadata is recorded separately. In the example, the document identifier is inherited as a required UUID parameter. GET's optional query `limit` is the operation-level `int64` override. POST retains the parent identifier and required body despite its exclusion.

Parameter review concerns structural consistency. Values, serialization constraints and complete schema validation remain outside this profile. A valid logical plan provides no request readiness or observed evidence.

## CLI and outcomes

Run from the solution directory. Exit 0 means `Validated` or `Incomplete`, exit 1 means failure, and exit 130 means cancellation. `Incomplete` means the workflow completed with no eligible operations or at least one per-operation context gap. `Validated` means consistency checks passed and all supported categories are represented for each eligible operation. Explicitly excluded operations remain exclusions in either successful outcome.

```powershell
$app = 'src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll'
$map = 'configs/openapi-example-mapping.json'
dotnet $app --validate-openapi-workflow configs/openapi-example.json $map
dotnet $app --validate-openapi-workflow configs/openapi-example.yaml $map

$temporary = Join-Path ([IO.Path]::GetTempPath()) ('bola-workflow-' + [guid]::NewGuid().ToString('N') + '.json')
try {
    [IO.File]::WriteAllText($temporary, '{"openapi":"3.1.0","info":{"title":"Fixture","version":"1"},"paths":{}}')
    dotnet $app --validate-openapi-workflow $temporary $map
    $LASTEXITCODE
    [IO.File]::WriteAllText($temporary, '{"version":999}')
    dotnet $app --validate-openapi-workflow configs/openapi-example.json $temporary
    $LASTEXITCODE
} finally {
    Remove-Item -LiteralPath $temporary
}
```

## Demonstrated results

The unchanged JSON and YAML specifications both exited 0 with identical integrated JSON reports and logical case IDs. OpenAPI 3.0.3 produced three discovered operations, two resource candidates and one relationship. All six stages completed. The only diagnostic was `OD_MISSING_OPERATION_ID` for HEAD, and consistency passed with zero errors.

The workflow reported one eligible Read, two exclusions, three verification records and three represented policy cases. The owner was expected allowed. The same-organization non-owner and cross-organization contexts were expected denied. All three contexts were represented and none was missing. The report retained the reasons for excluding HEAD metadata and parent-scoped POST creation.

The temporary OpenAPI 3.1.0 specification exited 1 with `OA_VERSION` at Inspection. All later stages were `NotExecuted`. Mapping version 999 exited 1 with `OM_VERSION` at Mapping, after successful inspection and discovery. Coverage, Planning and Consistency were `NotExecuted`. Both failures returned a null plan. The temporary input was removed.

## Verification

The unit suite exercises prerequisite short-circuiting, diagnostics, cancellation and cross-stage drift in identity, operation keys, rules, decisions, case counts, identifiers, exclusions, gaps and parameters. Integration tests compare JSON and YAML, check original plan identities and parameter origins, and exercise a valid all-excluded workflow. The process test verifies stage states and failure paths. Its loopback listener observed no connection to the declared server.

| Suite | Verified Phase 7.4.2 baseline | Phase 7.5 passes |
| --- | ---: | ---: |
| Unit, including architecture | 252 | 263 |
| Integration | 49 | 50 |
| End-to-end | 17 | 18 |
| Total | 318 | 331 |

The full single-node test run passed with zero failures or skips. The standard test invocation produced no test output during verification. The standard Release build exited 1 with zero reported warnings and errors and no actionable diagnostic. The first single-node build reported a nullable rule warning, which was corrected. The final single-node Release build exited 0 with zero warnings and errors. Formatting verification and `git diff --check` passed.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1
dotnet build BolaDetector.sln -c Release -m:1 --no-restore
dotnet test BolaDetector.sln -c Release --no-build
dotnet test BolaDetector.sln -c Release --no-build -m:1
dotnet format BolaDetector.sln --verify-no-changes --no-restore
```

## Source inventory

- Application coordinator, consistency validator and report contracts. [ValidateOpenApiWorkflow.cs](../src/BolaDetector.Application/UseCases/ValidateOpenApiWorkflow.cs), [ValidateOpenApiStageConsistency.cs](../src/BolaDetector.Application/UseCases/ValidateOpenApiStageConsistency.cs), [OpenApiWorkflowResult.cs](../src/BolaDetector.Application/Models/Detection/OpenApiWorkflowResult.cs)
- Shared coverage evaluation and registration. [AnalyzeOpenApiCoverage.cs](../src/BolaDetector.Application/UseCases/AnalyzeOpenApiCoverage.cs), [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs)
- CLI composition and documentation. [OpenApiWorkflowDemo.cs](../src/BolaDetector.Demo/OpenApiWorkflowDemo.cs), [OpenApiMappingDemo.cs](../src/BolaDetector.Demo/OpenApiMappingDemo.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [README](../README.md)
- Unit, integration and process verification. [OpenApiWorkflowTests.cs](../tests/BolaDetector.UnitTests/OpenApi/OpenApiWorkflowTests.cs), [OpenApiInspectionIntegrationTests.cs](../tests/BolaDetector.IntegrationTests/Configuration/OpenApiInspectionIntegrationTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs)

## Phase 7 completion

| Capability | Status |
| --- | --- |
| OpenAPI parsing | Implemented for the local 3.0.x JSON/YAML profile |
| Operation and resource discovery | Implemented for normalized candidate metadata |
| Explicit authorization mapping | Implemented for target-scoped Read and explicit exclusions |
| Policy coverage and logical verification planning | Implemented for the validated Read subset |
| Integrated orchestration, traceability and consistency | Implemented for the offline workflow |
| Parameter validation | Partial, covering descriptive structure and metadata |
| OpenAPI 3.1, parent-scoped Create, and unsupported operations | Unsupported |
| OpenAPI-driven executable scenario generation, test execution and vulnerability detection | Deferred |

Phase 8 can consume the integrated report as an offline review artifact. Concrete execution inputs, runtime evidence, and finding confirmation for OpenAPI-derived plans remain broader thesis requirements. The existing separately configured detection workflows are outside this report's validation claim.
