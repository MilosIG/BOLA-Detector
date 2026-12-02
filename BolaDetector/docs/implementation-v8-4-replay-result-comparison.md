# Phase 8.4 · Replay result comparison and consistency reporting

Comparison describes agreement between a historical verdict and an independently calculated verdict on prepared evidence. Classification correctness requires independent ground truth. Reanalysis coverage describes how many submitted, valid entries were comparable. Vulnerability detection coverage and live vulnerability reproduction require separate evidence. The transition matrix records changes in classification only.

## Architecture and contract

Application owns the stateless `CompareReplayResults` use case, immutable individual and batch contracts, grouping, and metric calculations. Its input is the existing `RecordedEvidenceReanalysis` envelope. Comparison never calls the classifier, artifact validator, local store, or network. It retains the validated context reference, including any historical sequence, original verdict, expected decision, evidence source, artifact limitations and reanalysis limitations. Domain classification, the version 1 file format and the replay engine are unchanged. Infrastructure adds only dependency registration. The Demo reuses the existing replay fixtures and offline persistence path.

| Outcome | Meaning |
| --- | --- |
| `Match` | A calculated verdict equals the original |
| `Mismatch` | A calculated verdict differs from the original |
| `Unavailable` | Valid context exists and calculation was unavailable |
| `InvalidInput` | The upstream artifact or load failed, or the reanalysis envelope is inconsistent |

Both `LimitedVerification` and `PotentialViolation` are comparable calculated verdicts. A match on `LimitedVerification` retains that uncertainty. `RE_INPUT_MISSING`, `RA_ID` and other upstream diagnostics retain their original order and text. `RC_INCONSISTENT` is appended for invalid combinations of outcome, artifact context and calculated verdict. Invalid entries expose no untrusted artifact or verdicts, and preserve the upstream outcome where supplied.

## Batch reporting

Entries preserve submission order. Each submission counts, including repeated artifact identities. Those are comparison entries and carry no independent discovery claim. Operation and evidence source groups use their enum order and include only available classifications of provenance and operation. The explicit `Unclassified` summary contains entries with no trustworthy metadata. For either grouping dimension, grouped totals plus unclassified totals reconcile to the overall summary.

The transition matrix uses original verdicts as rows and calculated verdicts as columns. Both dimensions follow this order.

1. NoViolationObserved
2. PotentialViolation
3. ConfirmedViolation
4. LimitedVerification

All 16 cells are present, including zero counts. Comparable entries appear once, diagonal entries are matches, and off-diagonal entries are mismatches. The matrix is a classification transition matrix. A ground-truth confusion matrix would require independent labels.

| Metric | Numerator | Denominator |
| --- | --- | --- |
| Verdict agreement rate | Matches | Comparable entries |
| Verdict disagreement rate | Mismatches | Comparable entries |
| Reanalysis coverage | Comparable entries | Comparable and unavailable entries |
| Overall comparable coverage | Comparable entries | All submitted entries |
| Overall matching proportion | Matches | All submitted entries |

Rates are decimal fractions rounded to six decimal places, with midpoint rounding away from zero. A zero denominator produces JSON null. Empty, all-unavailable and all-invalid batches use the same formulas. Every batch uses the same individual comparison path. Equivalent ordered input yields equivalent output, and all report collections are immutable.

## CLI

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-comparison-demo
```

The intentional mismatch is a valid synthetic Read fixture with a historical `ConfirmedViolation` and prepared evidence independently classified as `NoViolationObserved`. The artifact builder calculates its normal identity. The demo compares the loaded lifecycle artifact separately and checks equivalence against its in-memory entry. The separate persistence check leaves the main batch count unchanged.

The demonstration exited 0. It reported six matches, one mismatch, one unavailable legacy Read with `RE_INPUT_MISSING`, and one invalid artifact with `RA_ID`. Agreement was 6/7 (0.857143), disagreement 1/7 (0.142857), reanalysis coverage 7/8 (0.875), overall comparable coverage 7/9 (0.777778), and overall matching proportion 6/9 (0.666667). Independent comparisons produced identical JSON. The separately loaded lifecycle yielded an equivalent comparison and retained its three recorded steps.

| Original verdict | No violation observed | Potential violation | Confirmed violation | Limited verification |
| --- | ---: | ---: | ---: | ---: |
| No violation observed | 4 | 0 | 0 | 0 |
| Potential violation | 0 | 0 | 0 | 0 |
| Confirmed violation | 1 | 0 | 1 | 0 |
| Limited verification | 0 | 0 | 0 | 1 |

| Group | Submitted | Match | Mismatch | Unavailable |
| --- | ---: | ---: | ---: | ---: |
| Read | 4 | 2 | 1 | 1 |
| Write | 1 | 1 | 0 | 0 |
| Delete | 3 | 3 | 0 | 0 |
| Synthetic | 6 | 4 | 1 | 1 |
| Recorded | 1 | 1 | 0 | 0 |
| Authorized in-memory lifecycle | 1 | 1 | 0 | 0 |

The ninth entry appears in `Unclassified` for both grouping dimensions.

## Source inventory

- Application comparison contracts and use case. [ReplayComparisonReport.cs](../src/BolaDetector.Application/Models/Reporting/ReplayComparisonReport.cs), [CompareReplayResults.cs](../src/BolaDetector.Application/UseCases/CompareReplayResults.cs)
- DI and CLI integration. [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs), [ReplayEngineDemo.cs](../src/BolaDetector.Demo/ReplayEngineDemo.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [README](../README.md)
- Tests. [ReplayComparisonTests.cs](../tests/BolaDetector.UnitTests/Findings/ReplayComparisonTests.cs), [RecordedEvidenceArtifactPersistenceTests.cs](../tests/BolaDetector.IntegrationTests/Configuration/RecordedEvidenceArtifactPersistenceTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs)

## Verification

New tests cover individual outcomes and preservation of diagnostics, inconsistent envelopes, metric denominators, zero denominators, transition direction, provenance groups, repeated submissions and persisted equivalence. The full suite includes the existing architecture and regression checks.

| Suite | Historical baseline | Phase 8.4 passes |
| --- | ---: | ---: |
| Unit | 271 | 278 |
| Integration | 64 | 65 |
| End-to-end | 21 | 22 |
| Total | 356 | 365 |

The standard Release build exited 1 with zero reported warnings and errors and no actionable diagnostic. The single-node build passed with zero warnings and errors. The standard test invocation produced no test output during verification. The complete single-node suite passed with zero failures and zero skips. The CLI, formatting verification and diff check passed.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1
dotnet test BolaDetector.sln -c Release --no-build
dotnet test BolaDetector.sln -c Release --no-build -m:1
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-comparison-demo
dotnet format BolaDetector.sln --verify-no-changes --no-restore
git diff --check
```

## Phase 8.5

A later phase can consume this report as an immutable comparison baseline, with explicit handling of repeated entries, unavailable results and unclassified input. Comparison does not determine why a verdict changed. Sequence history remains descriptive, and the comparison contract contains no execution or sequence minimization behavior.
