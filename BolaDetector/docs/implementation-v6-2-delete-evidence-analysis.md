# Phase 6.2 · Delete evidence analysis

The new use case classifies recorded Delete operations against an explicit Delete rule. It consumes already prepared observations or a completed authorized related-resource lifecycle. It requires a verified present baseline and an independent observation after Delete, scoped to the same resource. Read and Write retain their existing verdict rules, and existing lifecycle execution, recovery and cleanup are unchanged.

## Architecture and evidence

Application's `EvaluateRecordedDelete` coordinates analysis. `RecordedObservationValidation` shares scope, ordering, policy applicability, and attribution checks with Write. The existing public `WriteObservationScope` and `WriteEvidenceIssue` names are retained for source and report compatibility. The existing authorization oracle evaluates an applicable Delete rule against the recorded actor and resource. An absent or inapplicable rule leaves the decision unknown. Domain's existing `FindingAnalyzer` classifies normalized Delete evidence. Infrastructure binds the existing oracle in DI. The Demo selects fixtures or a pre-existing authorized in-memory lifecycle.

```mermaid
flowchart LR
    R[Recorded scoped observations] --> V[Application validates scope and ordering]
    L[Authorized lifecycle result] --> E[Select Observe, Delete, VerifyAbsent]
    E --> V
    M[Actor, resource and explicit Delete rule] --> A[Existing authorization oracle]
    V --> C[Verify present baseline, resulting state and attribution]
    C --> F[Existing FindingAnalyzer]
    A --> F
    F --> O[Immutable Delete assessment]
```

The scope contains the execution, logical and actual resource IDs, resource type, owner and organization IDs, and parent for an attachment. A present observation represents independently verified resource metadata. An absence observation carries the requested scope and the authorized observer's attestation. It does not invent ownership or relationship metadata for a missing resource. A supplied attestation must be backed by a trusted collection source.

The lifecycle adapter requires a same-resource Observe immediately before the chosen Delete in resource history, and a VerifyAbsent immediately afterward. It checks the bound identity, owner, organization and parent. An observed absence must carry the registry's `Absent` comparison. CleanupDelete and CleanupVerifyAbsent may settle a lifecycle obligation but cannot establish the recorded operation's result. A parent deletion inside the observation window makes attribution uncertain. Lifecycle reports distinguish authorized in-memory evidence from HTTP evidence and preserve the recorded acknowledgement without inferring an HTTP status.

A 404 alone is insufficient. Access concealment, an incorrect route or ID, and a mismatched observer context can all produce it. The controlled HTTP adapter supplies absence through its existing fixed-route, authorized observer contract. Offline input requires a typed independent absence observation with the same scope and authorized observer, supported by the source's absence semantics. Transport failures, missing observations, and unsupported absence claims cannot confirm deletion.

## Classification

| Baseline, resulting state and attribution | Expected Delete decision | Recorded status | Verdict |
| --- | --- | --- | --- |
| Invalid rule, unverified baseline, missing or unusable result, mismatched scope or order, or uncertain attribution | Any | Any | LimitedVerification |
| Verified present baseline and attributable independent absence | Allowed | Any | NoViolationObserved |
| Verified present baseline and attributable independent absence | Denied | Any, including rejection | ConfirmedViolation |
| Verified present baseline and continued independent presence | Denied | 401, 403 or 404 | NoViolationObserved |
| Verified present baseline and continued independent presence | Denied | 2xx | PotentialViolation |
| Verified present baseline and continued independent presence | Allowed | Any | LimitedVerification |
| Verified present baseline and continued independent presence | Denied | Other or absent | LimitedVerification |

The result preserves the observed resulting state even when attribution is uncertain. An isolated observation window is a caller assertion, not proof of causation. Cleanup, concurrent actors, expiration, stale observations, and cascading deletion may invalidate that assertion. The use case does not implement cascading deletion analysis, HTTP mutation orchestration, or raw response parsing.

## Demonstration

From the solution directory:

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --recorded-delete-analysis
dotnet run --project src/BolaDetector.Demo -c Release -- --recorded-delete-analysis --authorized-lifecycle
```

The first command emits 11 deterministic synthetic examples. The second adds an authorized in-memory attachment assessment from existing lifecycle observations. Integration tests exercise actual TestServer HTTP observations, including the distinction between explicitly observed absence and fallback cleanup.

## Source inventory

| Project | Files and responsibility |
| --- | --- |
| Domain | [RecordedDeleteEvidence.cs](../src/BolaDetector.Domain/Findings/RecordedDeleteEvidence.cs) defines normalized outcomes. [FindingAnalyzer.cs](../src/BolaDetector.Domain/Findings/FindingAnalyzer.cs) adds Delete classification. |
| Application | [RecordedDeleteAssessment.cs](../src/BolaDetector.Application/Models/Detection/RecordedDeleteAssessment.cs) defines immutable contracts. [EvaluateRecordedDelete.cs](../src/BolaDetector.Application/UseCases/EvaluateRecordedDelete.cs) validates and classifies offline and lifecycle input. [RecordedObservationValidation.cs](../src/BolaDetector.Application/UseCases/RecordedObservationValidation.cs) and [EvaluateRecordedWrite.cs](../src/BolaDetector.Application/UseCases/EvaluateRecordedWrite.cs) share validation with Write. |
| Infrastructure | [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs) registers the use case and existing oracle. |
| Demo | [Program.cs](../src/BolaDetector.Demo/Program.cs) dispatches the opt-in command. [RecordedDeleteDemo.cs](../src/BolaDetector.Demo/RecordedDeleteDemo.cs) presents examples and authorized evidence. |
| Tests | [RecordedDeleteAssessmentTests.cs](../tests/BolaDetector.UnitTests/Findings/RecordedDeleteAssessmentTests.cs), [RelatedResourceHttpTests.cs](../tests/BolaDetector.IntegrationTests/Documents/RelatedResourceHttpTests.cs), and [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs) cover policy, reliability, integration, and process behavior. |
| Docs | This report and [README](../README.md) describe usage and limitations. |

## Verification

The owner independently verified 167 Unit, 39 Integration, and 8 End-to-End passes (214 total) after Phase 6.1. The following counts are from the current authorized filters. Cases outside the filters are derived from the historical totals plus the new cases.

| Suite | Historical passes | Selected | Passed | Failed | Skipped | Outside filters | New passes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Unit | 167 | 154 | 154 | 0 | 0 | 33 | 20 |
| Integration | 39 | 33 | 33 | 0 | 0 | 8 | 2 |
| End-to-End | 8 | 8 | 8 | 0 | 0 | 1 | 1 |
| Total | 214 | 195 | 195 | 0 | 0 | 42 | 23 |

The Unit filter included all seven architecture tests and the existing Write evidence tests. Integration covered both concurrent authorized Delete analyses and the exclusion of fallback cleanup as evidence of the selected operation. The process tests verified both Delete demo modes, existing in-memory and HTTP related-resource modes, authorized document CRUD and CLI, authorized Read CLI, and the Write demo. The unfiltered suite and default Read Detection demo were outside this run.

The standard Release build exited 1 both normally and at diagnostic verbosity, without an actionable diagnostic. Port 5081 was available, and the single-node Release fallback exited 0 with zero warnings and errors. Formatting exited 0. Both Delete demos exited 0. The authorized example reported `VerifiedAbsent` and `NoViolationObserved`. The process test verified all eleven synthetic classifications and byte-identical output across two synthetic runs.

Commands from the solution directory:

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1

dotnet test tests/BolaDetector.UnitTests -c Release --no-build --filter 'FullyQualifiedName~DependencyRulesTests|FullyQualifiedName~ConfigurationValidatorTests|FullyQualifiedName~ValidatedDetectionConfigurationTests|FullyQualifiedName~DocumentSequenceTests|FullyQualifiedName~TestDocumentStoreTests|FullyQualifiedName~RelatedResourceSequenceTests|FullyQualifiedName~LocalHttpRelatedResourceSessionsTests|FullyQualifiedName~StateChangeAnalyzerTests|FullyQualifiedName~RecordedEvidencePreparationTests|FullyQualifiedName~RecordedWriteAssessmentTests|FullyQualifiedName~RecordedDeleteAssessmentTests'

dotnet test tests/BolaDetector.IntegrationTests -c Release --no-build --filter 'FullyQualifiedName~ConfigurationFlowTests|FullyQualifiedName~CorrelatedCreate_WhenConcurrentOrRepeated|FullyQualifiedName~DocumentSequencesUseIsolatedResources|FullyQualifiedName~DocumentSequence_WhenCreateResponseIsLost|FullyQualifiedName~OwnerCanCreateReadUpdateAndDeleteDocument|FullyQualifiedName~RelatedResourceHarnessTests|FullyQualifiedName~RelatedResourceHttpTests'

dotnet test tests/BolaDetector.EndToEndTests -c Release --no-build --filter 'FullyQualifiedName~Demo_WhenDocumentSequenceIsSelected|FullyQualifiedName~Documents_WhenOwnerUsesCrud|FullyQualifiedName~Demo_WhenOwnerReadsAuthorizedDocument|FullyQualifiedName~Demo_WhenIdentitiesAreNull|FullyQualifiedName~Demo_WhenRelatedResourceSequenceIsSelected|FullyQualifiedName~Demo_WhenRelatedResourceHttpSequenceIsSelected|FullyQualifiedName~Demo_WhenRecordedWriteAnalysisIsSelected|FullyQualifiedName~Demo_WhenRecordedDeleteAnalysisIsSelected'

dotnet format BolaDetector.sln --verify-no-changes --no-restore

dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --recorded-delete-analysis
dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --recorded-delete-analysis --authorized-lifecycle
```

The single-node command and the listed filters reproduce the completed verification. The remaining independent verification is the owner's full regression run and a successful standard parallel Release build.

## Phase 6.3

Start by connecting persisted evidence to the existing evaluators and defining how the pipeline carries scope, provenance and an unknown attribution decision. Verify this with offline fixtures and authorized lifecycle observations.
