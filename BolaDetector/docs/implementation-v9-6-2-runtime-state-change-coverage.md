# Phase 9.6.2 — Runtime state-change evidence coverage

The existing lifecycle adapter, mutation evaluators, and Domain classifier continue to handle state changes. The authorized attachment workflow already compares a fresh baseline to an independent observation after Write or Delete. It already distinguishes an acknowledgement from a change, and fallback cleanup from the tested Delete.

Three gaps remained. The runtime trace compared event order, resource, and operation names while leaving event outcomes unchecked. A missing observation could conceal a scope mismatch in the observation supplied by the caller. The verification report carried mutation order and verdict, with cleanup reported only on the broader lifecycle trace.

## Changes

- The runtime mutation evidence retains an immutable copy of the precise before, operation, and after events. `TraceFindingEvidence` checks them against the final lifecycle history and checks the recorded operation outcome against the existing assessment. Event metadata contains no response body or protected value.
- Recorded evidence validates any available observation scope before reporting an incomplete pair. Write also validates each supplied snapshot's resource identifier independently and requires a parent identifier for attachment evidence, consistent with Delete.
- Write and Delete reports expose observation orders. The existing verification projection adds the scoped mutation events and final cleanup status. The CLI adds counts by operation, evidence source, and coverage while retaining its existing verification results and verdict counts.

Complete authorized runtime coverage means a validated before/after window supports an assessment. An observed unchanged Write or a still-present resource after Delete can have complete evidence and a limited verdict. Resolved fallback cleanup cannot change the mutation's after observation. The existing runtime trace also checks final cleanup before accepting the verification. Recorded and synthetic evidence retains its own source and is assessed separately. Inconsistent, incomplete, unexecuted, and unsupported cases do not contribute to complete runtime coverage. The current fixture's denied cases are logical Reads and do not count as executed mutations.

## Run the authorized local demonstration

From the solution directory, run the controlled fixture on loopback and leave it running in the first terminal.

```powershell
dotnet build BolaDetector.sln -c Release -m:1
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

In a second terminal from the solution directory, set the fixture identities and use the existing command.

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --runtime-state-change-verification-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json
```

The process regression checks the added report fields against the local controlled API. Integration tests check that changing a final lifecycle event outcome invalidates the association, that fallback cleanup preserves the prior Delete observation, and that a missing snapshot cannot hide an unrelated resource or execution.

## Thesis scope

T11 gains more reliable evidence for authorized operations and supplied observations. T12 gains a direct link from each mutation window to its resource cleanup status. T15 gains an explicit connection between semantic state observations and the verdict. The supported live authorization coverage stays within existing owner operations. Live unauthorized state-change detection, vulnerability reproduction, and proof minimization remain open.

## Verification

- The standard Release build passed with zero warnings and errors.
- All 574 NUnit tests passed, including 353 unit, 185 integration, and 36 end-to-end tests.
- The standalone demonstration reported `IntendedChange` at orders 7–8–9 and `VerifiedAbsence` at orders 10–11–12. Both had complete owner-runtime evidence and completed cleanup.
- Formatting and Git whitespace checks passed.
