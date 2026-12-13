# Phase 10.5.7 – Cancellation and failure handling

## Owner cancellation

`POST /api/projects/{projectId}/detection-runs/{runId}/cancel` accepts an empty
body over HTTPS with the Identity application cookie and `X-CSRF-TOKEN`.
The route uses the existing project group, configured principal ID, project-owner
authorization and antiforgery validation. The response carries `Cache-Control: no-store`.
A body, including streamed input, is rejected with 400.
Authentication failure returns 401. A missing or foreign project returns
404 `project_not_found`. A malformed, missing, other-project, historical or
analysis run returns 404 `run_not_found` in an authorized project.

| Locked state | Result |
| --- | --- |
| submitted | 200 with the existing ten-field metadata contract, status cancelled, null start and server finish time |
| cancelled | 200 with unchanged metadata, including an original start if cancellation was acknowledged after execution |
| running | 409 `cancellation_unavailable` |
| completed, failed, incomplete | 409 `run_state_conflict` |

Both active and archived owners may cancel submitted work. The API and worker
are separate processes. There is no request column or delivery acknowledgement.
The API neither accepts a running cancellation for later delivery nor sends a
process-local signal. A disconnected HTTP request is never evidence that an
execution stopped.

## Transactions and authorization

`CancelDetectionRun` receives only the narrow owner-scoped cancellation port and
the existing metadata reader. `EfDetectionRunLifecycleStore` rechecks ownership
under the project lock, then locks the exact managed run in the same Read
Committed transaction. All transitions use `ManagedRunLifecycle` and the existing
expected-state update guarded by project, run, kind, version and status.

A committed cancellation prevents a claim. If the claim wins, cancellation
observes running and returns a conflict. A second cancellation reads the
terminal state without changing timestamps. The success projection is read
through the owner-scoped reader after the transaction. If that read fails after
commit, clients may repeat cancellation or retrieve the item. Platform error
middleware uses fixed problems, including 503 for recognized persistence errors.

## Execution boundary

The worker still has no production dispatcher. Readiness is required before
planning and again before the atomic claim. Rejected preparation, lost readiness,
claim conflicts and uncertain claims never dispatch or trigger terminal cleanup.
If cancellation races a database commit, inspect persisted state before taking
further action. Only a confirmed fresh matching claim enters execution.

`ProcessWithOutcomeAsync` separates the execution cause from terminal recording.
A dispatcher must finish its work before returning or throwing. Only an explicit
acknowledgement of user-requested termination qualifies as confirmed cancellation.

| Observed event after claim | Guarded decision |
| --- | --- |
| User cancellation explicitly confirmed by the dispatcher | Acknowledge cancellation |
| Host cancellation or other interrupted execution | Incomplete |
| Missing durable result, including a normal return from the original dispatch contract | Incomplete |
| Definitive failed result or unexpected execution exception | Failed |

The worker cancels scheduling and passes its token to active work. The generic
host awaits the batch within its shutdown deadline. After dispatch settles,
a separate five-second cancellation source bounds the cooperative terminal write,
even when the host token has already been cancelled. No transaction spans
execution or waiting. The original UTC start is retained. Domain time rules
truncate to microseconds and clamp the finish against creation and start.

Only a committed transition or compatible repeat is recorded as successful.
A competing decision returns Conflict. A provider exception or cleanup timeout
returns PersistenceUncertain. The worker reports a fixed warning for ambiguous
state without exception data. There is no execution retry. A hard process exit
or unresponsive provider can still leave an unresolved row.

## Explicit interruption reconciliation

The worker registers `ReconcileInterruptedRun` as a scoped internal administrative
use case. There is no HTTP endpoint, startup sweep or timer for this operation.

1. Establish an exclusive handoff externally. Verify the prior execution has
   stopped and prevent overlapping executors. If this cannot be established,
   leave the row unchanged.
2. Obtain the exact project ID, managed run ID and original UTC start from
   authoritative metadata. Invoke `ExecuteAsync` from trusted administrative
   code with `ExecutionHandoff.PreviousExecutionStopped` and a bounded caller token.
3. The store checks the original start under the existing locks. Only a scoped
   running row can change to incomplete. A compatible repeat preserves the
   first finish. Other terminal states and submitted rows cannot be overwritten.
4. Review the result and persisted metadata. Never rerun work automatically.

The handoff is an operator attestation. The timestamp guards against stale
input and cannot prove inactivity. No lease, heartbeat, attempt ID, automatic
crash recovery or exactly-once guarantee exists.

## Scope and verification

No schema, migration, volume, HTTP execution profile, historical report writer
or frontend changed. Phase 10.5.8 should exercise the live Database First
fixture and verify physical definitions and cleanup. Phase 10.6 owns durable
managed outcome attachment, findings and evidence. Completion remains gated.

Tests cover HTTP admission, scope, redaction, archive behavior, idempotence,
terminal conflicts, dispatcher outcomes, pre-claim rejection, independent
cleanup cancellation with controllable time, reconciliation and host registration.
Live MySQL tests use independent connections and project-lock barriers for
competing cancellations, claims and terminal decisions.

The Release build had zero warnings and errors. Full solution verification
with `dotnet format BolaDetector.sln --no-restore --verify-no-changes` passed.
NUnit discovered 957 cases against the 926-case baseline at `1a36969`.
483 unit, 382 integration and 36 end-to-end tests passed, with zero failures.
56 live MySQL cases were skipped, including the new simultaneous cancellation
case. Neither BOLA_PERSISTENCE_TEST_CONNECTION nor BOLA_SCHEMA_READ_CONNECTION
was configured. Live locking, reconciliation, schema and cleanup assertions
therefore remain unverified here. Git ignored all 11 local SQL scripts and
listed no tracked SQL files.
