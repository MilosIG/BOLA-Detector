# Phase 9.4 — Regression sequence comparison

The Application layer attaches an immutable `RegressionSequenceComparison` to the existing reduction result. The result keeps the previous constructor, counts, removed identifiers, retained assertion identifiers, dependency validation, and evaluation metadata. Results constructed directly through the previous constructor can still omit the comparison. The reducer and the public comparison factory populate it.

## Metrics and validation

| Metric | Definition |
| --- | --- |
| Step counts and identifiers | Count each supplied sequence and list its identifiers in sequence order. List removed identifiers in original order. |
| Reduction | Removed step count divided by original step count, multiplied by 100. Undefined for an empty original or an inconsistent identifier partition. |
| Assertion retention | Matched required assertion identifiers and verification operations divided by the original required assertion count, multiplied by 100. Missing identifiers follow original order. An invalid original leaves this percentage undefined. |
| Step ordering | The retained identifiers must equal the original identifiers filtered to those retained. |
| Budget utilization | Distinct candidate evaluations divided by the positive configured maximum, multiplied by 100. An out-of-range count or nonpositive maximum leaves the percentage undefined. |

The comparison checks unique identifiers and rejects introduced identifiers, reordered steps, missing assertions, and changes to retained operations or prerequisite lists. Both sequences use the existing lifecycle validator and `SequenceDependencyGraph`. A graph can be valid while the comparison is inconsistent, for example when an independent observation moves. The comparison verifies that evaluation counts and the supplied termination reason agree with the reported outcome. Its validation passes do not consume search budget.

## Termination

- `Reduced` means the search kept a smaller structurally valid sequence.
- `Irreducible` is the existing outcome for a valid sequence with no accepted removal.
- `EvaluationBudgetExhausted` means a further distinct candidate required an evaluation after the budget was reached. The result keeps the last valid sequence. Completing the search at the budget limit can still yield a normal outcome.
- `InvalidOriginal` keeps the reducer's existing response to an invalid lifecycle, including an initialized empty sequence.
- `InvalidComparison` surfaces inconsistent candidate inputs or evaluation metadata with a diagnostic. The reducer still rejects a nonpositive configured budget before searching. The comparison factory rejects uninitialized sequence arrays.

The model records assertion definitions and checks structural consistency. Assertion execution, vulnerability reproduction, proof minimization, and minimality guarantees are outside this phase. A separately supplied evaluation count can be checked for consistency, with search history available only to the reducer.

## CLI and tests

Run the demonstration from the solution directory.

```sh
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --regression-sequence-reduction-demo
```

The demonstration compares eight original steps with six retained steps, a 25% reduction. It retains all three required assertion definitions, validates dependencies and ordering, and uses two of 100 candidate evaluations. Undefined percentages are displayed as `n/a`.

NUnit coverage includes valid reductions, unchanged sequences, missing assertions, reordered observations with valid dependencies, invalid identifiers and step definitions, inconsistent evaluation metadata, budget exhaustion, empty sequences, and deterministic metrics.

## Verification results

- Release build passed with zero warnings and errors.
- All 553 NUnit tests passed, including 345 unit, 175 integration, and 33 end-to-end tests. The suite covers architectural dependencies and the existing Read and CRUD regressions.
- The CLI exited successfully and printed identical output across two runs.
- Formatting and Git whitespace checks passed.
