# Phase 6.4 · Validation and evaluation

The evaluation measures how the existing evidence classifiers and unified reporting behave against a versioned, developer-labeled corpus. It adds no transport, authorization rule, finding rule, or resource registry.

## Architecture and ground truth

The versioned corpus is defined in the Demo project. Application validates the dataset, runs each planned item through `RunUnifiedDetectionAnalysis`, and compares it against its frozen expected label. A prepared synthetic Read input calls the existing `FindingAnalyzer.AnalyzeRead` before the unified mapping. The single preclassified Read case only measures result mapping. Neither path evaluates the HTTP response parser, evidence fingerprints, or live Read detection. Write and Delete use their existing recorded and lifecycle evaluator paths. Application metrics consume verdict pairs and independent binary labels. Infrastructure registers the use case, and the Demo serializes the immutable report.

Each case explicitly records an expected verdict, an expected authorization outcome where known, an underlying violation label where independently established in the fixture, a flag for evidence sufficient for a definitive verdict, and a rationale. The fixture author assigned these from the documented decision rules and the known scenario state before invoking the evaluators. The labels for known but unattributable changes intentionally differ from the evidence verdict. Developer-labeled fixtures are internal ground truth, with no independent external validation.

```mermaid
flowchart LR
    D[Versioned dataset and fixed labels] --> V[Application validates definitions]
    V --> U[Unified detection analysis per planned case]
    V --> R[Prepared Read flags to existing FindingAnalyzer]
    R --> U
    L[Optional authorized lifecycle collector] --> V
    U --> C[Compare verdict and authorization against labels]
    C --> M[Pure metrics and immutable report]
    M --> J[Demo JSON stdout]
```

## Corpus and provenance

`bola-evidence` version 1 has 35 offline cases, three optional in-memory lifecycle cases, and two optional HTTP lifecycle cases. The offline cases comprise seven Read, 14 Write, and 14 Delete cases. The in-memory cases include a cleanup-only case, which expects LimitedVerification because cleanup cannot prove an authored Delete. The HTTP cases use the existing authorized fixed-loopback sequence. The nested Write assessment keeps the general `AuthorizedLifecycle` source label. The outer unified row and metric groups distinguish whether that source was in-memory or HTTP. That distinction already existed in Phase 6.3 and is preserved for compatibility.

Cases retain dataset order. The grouping keys use ordinal sorting. The same offline dataset produces byte-identical output. Runtime IDs from lifecycle executions can differ. Failed or unavailable lifecycle observations remain planned and unclassified. There is no replacement with offline evidence. The evaluator also records an explicit failure when a returned assessment is missing, duplicated, or incompatible with its planned case. A structurally invalid dataset is rejected before any case is evaluated.

## Metrics

- Exact accuracy is correct verdicts divided by classified cases. Completion is classified divided by planned. Overall success divides correct verdicts by planned so dropped cases lower this figure. Authorization mismatches are also reported and make the overall report unsuccessful.
- Confusion cells use expected verdicts as rows and actual verdicts as columns. Each classified case contributes one cell. Failures are outside the matrix and are counted in the planned denominator.
- Per-class precision is TP/(TP+FP), recall is TP/(TP+FN), and F1 is computed as 2TP/(2TP+FP+FN), equivalent to the harmonic mean wherever both rates are defined. Zero denominators produce null. F1 is zero when only expected or predicted support exists. Macro averages omit undefined values independently per metric.
- Verification coverage is ConfirmedViolation plus NoViolationObserved divided by classified cases. PotentialViolation and LimitedVerification are inconclusive. NoViolationObserved applies only to the evaluated evidence.
- The separate binary view uses explicitly known underlying labels. ConfirmedViolation is a positive decision and NoViolationObserved is a negative decision. PotentialViolation and LimitedVerification abstain. Failed cases are unclassified. Unknown ground truth is excluded and counted separately. Decisive coverage uses all known labels, and confirmed recall over all known positive cases includes abstentions and failures in its denominator. This is fixture-level decision analysis, with no empirical estimate of live discovery.
- Evaluation totals are grouped by operation, evidence source, category, expected verdict, and actual verdict. Unified counts also preserve the operation/source/verdict combination.

## Usage and exits

From the solution directory:

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --evaluate-detection
dotnet run --project src/BolaDetector.Demo -c Release -- --evaluate-detection --authorized-lifecycle
dotnet run --project src/BolaDetector.Demo -c Release -- --evaluate-detection --authorized-http-lifecycle
```

Start the controlled BolaTestApi on `http://127.0.0.1:5081` before the third command. That command includes the in-memory cases as an additional, separately reported group. The CLI exits 0 when all planned cases classify and match, 1 on invalid input, a mismatch, or a failed case, and 130 on caller cancellation. When the HTTP fixture is unavailable, the report retains both HTTP cases with an explicit failure.

## Threats to validity and remaining work

The dataset is small and intentionally selected, so coverage and results depend on fixture design and author judgment. The Read inputs use prepared flags or an existing result instead of replaying raw responses. The local lifecycle cases establish behavior for authorized changes in a controlled test fixture. This phase measures classification of synthetic evidence, correctness of authorized observations, and preservation of those results in reporting. Statistical generalizability and live discovery effectiveness are outside this evaluation. Future thesis work should use independently reviewed labels and a larger representative corpus, and evaluate schema-driven input mapping separately from classification.

## Source inventory

- Application evaluation contracts, pure metrics and orchestration. [EvaluationDataset.cs](../src/BolaDetector.Application/Evaluation/EvaluationDataset.cs), [EvaluationMetrics.cs](../src/BolaDetector.Application/Evaluation/EvaluationMetrics.cs), [RunDetectionEvaluation.cs](../src/BolaDetector.Application/Evaluation/RunDetectionEvaluation.cs)
- CLI, corpus, and DI composition. [DetectionEvaluationDataset.cs](../src/BolaDetector.Demo/DetectionEvaluationDataset.cs), [DetectionEvaluationDemo.cs](../src/BolaDetector.Demo/DetectionEvaluationDemo.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs)
- Unit, Integration, and process tests. [DetectionEvaluationTests.cs](../tests/BolaDetector.UnitTests/Findings/DetectionEvaluationTests.cs), [RelatedResourceHttpTests.cs](../tests/BolaDetector.IntegrationTests/Documents/RelatedResourceHttpTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs)
- Documentation. [README](../README.md) and this report.

## Observed results

| CLI run | Correct / planned | Exact accuracy | Completion | Overall success | Definitive / classified | Inconclusive / classified | Exit |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Offline | 35/35 | 100% | 100% | 100% | 12/35 (34.29%) | 23/35 (65.71%) | 0 |
| In-memory included | 38/38 | 100% | 100% | 100% | 14/38 (36.84%) | 24/38 (63.16%) | 0 |
| HTTP requested, API unavailable | 38/40 | 100% | 95% | 95% | 14/38 (36.84%) | 24/38 (63.16%) | 1 |
| HTTP and in-memory included | 40/40 | 100% | 100% | 100% | 16/40 (40.00%) | 24/40 (60.00%) | 0 |

All successful runs had zero classification and authorization mismatches. With the API unavailable, `http-write` and `http-delete` remained planned and unclassified with `LifecycleUnavailable`. The existing API port was available for a separately launched owned test process, which terminated after the successful HTTP verification.

### Confusion matrix and per-class metrics

The full 40-case run produced the following matrix. Rows are expected and columns are actual.

| Expected / actual | ConfirmedViolation | PotentialViolation | NoViolationObserved | LimitedVerification |
| --- | ---: | ---: | ---: | ---: |
| ConfirmedViolation | 5 | 0 | 0 | 0 |
| PotentialViolation | 0 | 4 | 0 | 0 |
| NoViolationObserved | 0 | 0 | 11 | 0 |
| LimitedVerification | 0 | 0 | 0 | 20 |

| Verdict | Classified support | Precision | Recall | F1 |
| --- | ---: | ---: | ---: | ---: |
| NoViolationObserved | 11 | 1 | 1 | 1 |
| PotentialViolation | 4 | 1 | 1 | 1 |
| ConfirmedViolation | 5 | 1 | 1 | 1 |
| LimitedVerification | 20 | 1 | 1 | 1 |

Macro precision, recall and F1 were all 1.00 in each run. The unavailable-HTTP run retained the same conditional scores as the in-memory run while lowering completion and overall success. Unit tests assert off-diagonal counts and non-perfect metrics (for example, exact accuracy 4/7 and macro F1 77/120 on a deliberately imperfect dataset).

The full run had 24 eligible binary labels and 16 unknown labels. Its decisive decisions were five true positives, ten true negatives, zero false positives and zero false negatives. Nine eligible cases abstained, so decisive coverage was 15/24 (62.5%). Confirmed precision and decisive recall were both 100%, while recall across all known positives was 5/7 (71.43%). Those denominators capture different questions about the labeled fixture.

### Full run by operation and source

| Dimension | Group | Correct / planned | Definitive / classified |
| --- | --- | ---: | ---: |
| operation | Delete | 17/17 | 6/17 |
| operation | Read | 7/7 | 4/7 |
| operation | Write | 16/16 | 6/16 |
| source | AuthorizedHttpLifecycle | 2/2 | 2/2 |
| source | AuthorizedInMemoryLifecycle | 3/3 | 2/3 |
| source | Recorded | 1/1 | 1/1 |
| source | Synthetic | 34/34 | 11/34 |

### Case inventory

The corpus and each serialized row carry their ground truth rationale. This table shows the expected and actual verdict from the successful 40-case run.

| Case | Expected | Actual |
| --- | --- | --- |
| r-owner | NoViolationObserved | NoViolationObserved |
| r-disclosed | ConfirmedViolation | ConfirmedViolation |
| r-rejected | NoViolationObserved | NoViolationObserved |
| r-ambiguous | PotentialViolation | PotentialViolation |
| r-baseline | LimitedVerification | LimitedVerification |
| r-owner-mismatch | LimitedVerification | LimitedVerification |
| r-mapping | NoViolationObserved | NoViolationObserved |
| w-owner | NoViolationObserved | NoViolationObserved |
| w-denied | ConfirmedViolation | ConfirmedViolation |
| w-rejected-change | ConfirmedViolation | ConfirmedViolation |
| w-success-unchanged | PotentialViolation | PotentialViolation |
| w-rejected-unchanged | NoViolationObserved | NoViolationObserved |
| w-no-before | LimitedVerification | LimitedVerification |
| w-no-after | LimitedVerification | LimitedVerification |
| w-resource | LimitedVerification | LimitedVerification |
| w-execution | LimitedVerification | LimitedVerification |
| w-unattributed | LimitedVerification | LimitedVerification |
| w-unrelated | LimitedVerification | LimitedVerification |
| w-preexisting | PotentialViolation | PotentialViolation |
| w-order | LimitedVerification | LimitedVerification |
| w-malformed | LimitedVerification | LimitedVerification |
| d-owner | NoViolationObserved | NoViolationObserved |
| d-denied | ConfirmedViolation | ConfirmedViolation |
| d-rejected-absence | ConfirmedViolation | ConfirmedViolation |
| d-success-present | PotentialViolation | PotentialViolation |
| d-rejection-present | NoViolationObserved | NoViolationObserved |
| d-no-baseline | LimitedVerification | LimitedVerification |
| d-no-result | LimitedVerification | LimitedVerification |
| d-preexisting-absence | LimitedVerification | LimitedVerification |
| d-parent | LimitedVerification | LimitedVerification |
| d-unattributed | LimitedVerification | LimitedVerification |
| d-unavailable | LimitedVerification | LimitedVerification |
| d-unverified | LimitedVerification | LimitedVerification |
| d-order | LimitedVerification | LimitedVerification |
| d-rule | LimitedVerification | LimitedVerification |
| memory-write | NoViolationObserved | NoViolationObserved |
| memory-delete | NoViolationObserved | NoViolationObserved |
| memory-fallback | LimitedVerification | LimitedVerification |
| http-write | NoViolationObserved | NoViolationObserved |
| http-delete | NoViolationObserved | NoViolationObserved |

## Build and automated verification

The owner's historical baseline was 194 Unit, 42 Integration and ten End-to-End passes (246 total). The filters below selected 216 tests, including 12 new tests and all seven architecture tests.

| Suite | Historical passes | Selected and passed | Failed | Skipped | New passes | Outside filter |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Unit | 194 | 170 | 0 | 0 | 9 | 33 |
| Integration | 42 | 35 | 0 | 0 | 1 | 8 |
| End-to-End | 10 | 11 | 0 | 0 | 2 | 1 |
| Total | 246 | 216 | 0 | 0 | 12 | 42 |

Standard Release exited 1 without an actionable diagnostic, including at diagnostic verbosity. The single-node Release build passed with zero warnings and errors. Formatting exited 0. Process tests confirmed byte-identical offline output, counts, matrix totals, invalid-option exit 1, and separate in-memory and HTTP provenance. They also independently verified attachment absence after HTTP evaluation. The default Read Detection demonstration and unfiltered regression suite were outside this run.

Commands used from the solution directory:

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -v:diag
dotnet build BolaDetector.sln -c Release -m:1

dotnet test tests/BolaDetector.UnitTests -c Release --no-build --filter 'FullyQualifiedName~DependencyRulesTests|FullyQualifiedName~ConfigurationValidatorTests|FullyQualifiedName~ValidatedDetectionConfigurationTests|FullyQualifiedName~DocumentSequenceTests|FullyQualifiedName~TestDocumentStoreTests|FullyQualifiedName~RelatedResourceSequenceTests|FullyQualifiedName~LocalHttpRelatedResourceSessionsTests|FullyQualifiedName~StateChangeAnalyzerTests|FullyQualifiedName~RecordedEvidencePreparationTests|FullyQualifiedName~RecordedWriteAssessmentTests|FullyQualifiedName~RecordedDeleteAssessmentTests|FullyQualifiedName~UnifiedDetectionAnalysisTests|FullyQualifiedName~DetectionEvaluationTests'

dotnet test tests/BolaDetector.IntegrationTests -c Release --no-build --filter 'FullyQualifiedName~ConfigurationFlowTests|FullyQualifiedName~CorrelatedCreate_WhenConcurrentOrRepeated|FullyQualifiedName~DocumentSequencesUseIsolatedResources|FullyQualifiedName~DocumentSequence_WhenCreateResponseIsLost|FullyQualifiedName~OwnerCanCreateReadUpdateAndDeleteDocument|FullyQualifiedName~RelatedResourceHarnessTests|FullyQualifiedName~RelatedResourceHttpTests'

dotnet test tests/BolaDetector.EndToEndTests -c Release --no-build --filter 'FullyQualifiedName~LocalRegressionTests&FullyQualifiedName!~Demo_WhenUsingDefaultReadConfiguration'

dotnet format BolaDetector.sln --verify-no-changes --no-restore

dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --evaluate-detection
dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --evaluate-detection --authorized-lifecycle
dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --evaluate-detection --authorized-http-lifecycle
```

For the successful HTTP run, the owned test process used `dotnet targets/BolaTestApi/bin/Release/net8.0/BolaTestApi.dll --urls http://127.0.0.1:5081 --Logging:LogLevel:Microsoft.Hosting.Lifetime Information`.
