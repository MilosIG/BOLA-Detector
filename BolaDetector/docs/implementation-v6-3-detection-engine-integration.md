# Phase 6.3 · Detection engine integration

This phase combines existing Read results and offline Write and Delete evidence in one immutable report. The opt-in workflow accepts completed inputs, including observations from authorized related-resource lifecycles.

## Architecture

`RunDetection` validates the detection configuration, invokes the scenario generator, and calls the Engine's existing single-GET `IDetectionEngine`. That Engine executes the Read request and obtains a finding from `FindingAnalyzer`. Existing Read outputs already contain a sanitized `ScenarioResult`. The existing JSON report writer serializes `DetectionReport`.

The new coordination belongs in Application because it consumes completed observations and existing use cases. It composes `EvaluateRecordedWrite` and `EvaluateRecordedDelete`, which use the existing oracle, evidence validation, and Domain classifier. It accepts the existing Read result directly and preserves its original verdict, explanation, and evidence summary. Reading and writing JSON for the new demo belong to the presentation boundary. Demo writes the unified report to standard output. The original Read writer, fingerprint, configuration, default execution, and Write and Delete CLI modes retain their contracts.

```mermaid
flowchart LR
    R[Completed ScenarioResult] --> U[Application unified analysis]
    W[Recorded Write or authorized observations] --> U
    D[Recorded Delete or authorized observations] --> U
    U --> EW[Existing Write evaluator]
    U --> ED[Existing Delete evaluator]
    EW --> OF[Existing oracle and FindingAnalyzer]
    ED --> OF
    U --> P[Immutable unified report]
    P --> J[Demo JSON stdout]
```

## Input mapping

| Input | Evidence processing | Provenance in unified report |
| --- | --- | --- |
| Read result | Preserve `ScenarioResult` and its finding. Include scenario and execution IDs when supplied. | ReadExecution, Recorded, or Synthetic |
| Recorded Write | Use `EvaluateRecordedWrite.FromSnapshots`. Preserve the protected field, before and after availability, evidence and attribution issue, and finding. | Recorded or Synthetic |
| Recorded Delete | Use `EvaluateRecordedDelete.FromObservations`. Preserve verified baseline, resulting state, issue and finding. | Recorded or Synthetic |
| Authorized lifecycle Write | Use `EvaluateRecordedWrite.FromLifecycle` with the selected Update order and intended value. | AuthorizedInMemoryLifecycle or AuthorizedHttpLifecycle |
| Authorized lifecycle Delete | Use `EvaluateRecordedDelete.FromLifecycle` with the selected Delete order. | AuthorizedInMemoryLifecycle or AuthorizedHttpLifecycle |

Each report row contains one typed branch and a common operation, source, and finding. Write and Delete retain their original resource scope, actor, authorization decision, resource IDs and lifecycle outcome when available. The public Read contract still carries its actor label. New Read metadata is optional and is never inferred. Raw snapshots, protected values and identity credentials are excluded. The existing lifecycle owns resource binding, operation order, correlation and cleanup. The unified row reports an unresolved cleanup obligation separately. The Delete evaluator still excludes fallback cleanup as operation evidence.

Read provenance and the lifecycle transport origin are supplied by the collector. They cannot be authenticated from the completed results alone. The CLI supplies Synthetic or AuthorizedInMemoryLifecycle. The TestServer integration uses actual HTTP observations and supplies AuthorizedHttpLifecycle. Validation of resource scope, authorization, observation order and isolation stays with the corresponding evaluator.

## Reporting and errors

The caller provides the report ID and per-row IDs. Assessment rows preserve input order. Counts group by operation, evidence source and verdict in stable enum order. Synthetic and recorded findings stay visible as assessments. There is no aggregate advertised as discoveries in a live API.

Empty batches, missing or duplicate row IDs, unsupported input records, missing required operation context, incompatible Read method or provenance, and unsupported lifecycle origins fail explicitly. Missing or unavailable mutation observations are passed to the existing evaluators, which return LimitedVerification when appropriate. Scope or attribution issues are retained alongside the finding.

## Demonstrations

From the solution directory:

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --unified-detection-analysis
dotnet run --project src/BolaDetector.Demo -c Release -- --unified-detection-analysis --authorized-lifecycle
```

The first command emits eight deterministic synthetic assessments covering all three operations. The second adds Write and Delete assessments from the existing authorized in-memory document and attachment sequence. HTTP provenance is exercised through TestServer integration.

## Source inventory

| Change | Files |
| --- | --- |
| Added unified request, assessment, report, and use case | [UnifiedDetectionReport.cs](../src/BolaDetector.Application/Models/Reporting/UnifiedDetectionReport.cs), [RunUnifiedDetectionAnalysis.cs](../src/BolaDetector.Application/UseCases/RunUnifiedDetectionAnalysis.cs) |
| Added opt-in composition and presentation | [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [UnifiedDetectionDemo.cs](../src/BolaDetector.Demo/UnifiedDetectionDemo.cs) |
| Added Unit, Integration, and process coverage | [UnifiedDetectionAnalysisTests.cs](../tests/BolaDetector.UnitTests/Findings/UnifiedDetectionAnalysisTests.cs), [RelatedResourceHttpTests.cs](../tests/BolaDetector.IntegrationTests/Documents/RelatedResourceHttpTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs) |
| Updated documentation | This report and [README](../README.md) |

## Verification

The owner-verified Phase 6.2 baseline was 187 Unit, 41 Integration, and nine End-to-End passes (237 total). The current run used the authorization-neutral filters below.

| Suite | Historical passes | Selected and passed | Failed | Skipped | New passes | Outside filter |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Unit | 187 | 161 | 0 | 0 | 7 | 33 |
| Integration | 41 | 34 | 0 | 0 | 1 | 8 |
| End-to-End | 9 | 9 | 0 | 0 | 1 | 1 |
| Total | 237 | 204 | 0 | 0 | 9 | 42 |

All seven architecture tests passed in the Unit selection. The HTTP integration resolved the coordinator through DI and verified HTTP Write provenance, resource scope, and exclusion of fallback cleanup from Delete evidence. The process test verified both new modes, deterministic synthetic output and matching counts. Existing authorized document and related-resource lifecycle tests, authorized Read, and the standalone Write and Delete mode tests passed.

The standard Release build exited 1 without an actionable diagnostic, including on the diagnostic retry. The single-node Release build exited 0 with zero warnings and errors. Formatting verification exited 0. Both demonstration modes exited 0. The eight synthetic results comprised three NoViolationObserved, two ConfirmedViolation, one PotentialViolation and two LimitedVerification. The lifecycle mode added two authorized in-memory NoViolationObserved assessments. The default Read Detection demo and unfiltered regression suite were outside this run.

Commands from the solution directory:

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -v:diag
dotnet build BolaDetector.sln -c Release -m:1

dotnet test tests/BolaDetector.UnitTests -c Release --no-build --filter 'FullyQualifiedName~DependencyRulesTests|FullyQualifiedName~ConfigurationValidatorTests|FullyQualifiedName~ValidatedDetectionConfigurationTests|FullyQualifiedName~DocumentSequenceTests|FullyQualifiedName~TestDocumentStoreTests|FullyQualifiedName~RelatedResourceSequenceTests|FullyQualifiedName~LocalHttpRelatedResourceSessionsTests|FullyQualifiedName~StateChangeAnalyzerTests|FullyQualifiedName~RecordedEvidencePreparationTests|FullyQualifiedName~RecordedWriteAssessmentTests|FullyQualifiedName~RecordedDeleteAssessmentTests|FullyQualifiedName~UnifiedDetectionAnalysisTests'

dotnet test tests/BolaDetector.IntegrationTests -c Release --no-build --filter 'FullyQualifiedName~ConfigurationFlowTests|FullyQualifiedName~CorrelatedCreate_WhenConcurrentOrRepeated|FullyQualifiedName~DocumentSequencesUseIsolatedResources|FullyQualifiedName~DocumentSequence_WhenCreateResponseIsLost|FullyQualifiedName~OwnerCanCreateReadUpdateAndDeleteDocument|FullyQualifiedName~RelatedResourceHarnessTests|FullyQualifiedName~RelatedResourceHttpTests'

dotnet test tests/BolaDetector.EndToEndTests -c Release --no-build --filter 'FullyQualifiedName~LocalRegressionTests&FullyQualifiedName!~Demo_WhenUsingDefaultReadConfiguration'

dotnet format BolaDetector.sln --verify-no-changes --no-restore

dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --unified-detection-analysis
dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --unified-detection-analysis --authorized-lifecycle
```

## Phase 6.4

For Phase 6.4, validate the workflow against an independently labeled corpus of synthetic recordings and authorized lifecycle observations. Measure coverage of provenance, incomplete observations, attribution limits and aggregation correctness.
