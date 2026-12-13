# Phase 10.5.8 – Detection Run Management validation

## Review basis and scope

Review started at clean HEAD `2d549ff19dfaf1bb3b91e1ffeaa41bf5328ce733`.
Phase 10.5.7 was committed. The independently verified comparison point was
483 unit, 438 integration and 36 end-to-end passes with no failures or skips.

The objective was to follow one synthetic owner's run across admission, history,
discovery, planning, claim, terminal decisions and reconciliation. The review
covered the [HTTP contract](detection-runs/detection-run-api-contract.md),
[authorization matrix](detection-runs/detection-run-authorization-matrix.md),
[lifecycle](detection-runs/detection-run-lifecycle.md),
[architecture](detection-runs/detection-run-architecture.md) and the seven
implementation records. The production execution and durable completion gates
remain closed. No external target was exercised.

## Acceptance matrix

**V** means implemented and verified in the named test boundary. **P** means
implemented but verification pending. **Partial** means partially supported.
**Deferred** identifies planned work. **Unsupported** means not supported by
the current design. A V for an HTTP or model test makes no claim about physical
MySQL transactions. Test names below are searchable NUnit methods. The new
[workflow tests](../tests/BolaDetector.IntegrationTests/ManagedRunAcceptanceTests.cs)
run in the existing `DetectionConfigurationApiTests` fixture.

| ID | Requirement and expected behavior | Evidence | Status |
| --- | --- | --- | --- |
| A1 | Identity cookie, anonymous rejection, HTTPS, antiforgery on both POSTs, no-store | SecurityPreflightConcealsProjectsAndRejectsUntrustedRequests, CancelRequiresCookieHttpsAntiforgeryAndEmptyBody, AssertProblemAsync | V |
| A2 | Foreign owners and sibling project IDs concealed. Historical and analysis IDs absent from listing, detail and cancellation | ManagedReadsPageByTiedUuidAndPreserveExactMetadataOnArchivedProjects, CancellationDoesNotCrossOwnershipProjectOrKind | V |
| A3 | Only ten metadata fields, no provider detail, raw evidence or credentials in responses, including logging failure | SubmissionReturnsOnlyMetadataAndDoesNotDeduplicate, TransportLimitsAndProviderFailureUseSanitizedProblems, RunListing_WhenLoggingProviderFails_PreservesSanitizedPersistenceError, CancelSanitizesFailedCommit | V |
| B1 | Exact project version and pinned model and optional OpenAPI versions. Fresh managed ID, submitted state, UTC creation, null start and finish. Location resolves to same metadata | SubmitPinnedAsync in PublicHistoryTracksDiscoveryAcrossArchiveRestoreAndCancellation, PlansPinnedVersionAndOnlyFreshClaimReachesCompletionGate | V |
| B2 | Invalid or absent inputs rejected before writing. Missing and foreign versions rejected. Archived submission conflicts | InvalidInputsNeverReachPersistence, ArchiveAndExactVersionContractsAreEnforced, PublicHistoryTracksDiscoveryAcrossArchiveRestoreAndCancellation | V |
| B3 | Submission never resolves the execution engine. Repeated submission creates distinct envelopes | SubmissionReturnsOnlyMetadataAndDoesNotDeduplicate and its throwing engine registration | V |
| B4 | Only the envelope is inserted. No fabricated reports, scenario rows, findings, lifecycle evidence, assessments or artifacts | ManagedRunSubmissionSharesProjectLockAndCommitsOnlyTheRun, ApiAndWorkerShareOnlyDurableScopedRunState | P |
| C1 | New history visible to the owner, immutable associations, status and configuration filters reflect committed state, archived history readable | PublicHistoryTracksDiscoveryAcrossArchiveRestoreAndCancellation, WorkerDecisionMatchesCommittedApiHistory | V |
| C2 | Tied UUID ordering, lookahead pagination, incompatible cursor and malformed query rejection, no-store | ManagedReadsPageByTiedUuidAndPreserveExactMetadataOnArchivedProjects, RunListingRejectsInvalidParameters | V |
| C3 | Binary UUID ordering and composite joins in physical MySQL | VerifyRunReadsAsync in ManagedRunSubmissionSharesProjectLockAndCommitsOnlyTheRun | P |
| D1 | All supported and prohibited state/decision combinations, fresh claim, no repeated authorization, immutable terminal states, compatible repeats | EveryStateAndDecisionPreservesImmutableFields, NonManagedAndUnknownStatusesCannotBeClaimed, DispatchRequiresReadinessAndOneFreshClaim | V |
| D2 | UTC microseconds, clock regression clamp, null queued start, original running start, stable terminal times | ArchiveAndClockRegressionPreserveChronology, SubmitPinnedAsync, CancelIsIdempotentAcrossArchiveAndRestore, ManagedProcessingRecordsOnlyConfirmedOutcomes | V |
| D3 | Archive blocks claims, restore resumes only submitted runs. An existing claim can terminate after archive | PublicHistoryTracksDiscoveryAcrossArchiveRestoreAndCancellation, ArchiveAndClockRegressionPreserveChronology for policy. Live archive/claim cases below | V |
| D4 | A completion without a durable outcome cannot transition | ArchiveAndClockRegressionPreserveChronology, WorkerDecisionMatchesCommittedApiHistory with missing outcome | V |
| D5 | Guarded SQL writes and datetime(6) round trip after competing decisions and archival | LifecycleSerializesAndPreservesRunMetadata | P |
| W1 | Bounded ordered no-tracking projection, archive, terminal and malformed timestamp exclusion, restored eligibility | WorkerCompositionTranslatesBoundedQueryAndCannotDispatch, SelectionRespectsScopeStateArchiveRestoreAndLimit, InvalidSubmittedTimestampsCannotStarveAClaimableRun | V |
| W2 | Settings limits, bounded parallelism, separate disposed scopes, no overlap, cancellation, drain, sanitized errors and failure delay | InvalidSettingsRejectStartup, ShutdownCancelsAndAwaitsIndependentScopesWithoutStartingQueuedWork, FailureIsSanitizedAndNextPollWaitsForClock | V |
| W3 | Worker startup performs discovery only. No startup recovery, claim, preparation or dispatch when unavailable | ProductionWorkerPollLeavesSubmittedAndRunningHistoryUntouched, WorkerCompositionTranslatesBoundedQueryAndCannotDispatch | V |
| W4 | Semantic validation, two readiness checks, fresh claim only, stale candidate cannot redispatch failed, interrupted or reconciled work | InvalidPinnedInputOrReadinessLossLeavesOriginalSubmission, DispatchRequiresReadinessAndOneFreshClaim, WorkerDecisionMatchesCommittedApiHistory | V |
| W5 | Independent five-second terminal token, interruption versus cancellation, persistence exception, timeout and conflicting outcome | ManagedProcessingRecordsOnlyConfirmedOutcomes, WorkerDecisionMatchesCommittedApiHistory | V |
| R1 | Explicit stopped-host confirmation, matching original UTC start, no resubmission, stale and unrelated rows protected, safe repeats | ExplicitConfirmationAndExactScopeRequiredBeforeStoreAccess, HandoffCannotRewriteOtherStatesOrKinds, ExactHandoffIsIdempotentAndPreservesOriginalUtcStart, WorkerDecisionMatchesCommittedApiHistory | V |
| P1 | 19-table EF model, scoped restrictive foreign keys and binary IDs | ModelPreservesPhysicalKeysAndStoreTypes, ManagedRunReferencesPreserveProjectAndRunScopeThroughTheGraph, ProjectUuidUsesRfc4122ByteOrder | V |
| P2 | Physical keys, 19 table definitions, row counts, transaction isolation and fixture cleanup | LiveSchemaMatchesModelAndProjectQueryExecutes, SnapshotDatabaseAsync, RemoveFixtureAsync and live cases below | P |
| Q1 | Core dependency direction, no hosting or provider references in inner layers, no service location | DependencyRulesTests, WorkerCompositionTranslatesBoundedQueryAndCannotDispatch | V |
| G1 | Public cancellation works for submitted and already cancelled rows. A running request returns 409 cancellation_unavailable | CancelRejectsIncompatibleStates, WorkerDecisionMatchesCommittedApiHistory | Partial |
| G2 | Cross-process cancellation delivery and confirmation | No durable intent or acknowledgement channel | Unsupported |
| G3 | Automatic recovery, leases and distributed exactly-once execution | Explicit handoff only, no startup inference | Unsupported |
| G4 | Production managed execution and durable completion | No dispatcher registration or result attachment port. Phase 10.6 dependency | Deferred |

## Cross-component workflows

The test API uses TestServer, real cookie tickets, CSRF checks, project
authorization and Application services. A second provider uses the actual
worker composition root. The [shared fixture](../tests/BolaDetector.IntegrationTests/ManagedRunAcceptanceStore.cs)
stores committed rows in memory, applies Domain decisions and evaluates the
Infrastructure discovery expression over fixture rows. It is serial and makes
no claim to emulate MySQL locking. Existing tests separately exercise concurrent
callers. The [live workflow](../tests/BolaDetector.IntegrationTests/MySqlRunAcceptanceTests.cs)
uses separate EF contexts and a synthetic owner with project-scoped discovery,
without processing unrelated database rows.

| Workflow | Observations |
| --- | --- |
| A – submission and retrieval | SubmitPinnedAsync creates a mapped version referencing model 2 and spec 1, then a newer standalone version. The earlier selection survives Location, item, list and plan. Foreign access is hidden. |
| B – cancellation | A candidate disappears after public cancellation. Both reads show the cancelled row. A repeated archived cancellation preserves the exact metadata. |
| C – archive and restore | Archive hides work from discovery while retaining history. New submission and claim fail. Restore returns eligible work. A later restore leaves the cancelled row excluded. |
| D – preparation and controlled coordination | A changed fixture mapping conflicts with the specification. No fallback to the later configuration occurs. Readiness loss after validation leaves the row submitted. Synchronized stale readers produce one dispatch. |
| E – failure and interruption | Controlled dispatch yields failed for definitive and unexpected failures, incomplete for shutdown and missing output, cancelled only for confirmed user termination. A failed terminal write leaves API history running. No failure detail is returned to clients. |
| F – explicit reconciliation | After the test dispatcher has stopped, stale input leaves the same running row. Matching input makes it incomplete once. Repeating preserves start and finish. Discovery and replay of the stale candidate cannot rerun it. |

## Defects and stabilization

1. The discovery predicate accepted submitted rows with a start or finish.
   The schema checks chronology but permits this inconsistent combination.
   Domain rejects the claim. With a batch of one the invalid row displaced
   valid work indefinitely. The regression failed against the old query.
   Both timestamps must now be null before ordering and limiting. No stored
   row is repaired or deleted. Other permanent preparation failures can still
   occupy the oldest batch and there is no fairness guarantee.
2. VerifyRunReadsAsync seeded a managed completed status directly without
   a durable outcome. The fixture now claims and records incomplete through
   the real store at the same fixed timestamps. Nullable UTC round-trip and
   repeated reads remain checked. Existing read-only completed metadata and
   Domain completion guard tests remain in place.
3. The lifecycle and architecture notes still described an absent worker,
   pending cancellation and possible status-only completion. They now reflect
   the implemented boundaries. No HTTP or application contract changed.

## Concurrency, persistence and architecture review

The submission writer locks the owner project before checking configuration
and inserting. Lifecycle writes lock project then exact managed run inside
Read Committed. Public cancellation checks owner under that lock. Updates
match project, run, kind, version and previous status. The project archive
writer uses the same project lock. The lifecycle store commits before returning
a fresh transition. Early exits dispose the transaction. Planning and dependency
reads precede the claim. Dispatch happens only after the claim method returns,
outside that transaction. Terminal persistence opens a fresh context and
transaction. These are code-review findings. Physical transaction behavior
requires live verification.

| Race | Deterministic coverage and expected result |
| --- | --- |
| Claim/claim, both claim/cancel orders, cancel/cancel | LifecycleSerializesAndPreservesRunMetadata uses independent connections and a project-lock barrier. One authorization, cancellation first blocks claim, claim first rejects queued cancellation, second cancellation repeats. |
| Failure/incomplete and reconciliation/failure | Same fixture, including two new reconciliation orders. First terminal write wins, the other conflicts. Later compatible repetition preserves times. |
| Archive/claim in both orders | Claim is rejected after archive. A prior claim may be acknowledged after archive. Restore permits a fresh claim only on submitted work. |
| Archive/submit in both orders | ManagedRunSubmissionSharesProjectLockAndCommitsOnlyTheRun checks rejection or a retained durable envelope and restore. |

Domain owns the state machine. Application consumes narrow cancellation,
discovery, planning, dispatch and reconciliation ports. The worker creates
one scope for discovery and one per work item. EF contexts do not cross
parallel operations. The API and worker share registration helpers while
only the API exposes owner operations. The coordinator uses the lifecycle
service held by preparation. This internal coupling is worth revisiting when
attachment is designed. No second lifecycle policy or speculative abstraction
was added. Errors are classified separately from persistence confirmation.
The API middleware maps fixed problems and the worker logs fixed warnings.
An ambiguous commit requires an authoritative read. The five-second cleanup
token is cooperative and cannot guarantee survival of a process exit.
Synchronous scenario generation still only observes cancellation at its edges.

## Phase 10.6 handoff

**Existing capabilities.** `IPreparedReportPersistence.AppendAsync` accepts a
prepared redacted historical graph. `EfPreparedReportPersistence` enforces
active ownership, admits historical and analysis kinds, creates a new run
and report, and checks project ingestion key and request digest for receipt
replay. It validates child relationships before persistence. Executions carry
scenario and source metadata. Findings reference a scoped execution.
Assessments link report entries, execution, finding, lifecycle and evidence
status. Policy-only rows have stricter association rules. Recorded artifacts
and replay links have separate identity, digest and provenance constraints.
Reusing a managed ID with this writer cannot attach an outcome.

**Proposed requirements.** Introduce a dedicated Application attachment port
and Infrastructure transaction anchored to the existing binary project/run
key. Verify trusted ownership and the exact immutable configuration, model and
optional specification. Respect terminalization of an already claimed run
after archive. Recheck running state and start under project-then-run locks.
Prepare and validate redacted evidence outside the transaction. Bind scenario
execution IDs, finding verdicts, assessments, lifecycle evidence, provenance
and report IDs to that same scope. Distinguish observed evidence from policy
and unavailable evidence. Preserve Infrastructure parsing and Domain classification.
Exclude credentials, protected bodies and sensitive configuration from output.

Commit the required graph, a verified idempotency identity and the guarded
completed transition together. Roll everything back on failure. Define same
identity and same digest as a verified repeat, reject incompatible reuse, and
reread by exact scope after uncertain commits. Never repeat execution to resolve
a write ambiguity. Validate existing constraints before proposing any Database
First change. Require rollback, duplicate delivery, conflicting outcomes,
archive, cancellation and cross-project tests. Keep production readiness
closed until attachment and operational safety are proven. No Phase 10.6
implementation is included.

## Verification record

Executed from the solution directory on 13 December 2026.

| Check | Result |
| --- | --- |
| `dotnet build BolaDetector.sln -c Release -m:1 -p:EnableProjectDataOnBuild=false` | Passed, zero errors and warnings |
| `dotnet test BolaDetector.sln -c Release --no-build` | 972 discovered, 913 passed, 0 failed, 59 skipped |
| `dotnet format BolaDetector.sln --verify-no-changes --no-restore` | Passed |
| `git diff --check` | Passed |
| SQL isolation | All 11 local scripts ignored, `git ls-files "*.sql"` empty |

| Suite | Verified baseline passes | Current passes | Current skips | Discovered |
| --- | ---: | ---: | ---: | ---: |
| Unit including architecture | 483 | 483 | 0 | 483 |
| Integration | 438 | 394 | 59 | 453 |
| End-to-end including existing local Read and CRUD regressions | 36 | 36 | 0 | 36 |
| Total | 957 | 913 | 59 | 972 |

All 15 additions are integration cases. Ten API and worker cases, one
discovery regression and one EF graph test passed. Two live reconciliation
races and one live API/worker case were skipped. Existing tests retain the
original submission and locking variants. DetectionConfigurationApiTests
and its store became partial to reuse configuration admission and the cookie
fixture. SubmittedRunWorkerTests now checks that no delay starts during
active work. The two MySQL fixtures changed as described above.

Neither BOLA_SCHEMA_READ_CONNECTION nor BOLA_PERSISTENCE_TEST_CONNECTION
was configured at process, user or machine scope. The skipped methods and
their parameterized case counts follow.

| NUnit method | Skipped |
| --- | ---: |
| LiveSchemaMatchesModelAndProjectQueryExecutes | 1 |
| ApiAndWorkerShareOnlyDurableScopedRunState | 1 |
| LifecycleSerializesAndPreservesRunMetadata | 10 |
| ManagedConfigurationsSerializeAndRoundTripOnMySql | 9 |
| ManagedRunSubmissionSharesProjectLockAndCommitsOnlyTheRun | 5 |
| ModelWritersShareThePhysicalProjectLock | 9 |
| OpenApiUploadsCoordinateWithIndependentMySqlWriters | 8 |
| PreparedGraphRoundTripsWithIsolationRollbackAndConcurrentReceipts | 1 |
| ProjectRowLockSerializesIndependentMySqlWriters | 12 |
| LiveMySqlCommitsOneAccountPerNormalizedEmailIncludingConcurrentRequests | 1 |
| LiveMySqlCreatesEmptyActiveProjectsThroughTheCookieAndAntiforgeryWorkflow | 1 |
| LiveMySqlSupportsCookieSessionsLockoutRestartAndVerifiedCleanup | 1 |

The live harness is designed for the established loopback fixture. It
compares definitions and row counts for all 19 base tables before and after
owner-scoped cleanup and checks fresh-context removal. Those checks did not
execute. Physical schema, FK enforcement, lock contention, rollback, cleanup
and absence of residual data remain pending. No migration, schema, volume,
backup, SQL or ignore-rule edits were made.

## Acceptance conclusion

Ready for independent manual acceptance of the management subsystem.
The tested application and host boundaries passed. Final live sign-off
requires rerunning with the two existing fixture settings and confirming
all 972 cases, unchanged table definitions and counts, and fixture removal.
This review does not authorize production execution.
