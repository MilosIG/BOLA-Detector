# Phase 8.3 · Deterministic offline evidence reanalysis

Reanalysis applies the existing finding classifier to prepared evidence in a validated artifact. The original verdict remains historical metadata. Offline reanalysis of prepared evidence is not equivalent to independently collecting fresh evidence or reproducing a vulnerability against a running API.

## Architecture and workflow

`ReanalyzeRecordedEvidence` belongs to Application and depends on the existing artifact validator. Both the in-memory artifact and the result from the persistence use case enter the same validation and classification workflow. Successful persistence results supply the immutable artifact directly. Reanalysis validates that object again because the load-result contract can be constructed by callers. The file is read and decoded once. A failed load keeps its diagnostics and produces no classification. Infrastructure registers the use case and retains storage and JSON responsibilities. Engine and the version 1 artifact format are unchanged.

Application projects validated values into `FindingAnalyzer`. Its existing Read path now delegates through a Boolean error-presence overload, which consumes the recorded flag without synthesizing error text. The existing Write and Delete evaluators and reanalysis share the same comparison gate. An issue in scope, ordering, usability or attribution causes that gate to supply the existing `Unavailable` comparison. Classification itself remains in Domain. The original verdict participates only in artifact validation and historical reporting, never in classifier inputs.

## Evidence sufficiency

| Category | Classifier inputs and eligibility |
| --- | --- |
| Read | A known expected decision and both recorded comparison flags are required. Response-error presence is recorded, while status and fingerprint may be null. A legacy artifact missing typed flags is unavailable even if it contains a fingerprint. A recorded false baseline or response error can yield a calculated `LimitedVerification` when the typed inputs are present. |
| Write | A known expected decision is required by the existing classifier. Status may be null. The stored prepared comparison reaches classification only through the shared attribution gate. A restricted window can yield a calculated `LimitedVerification`. An unknown authorization decision leaves reanalysis unavailable. |
| Delete | The existing classifier accepts a nullable expected decision and status. The prepared comparison reaches classification only through the shared attribution gate. Missing authorization or a missing baseline can yield a calculated `LimitedVerification`. A response status or cleanup event alone supplies no verified absence. |

The artifact validator checks supported combinations before reanalysis. Before and after metadata, operation ordering and isolation are retained in the validated source. Reanalysis uses the recorded issue and prepared state comparison rather than reconstructing snapshots, recalculating scope or interpreting lifecycle labels as fresh evidence. An optional sequence is historical context. Its order, dependencies, relationships, observations and cleanup uncertainty remain unchanged.

## Result contract

`Calculated` includes an independently calculated verdict and sets `EvidenceSufficient` to true for invoking the existing classifier. A calculated `LimitedVerification` remains a classification. `Unavailable` preserves validated artifact metadata and leaves `CalculatedVerdict` null. `InvalidInput` carries validation or persistence diagnostics, omits untrusted artifact metadata and leaves the calculated verdict null.

The result carries artifact identity and version, assessment and operation, evidence provenance, original verdict and authorization expectation, execution or scenario scope, recorded sequence and limitations. Replay limitations identify prepared evidence, missing inputs or restricted observation windows. `RE_INPUT_MISSING` identifies a missing input, `RE_INPUT` represents an empty failure envelope, and `RE_RECONSTRUCTION` is a defensive fallback for an unsupported reconstruction. Existing diagnostics such as `RA_VERSION`, `RA_ID`, `RA_EVIDENCE_CATEGORY` and `RA_NOT_FOUND` remain intact.

No result uses timestamps, random identifiers or file paths. The result retains the original immutable sequence reference and the original artifact stays untouched. Determinism applies to equivalent artifacts and the same classifier implementation. This phase produces no aggregate verdict comparison.

## CLI

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-engine-demo
```

The CLI analyzes known synthetic and prepared recorded fixtures, saves and loads one lifecycle artifact in an owned temporary directory, and reports deterministic results and the expected negative cases. Both earlier artifact commands remain available.

The demo exited 0 and returned the following outcomes.

| Fixture | Outcome | Calculated verdict |
| --- | --- | --- |
| Synthetic Read | Calculated | NoViolationObserved |
| Synthetic Write | Calculated | NoViolationObserved |
| Prepared recorded Delete | Calculated | NoViolationObserved |
| Delete with missing baseline | Calculated | LimitedVerification |
| Synthetic confirmed Read | Calculated | ConfirmedViolation |
| Prepared lifecycle Delete | Calculated | NoViolationObserved |
| Legacy Read missing typed flags | Unavailable | null |

The legacy case returned `RE_INPUT_MISSING`. The modified artifact identity returned `InvalidInput` with `RA_ID`. The lifecycle retained three recorded steps, and the loaded artifact produced the same report as the in-memory artifact. Independent reanalysis within the demo produced identical JSON.

## Source inventory

- Application orchestration and contracts. [ReanalyzeRecordedEvidence.cs](../src/BolaDetector.Application/UseCases/ReanalyzeRecordedEvidence.cs), [RecordedEvidenceReanalysis.cs](../src/BolaDetector.Application/Models/Reporting/RecordedEvidenceReanalysis.cs)
- Classifier input handoff shared with existing evaluators. [RecordedObservationValidation.cs](../src/BolaDetector.Application/UseCases/RecordedObservationValidation.cs), [EvaluateRecordedWrite.cs](../src/BolaDetector.Application/UseCases/EvaluateRecordedWrite.cs), [EvaluateRecordedDelete.cs](../src/BolaDetector.Application/UseCases/EvaluateRecordedDelete.cs), [FindingAnalyzer.cs](../src/BolaDetector.Domain/Findings/FindingAnalyzer.cs)
- Composition and demonstrations. [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs), [ReplayEngineDemo.cs](../src/BolaDetector.Demo/ReplayEngineDemo.cs), [ReplayArtifactPersistenceDemo.cs](../src/BolaDetector.Demo/ReplayArtifactPersistenceDemo.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [README](../README.md)
- Tests. [RecordedEvidenceArtifactTests.cs](../tests/BolaDetector.UnitTests/Findings/RecordedEvidenceArtifactTests.cs), [RecordedEvidenceArtifactPersistenceTests.cs](../tests/BolaDetector.IntegrationTests/Configuration/RecordedEvidenceArtifactPersistenceTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs)

## Verification

Unit tests exercise verdict independence, typed Read eligibility, preserved validation diagnostics, cancellation, the shared Write and Delete attribution gate, and nullable authorization inputs. Integration verifies in-memory and loaded outputs, propagates missing-file diagnostics and checks that reanalysis leaves the saved bytes unchanged. The process test verifies stable JSON across independent CLI executions and compares persisted sequence content structurally.

| Suite | Historical Phase 8.2 baseline | Phase 8.3 passes |
| --- | ---: | ---: |
| Unit, including architecture | 266 | 271 |
| Integration | 63 | 64 |
| End-to-end | 20 | 21 |
| Total | 349 | 356 |

The standard Release build exited 1 without an actionable diagnostic. The first single-node build revealed ambiguous collection-expression syntax, which was corrected. The final single-node build had zero warnings and errors. The standard test invocation produced no test output during verification. The first single-node test run exposed a new assertion comparing whitespace at different JSON nesting levels. After changing it to structural comparison, the complete single-node suite passed with zero failures or skips. The CLI demo, formatting verification and diff check passed.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1
dotnet build BolaDetector.sln -c Release -m:1 --no-restore
dotnet test BolaDetector.sln -c Release --no-build
dotnet test BolaDetector.sln -c Release --no-build -m:1
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-engine-demo
dotnet format BolaDetector.sln --verify-no-changes --no-restore
git diff --check
```

## Phase 8.4

Phase 8.4 can consume the original and calculated verdicts alongside their explicit calculation outcome and provenance. It must account for unavailable and invalid inputs when comparing results. Evidence collection, live replay, and sequence minimization remain separate from this contract.
