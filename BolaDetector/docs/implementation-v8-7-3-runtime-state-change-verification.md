# Phase 8.7.3 — Runtime state change verification

`VerifyControlledAuthorization` now projects Read, Write and Delete assessments from the same generated execution and validated trace. The planned rule, expected decision, operation source, actor, resource binding and stable step ID accompany each result. A matched runtime assessment also carries its occurrence, execution, owner, evidence and verdict. The older controlled authorization CLI keeps its Read-focused projection.

## Evidence and attribution

- Read retains its OpenAPI provenance, owner baseline, actual response metadata and semantic field comparison.
- Write retains the existing independently observed before and after comparison, including intended change, unchanged state, unexpected change and unavailable evidence. An acknowledgment alone contributes no verified change.
- Delete retains verified baseline presence and resulting state. The original Delete window must end with the observation recorded for that operation. An independent cleanup can subsequently remove a still-present attachment while the Delete assessment remains limited.
- Both mutations retain the exact before, operation and after orders checked by `TraceFindingEvidence`. The controlled lifecycle operation key identifies their provenance. OpenAPI provenance applies to the document Reads. The mutation report carries existing typed assessments and leaves unavailable HTTP metadata unset.

The verifier checks that the execution used the same generated definition and validated OpenAPI snapshot. It reuses the existing logical and occurrence IDs, evaluator verdicts and scoped evidence. An inconsistent trace cannot produce an authorized verification. Resolved execution and cleanup still belong to the existing runtime workflow, which completes independently before the verification projection.

## Recorded and synthetic evaluation

`FromPrepared` accepts existing recorded or synthetic Write and Delete assessment inputs and delegates to `RunUnifiedDetectionAnalysis`. It retains the oracle decision, source, resource context, assessment issue and available observation orders. Existing semantic JSON preparation handles recorded Write snapshots. Existing typed availability and observer authority handle Delete. Callers supply the evidence windows and their provenance. The prepared path accepts no lifecycle fallback observations as automatic proof and dispatches no requests. The runtime trace independently checks and excludes fallback cleanup events.

Tests cover recorded Write comparison and mismatched resource identity, synthetic Delete enforcement and prohibited change, missing observations, ordering and uncertain attribution. The runtime regression covers cross-execution mismatch and a tested Delete that leaves the resource present until cleanup. The process test exercises the CLI against the project-owned API.

## Run locally

From `BolaDetector`, build and run the controlled API:

```powershell
dotnet build BolaDetector.sln -c Release -m:1
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

In a second terminal from the same directory:

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --runtime-state-change-verification-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json
```

The demo reports two owner Reads, a controlled attachment Write and a controlled attachment Delete. The two denied contexts remain unexecuted logical decisions. Prepared assessments are exercised separately in tests. Exit codes are 0 for verified execution, 1 for invalid input, 2 for incomplete execution and 130 for cancellation.

## Thesis scope

This phase advances authorization-model comparison for observed state changes and traceability of mutation evidence. The local runtime scope remains authorized owner operations on test resources. Evaluation of prohibited changes uses recorded or synthetic evidence. Live unauthorized mutation detection, actual vulnerability reproduction and sequence minimization remain outstanding. The version 1 replay format and classifier semantics remain compatible.

## Verification results

The standard Release build exited with code 1 and printed zero warnings and errors. The single-node Release build passed with zero warnings and errors. The standard test command exited with code 1 before reporting tests. The single-node suite passed all 489 tests with none skipped, including 316 unit, 141 integration and 32 process end-to-end tests. Formatting verification and `git diff --check` passed.

The fresh local demonstration returned exit code 0 with `Validated`, `Generated` and `Verified` stage outcomes. It reported four complete authorized results and two unexecuted logical cases. Write returned `IntendedChange` with orders 7–8–9. Delete returned `VerifiedAbsence` with orders 10–11–12. The trace was complete and cleanup resolved.
