# Phase 6.1 · Write evidence analysis

This phase evaluates an operation from recorded snapshots or the observations of an authorized related-resource lifecycle. It uses the configured authorization rule to establish the expected decision and independently evaluates the observed state. The existing Read detector, legacy recorded Write entry point, and lifecycle execution policies retain their behavior.

## Evidence and authorization flow

`EvaluateRecordedWrite` accepts the recorded actor, an explicit `AccessRule` for `write`, and a resource model. The existing `IAuthorizationOracle` evaluates the rule. An inapplicable rule leaves the authorization decision unknown. The policy decision uses the model alone.

The external snapshot path checks the execution ID, logical and actual resource IDs, type, owner and organization IDs, and parent reference. Both observations must bracket the operation in the supplied ordering. The existing `JsonRecordedWriteEvidencePreparer` then compares a single protected field to the intended JSON value. The preparer distinguishes missing properties from explicit null, and compares semantic values, including their types. Raw content and intended values are omitted from the result.

The lifecycle path accepts one immutable `RelatedResourceResult` and the selected resource and update order. It reads the immediately preceding and following events for that logical resource. Both must be Observe events with snapshots in the same execution. The application verifies the bound typed identity, observed owner and organization, declared parent binding and observed parent, and expected update value. It compares the lifecycle's typed integer values directly. Acknowledgement is preserved as a lifecycle outcome. The analysis uses no inferred HTTP status for this source. Cleanup observations are ineligible for the comparison.

```mermaid
flowchart LR
    S[Previously collected snapshots] --> C[Application checks scope and order]
    C --> P[Existing Infrastructure JSON preparer]
    L[Authorized related-resource result] --> W[Application selects observations around Update]
    W --> T[Compare typed observed state]
    A[Actor, resource and Write rule] --> O[Existing authorization oracle]
    P --> G[Application checks evidence and attribution]
    T --> G
    G --> F[Existing Domain FindingAnalyzer]
    O --> F
    F --> R[Immutable assessment and reason]
```

## Decision table

Rows are applied from top to bottom. The existing enum calls the limited-evidence verdict `LimitedVerification`.

| Evidence and context | Expected Write authorization | Recorded status | Verdict |
| --- | --- | --- | --- |
| Missing, invalid, mismatched, out of order, or attribution uncertain | Any | Any | LimitedVerification |
| Intended value newly observed | Allowed | Any | NoViolationObserved |
| Intended value newly observed | Denied | Any, including a rejection | ConfirmedViolation |
| Reliable state without verified intended change | Allowed | Any | LimitedVerification |
| Entire prepared snapshot semantically unchanged | Denied | 401, 403 or 404 | NoViolationObserved |
| Reliable state without verified intended change | Denied | 2xx | PotentialViolation |
| Other evidence without verified intended change | Denied | Any other or missing status | LimitedVerification |

An intended value already present establishes no new intended change. A different observed change does not confirm the intended modification. A successful acknowledgement alone supplies no evidence of mutation. These rules reuse the existing `FindingAnalyzer` classification without changing prior Write or Read behavior.

## Attribution and limitations

The caller must establish that the observation window is isolated from other writers. When isolation is uncertain, the assessment can report the measured state change, but the finding remains limited. Ordering comes from the recording or lifecycle history and cannot establish freshness on its own. For raw snapshots, the caller must supply trustworthy provenance metadata. The JSON preparer compares one selected protected field to its intended value. A simultaneous unrelated change cannot provide independent causal attribution. The typed lifecycle path analyses an authorized execution using an explicit mapping from its synthetic owner labels to model IDs and supports its integer state field. It does not correlate mutations across executions or implement additional mutation transport.

The assessment exposes the evidence source, resource context, actor ID, protected field name, operation order, expected authorization, recorded status or lifecycle outcome, candidate observation availability, state evidence, and evidence issue. Candidate availability indicates a supplied readable snapshot or present typed observation. Reliability is established through the accompanying evidence and issue fields. Evidence from synthetic fixtures is tagged `Synthetic`.

## Demonstration

From the solution directory:

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --recorded-write-analysis
dotnet run --project src/BolaDetector.Demo -c Release -- --recorded-write-analysis --authorized-lifecycle
```

The first command emits deterministic synthetic fixtures. The second also collects actual observations through the existing authorized in-memory sequence and tags the additional assessment `AuthorizedLifecycle`. TestServer integration exercises the same application path from real ASP.NET HTTP request/response processing. Fixture findings describe the supplied example evidence.

## Source inventory

- Added assessment and use case. [RecordedWriteAssessment.cs](../src/BolaDetector.Application/Models/Detection/RecordedWriteAssessment.cs), [EvaluateRecordedWrite.cs](../src/BolaDetector.Application/UseCases/EvaluateRecordedWrite.cs)
- Updated DI composition and CLI dispatch, and extracted the existing sequence definition for reuse. [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [RelatedResourceDemo.cs](../src/BolaDetector.Demo/RelatedResourceDemo.cs)
- Added demonstration and updated documentation. [RecordedWriteDemo.cs](../src/BolaDetector.Demo/RecordedWriteDemo.cs), [README](../README.md), [domain glossary](domain-glossary.md)
- Added scoped evidence and policy tests and extended lifecycle HTTP integration and process coverage. [RecordedWriteAssessmentTests.cs](../tests/BolaDetector.UnitTests/Findings/RecordedWriteAssessmentTests.cs), [RelatedResourceHttpTests.cs](../tests/BolaDetector.IntegrationTests/Documents/RelatedResourceHttpTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs)

## Verification

The project owner's historical Phase 5.4 baseline was 145 Unit, 37 Integration, and 7 End-to-End passes (189 total). It also recorded seven architecture passes, a clean Release build, successful formatting, and eight default Read scenarios with six NoViolationObserved and two ConfirmedViolation. Those owner-verified totals are separate from the current filtered runs.

| Suite | Historical passed | Current selected | Passed | Failed | Skipped | Outside filter | New |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Unit | 145 | 134 | 134 | 0 | 0 | 33 | 22 |
| Integration | 37 | 31 | 31 | 0 | 0 | 8 | 2 |
| End-to-End | 7 | 7 | 4 | 3 | 0 | 1 | 1 |
| Total | 189 | 172 | 169 | 3 | 0 | 42 | 25 |

All 25 new cases passed. The Unit tests cover explicit model evaluation, state differences, missing or inconsistent observations, and attribution uncertainty. The Integration tests use authorized observations from TestServer, including a controlled handler that acknowledges an update while leaving the actual state unchanged. Both cases verify independent HTTP absence after cleanup. The new process test checks deterministic fixture JSON, the lifecycle evidence label, and a clean working directory.

The End-to-End command exited 1. The existing document, related-resource HTTP and authorized Read process tests each stopped before CLI launch because another workspace API process owned port 5081. The new Write analysis CLI, in-memory related-resource CLI, authorized CRUD and invalid-configuration CLI tests passed. The default Read Detection demo and unfiltered security regression were outside this run.

The standard build `dotnet build BolaDetector.sln -c Release` exited 1 without an actionable diagnostic, including the verbose retry. `dotnet build BolaDetector.sln -c Release -m:1` then exposed the file lock on `BolaTestApi.exe` through MSB3027 and MSB3021 (10 copy warnings, 2 errors). The isolated Release command below exited 0 with zero warnings and errors. Formatting verification exited 0. The seven architecture tests passed again in a separate run and are already included in the Unit count.

Commands run from the solution directory:

```powershell
dotnet build BolaDetector.sln -c Release -m:1 --no-restore -p:BaseOutputPath=bin/Phase61/

dotnet test tests/BolaDetector.UnitTests -c Release --no-build -p:BaseOutputPath=bin/Phase61/ --filter 'FullyQualifiedName~DependencyRulesTests|FullyQualifiedName~ConfigurationValidatorTests|FullyQualifiedName~ValidatedDetectionConfigurationTests|FullyQualifiedName~DocumentSequenceTests|FullyQualifiedName~TestDocumentStoreTests|FullyQualifiedName~RelatedResourceSequenceTests|FullyQualifiedName~LocalHttpRelatedResourceSessionsTests|FullyQualifiedName~StateChangeAnalyzerTests|FullyQualifiedName~RecordedEvidencePreparationTests|FullyQualifiedName~RecordedWriteAssessmentTests'

dotnet test tests/BolaDetector.IntegrationTests -c Release --no-build -p:BaseOutputPath=bin/Phase61/ --filter 'FullyQualifiedName~ConfigurationFlowTests|FullyQualifiedName~CorrelatedCreate_WhenConcurrentOrRepeated|FullyQualifiedName~DocumentSequencesUseIsolatedResources|FullyQualifiedName~DocumentSequence_WhenCreateResponseIsLost|FullyQualifiedName~OwnerCanCreateReadUpdateAndDeleteDocument|FullyQualifiedName~RelatedResourceHarnessTests|FullyQualifiedName~RelatedResourceHttpTests'

dotnet test tests/BolaDetector.EndToEndTests -c Release --no-build -p:BaseOutputPath=bin/Phase61/ --filter 'FullyQualifiedName~Demo_WhenDocumentSequenceIsSelected|FullyQualifiedName~Documents_WhenOwnerUsesCrud|FullyQualifiedName~Demo_WhenOwnerReadsAuthorizedDocument|FullyQualifiedName~Demo_WhenIdentitiesAreNull|FullyQualifiedName~Demo_WhenRelatedResourceSequenceIsSelected|FullyQualifiedName~Demo_WhenRelatedResourceHttpSequenceIsSelected|FullyQualifiedName~Demo_WhenRecordedWriteAnalysisIsSelected'

dotnet test tests/BolaDetector.UnitTests -c Release --no-build -p:BaseOutputPath=bin/Phase61/ --filter 'FullyQualifiedName~InnerAssemblies_CompiledReferences|FullyQualifiedName~ProductionProjectReferencesPointTowardTheCore'

dotnet format BolaDetector.sln --verify-no-changes --no-restore

dotnet src/BolaDetector.Demo/bin/Phase61/Release/net8.0/BolaDetector.Demo.dll --recorded-write-analysis
dotnet src/BolaDetector.Demo/bin/Phase61/Release/net8.0/BolaDetector.Demo.dll --recorded-write-analysis --authorized-lifecycle
```

Both Write demo commands exited 0. The six fixture verdicts were NoViolationObserved, ConfirmedViolation, LimitedVerification, LimitedVerification, NoViolationObserved and PotentialViolation in output order. The extra authorized lifecycle assessment reported IntendedChange and NoViolationObserved.

The two authorized HTTP lifecycle CLI modes also exited 0 in a separate manual check against the already-running workspace fixture after its executable path was verified. The document mode had eight successful steps. The related-resource mode verified its attachment relationship and modification. Both modes reported completed cleanup, and separate owner GETs returned 404 for the three created resources. The existing API process was left running.

```powershell
$env:ALICE_TEST_USER = 'alice'
dotnet src/BolaDetector.Demo/bin/Phase61/Release/net8.0/BolaDetector.Demo.dll --document-sequence
dotnet src/BolaDetector.Demo/bin/Phase61/Release/net8.0/BolaDetector.Demo.dll --related-resource-http-sequence
```

The isolated End-to-End tests can be rerun with the exact command above once port 5081 is available for their own child API. The ordinary Release build can be retried once the existing API releases its output files.

## Phase 6.2

Extend offline evidence interpretation to Delete by requiring an independently observed present baseline and a scope-matched absence observation. Preserve explicit authorization, operation ordering, isolation requirements, and uncertainty for unavailable state.
