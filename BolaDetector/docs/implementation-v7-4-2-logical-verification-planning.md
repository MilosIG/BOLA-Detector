# Phase 7.4.2 · Logical verification planning

The verification plan describes properties to verify for target-scoped Read policy and the evidence a reviewer would need. Planning is entirely offline.

## Architecture and validation

The Demo shares local inspection, discovery and configuration loading with the mapping and coverage commands. Infrastructure registers the existing local adapters and the Application planner. `AnalyzeOpenApiCoverage` validates mapping and evaluates the policy with the existing oracle and one model snapshot. `PlanOpenApiVerification` consumes that immutable coverage result. It never reloads configuration or evaluates a rule. Failed or review-required upstream inputs retain their diagnostics and provide no cases or inferred gaps. An ambiguous coverage projection with duplicate operation summaries or duplicate context-and-decision rows fails with `OP_COVERAGE` and zero cases.

## Result and traceability

| JSON field | Meaning |
| --- | --- |
| `Specification` | OpenAPI version, API title and API version from coverage |
| `MappingOutcome`, `CoverageOutcome` | Upstream validation and analysis outcomes |
| `Outcome`, `Succeeded` | `Planned`, `NoEligibleOperations`, or `Failed`, with success true for the first two |
| `Cases`, `LogicalVerificationCaseCount` | Aggregate verification records and their count |
| `RepresentedPolicyCaseCount` | Sum of the underlying policy cases represented by the records |
| `ExpectedAllowedRepresentedCaseCount`, `ExpectedDeniedRepresentedCaseCount` | Represented totals by oracle decision |
| `EligibleOperationCount` | Number of confirmed coverage operations |
| `ExcludedOperations`, `ExcludedOperationCount` | Explicitly excluded operation keys and reasons, and their count |
| `RepresentedContexts`, `MissingContexts` | Model-wide category coverage across eligible operations |
| `OperationGaps` | Explicit missing categories for individual eligible operations |
| `Diagnostics` | Structured upstream and planning diagnostics |

Each case carries its stable ID, operation key, rule, resource type, domain action, context, expected decision, represented count, objective and typed evidence requirements. The operation key plus context and expected decision locate the originating aggregate coverage row. One row becomes one case even when the row represents many policy cases. Records use ordinal operation-key order, then context order and allowed before denied within a context.

The `read-v1-` ID uses SHA-256 over the version marker, specification identity, operation key, resource type, action, context name and expected decision. Length-prefixed UTF-8 strings and a Boolean encode field boundaries. Count, fixture format, model identifiers, rule flags and timestamps are outside the key. Rule flag changes that preserve the decision therefore retain the logical case ID. APIs with the same specification metadata and matching operation semantics share that identity scope.

## Verification objectives and evidence

An expected allowance calls for verifying legitimate access consistently with policy. An expected denial calls for assessing whether protected information was withheld. Both objectives carry the following descriptive evidence requirements.

| Requirement | What a reviewer would need |
| --- | --- |
| `ValidOwnerBaseline` | A trustworthy baseline for the resource and its protected information |
| `ReliableResourceIdentity` | Enough evidence to attribute any information to the intended resource |
| `ProtectedInformationAssessment` | Evidence of which protected information was present or absent |
| `ResponseInterpretation` | An interpretable observation in its authorization context |
| `EvidenceCompletenessAndLimitations` | Explicit uncertainty when an observation or comparison is incomplete |

The plan carries requirements only. Policy coverage counts model decisions. Logical planning adds traceability and verification objectives. Executable scenario generation would produce concrete execution inputs. Test execution would collect observations, and vulnerability detection would classify verified evidence from those observations. The existing execution and finding contracts stay separate.

## CLI

Run from the solution directory. Exit 0 means planning completed, including a valid mapping with no eligible operations. Exit 1 means input requires correction. Exit 130 means cancellation.

```powershell
$app = 'src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll'
$map = 'configs/openapi-example-mapping.json'
dotnet $app --plan-openapi-verification configs/openapi-example.json $map
dotnet $app --plan-openapi-verification configs/openapi-example.yaml $map

$invalid = Join-Path ([IO.Path]::GetTempPath()) ('bola-plan-' + [guid]::NewGuid().ToString('N') + '.json')
try {
    [IO.File]::WriteAllText($invalid, '{"version":999}')
    dotnet $app --plan-openapi-verification configs/openapi-example.json $invalid
    $LASTEXITCODE
} finally {
    Remove-Item -LiteralPath $invalid
}
```

## Demonstrated results

Both unchanged specification fixtures exited 0 and produced identical JSON reports, including stable case identifiers. The fixture has three configured identities and one compatible document for the eligible `GET /documents/{documentId}` operation.

| Field | JSON and YAML result |
| --- | --- |
| Mapping, coverage and plan outcomes | Valid, Analyzed, Planned |
| Eligible / excluded operations | 1 / 2 |
| Logical verification records / represented policy cases | 3 / 3 |
| Expected allowed / denied represented cases | 1 / 2 |
| Represented contexts | Owner, same-organization non-owner, cross-organization |
| Missing contexts / diagnostics | 0 / 0 |

The owner case is expected allowed. The same-organization non-owner and cross-organization cases are expected denied. The coverage rule requires both ownership and same-organization membership. The report preserves the exclusions for `HEAD /documents/{documentId}` and `POST /documents/{documentId}/attachments`, including the unsupported parent-scoped Create reason. Mapping version 999 exited 1 with `OM_VERSION`, `Failed` and zero verification cases.

## Source inventory

- Added Application projection and plan model. [PlanOpenApiVerification.cs](../src/BolaDetector.Application/UseCases/PlanOpenApiVerification.cs), [OpenApiVerificationPlan.cs](../src/BolaDetector.Application/Models/Detection/OpenApiVerificationPlan.cs)
- Updated local composition and report selection. [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs), [OpenApiMappingDemo.cs](../src/BolaDetector.Demo/OpenApiMappingDemo.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs)
- Added verification at unit, integration and process levels. [OpenApiVerificationPlanningTests.cs](../tests/BolaDetector.UnitTests/OpenApi/OpenApiVerificationPlanningTests.cs), [OpenApiInspectionIntegrationTests.cs](../tests/BolaDetector.IntegrationTests/Configuration/OpenApiInspectionIntegrationTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs)
- Updated CLI instructions in the [README](../README.md).

## Verification

Unit tests exercise the coverage projection, non-owner allowance, record and represented counts, deterministic identities and ordering, immutability, objectives, evidence requirements, gaps, exclusions, duplicate rejection and failure handling. The integration test composes the registered workflow and compares plans from both local input formats. The process test checks the JSON contract, invalid input, report contents and stable IDs across JSON and YAML. Its loopback listener observed no connection to the server declared in the specification.

| Suite | Historical Phase 7.4.1 passes | Phase 7.4.2 passes |
| --- | ---: | ---: |
| Unit, including architecture | 249 | 252 |
| Integration | 48 | 49 |
| End-to-end | 16 | 17 |
| Total | 313 | 318 |

The full single-node suite passed with zero failures and zero skips. The standard test invocation produced no test output during verification. The standard build exited 1 and reported zero warnings and zero errors. The single-node build passed with zero warnings and errors. Formatting verification passed after correcting whitespace in the unit fixture.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1
dotnet test BolaDetector.sln -c Release --no-build
dotnet test BolaDetector.sln -c Release --no-build -m:1
dotnet format BolaDetector.sln --verify-no-changes --no-restore
```

## Limits and Phase 7.5

This phase inherits Phase 7.3 target-scoped Read eligibility and Phase 7.4.1 synthetic model coverage. The plan has aggregate context granularity and can support Phase 7.5 review of mapping completeness, policy expectations and evidence criteria. OpenAPI-driven executable scenarios, observation collection, finding confirmation, and replay or minimization for those scenarios remain outside this phase.
