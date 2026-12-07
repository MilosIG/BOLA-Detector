# Phase 9.5 — Regression sequence integration and validation

`ValidateDocumentRegressionSequence` runs the existing reducer and structural comparison before invoking the functional execution port. A structurally invalid original returns `InvalidInput` before opening either execution. For a valid comparison, the workflow rebuilds the retained sequence from the retained identifiers in original order, then executes both sequences independently. The reducer keeps its existing budget and termination semantics, including returning the last validated candidate after budget exhaustion. Its existing argument checks also apply to the integrated workflow.

## Execution and isolation

The existing document sequence executor uses configured identities, a document client, and a resource registry for externally backed documents. The dedicated Infrastructure adapter covers the narrower synthetic fixture with an empty in-memory document store per call and a newly generated document ID. Demo wires the adapter to the Application port. The adapter performs create, update, and delete against that store and reads actual state at each assertion. Observations read the store without modifying it. The workflow requires no HTTP, credentials, or external target.

## Assertion outcomes

Application compares stable assertion identifiers and expects the created title, updated title, and verified absence at the respective steps. Generated document IDs are available per execution and excluded from equivalence. An observed expected state passes. An observed unexpected state fails. A completed execution without an observation reports `Missing`, an aborted execution without an observation reports `Skipped`, and an observation with unknown or ambiguous state reports `Unavailable`.

| Assessment | Condition |
| --- | --- |
| Equivalent | Both executions complete, cleanup is resolved, and every required assertion passes in both. |
| Different | Both executions complete with resolved cleanup and conclusive observations for every required assertion, and at least one observed state differs. |
| Incomplete | Execution or cleanup fails, observations are incomplete, or both runs report the same failing state. |
| InvalidInput | The structural comparison rejects the sequence before execution. |

Cleanup runs independently in a finally block. Normal deletion leaves the store empty and reports `NotRequired`. If a document remains, the adapter removes it and reports `Completed`. A successful cleanup leaves any earlier execution failure visible. The workflow reports unresolved cleanup and withholds equivalence.

## CLI

From the solution directory, the first command reports structural metrics and the second command also runs the functional validation.

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --regression-sequence-reduction-demo
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --regression-sequence-reduction-demo --validate-execution
```

The integrated fixture reports 8 original and 6 retained steps, 25% reduction, and 3 of 3 retained assertion definitions. Each execution checks three observed states and requires no fallback cleanup. The reducer evaluates 2 of 100 candidates. The integrated command returns success for `Equivalent` and a nonzero code otherwise.

## Tests and scope

Unit tests cover comparisons across distinct document IDs, failed and incomplete observations, structurally valid but different outcomes, invalid dependencies, and cleanup following a failed operation. Process tests exercise both CLI modes.

This phase verifies one ordinary synthetic document lifecycle and provides no minimality guarantee. Functional regression sequence reduction does not fulfill the original vulnerability proof minimization requirement. The integrated mode performs no vulnerability reproduction.

## Verification results

- The standard Release build passed with zero warnings and errors.
- All 563 NUnit tests passed, including 353 unit, 175 integration, and 35 end-to-end tests.
- Both CLI modes exited successfully. The integrated mode reported three passing assertions per execution and an `Equivalent` assessment.
- Formatting and Git whitespace checks passed.
