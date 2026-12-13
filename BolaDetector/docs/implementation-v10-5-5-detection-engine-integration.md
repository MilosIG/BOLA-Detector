# Phase 10.5.5 – Detection engine integration

## Scope and ownership

The API composition root registers the scoped Application use case
`PrepareManagedDetectionRun` and the existing Engine implementation of
`IScenarioGenerator`. There is no public route. The trusted caller supplies
the authenticated owner, project and run IDs. EF readers enforce ownership
and composite keys. The existing lifecycle store remains an internal capability.

## Offline flow

1. `PlanAsync` reads a submitted managed run through `ReadDetectionRuns`.
   The exact configuration version and both dependency numbers must match
   the project-scoped configuration. There is no latest-version fallback.
2. `ManageDetectionConfigurations.ValidateAsync` shares the submission checks
   without appending a version. Infrastructure parses the exact authorization
   model into a validated immutable snapshot. A standalone configuration must
   match that model. For a mapping the versioned specification passes through
   inspection, discovery, mapping, coverage, verification planning and consistency
   checks. Only the mapped plan contributes cases in that branch.
3. Standalone planning uses the same generator as `RunDetection`. A preflight
   count applies the existing mapping limit of one million combinations to
   managed standalone planning to bound eager scenario allocation. Cancellation
   is checked around synchronous generation and passed through async ports.
   Generation itself has no token parameter.
4. `ManagedPreparation` exposes status, an optional `OfflineRunPlan` containing
   version numbers and a case count, execution status and optional claim outcome.
   No snapshot, exception text, scenario, credentials or response data escapes.
   Validation errors are separate from findings. Planning never claims a row.

## Claim and completion boundary

`PrepareAndClaimAsync` repeats planning internally before attempting an atomic
claim. A preview is advisory and may become stale. The project lock and lifecycle
policy decide archive and claim races. Only a fresh Transitioned result for the
same configuration in managed/running reaches CompletionDeferred. Rejections
and uncertain writes cannot authorize dispatch. Cancellation propagates and may
race a committed write. Reconcile state before any further orchestration.

This explicit operation leaves a successful claim running. Use the read-only
method for previews. No production caller, network dispatch, automatic terminal
write, retry, recovery, scheduler or cancellation endpoint was added. The
existing local regression harness exercises synthetic demonstration workflows
separately. Planning and dependency reads precede the short claim transaction.

Phase 10.5.6 can build on this boundary for discovery and bounded orchestration.
Shutdown and abandoned-claim handling remain open. Keep detailed execution
disabled pending the Phase 10.6 durable attachment contract. Historical and
analysis report writers cannot complete managed rows. No schema, migration,
SQL, EF mapping or public HTTP contract changed.

## Verification

Unit tests exercise scoped row rejection, cancellation and safe provider failures.
Integration tests use the API service graph with fixture stores and the real
lifecycle policy, parsers, generator and OpenAPI pipeline. They cover pinned
versions, missing and inconsistent dependencies, archive rejection, stale
concurrent reads and the completion gate.

Release build passed with zero errors and warnings. NUnit discovered 909 tests
against the prior 893, including 7 new unit and 9 new integration cases.
472 unit, 346 integration and 36 end-to-end tests passed. None failed.
55 live MySQL cases were skipped because BOLA_PERSISTENCE_TEST_CONNECTION
and BOLA_SCHEMA_READ_CONNECTION were unset. Physical schema and live
concurrency checks remain unverified here. All 11 local SQL scripts were
ignored and Git listed no tracked SQL files.
