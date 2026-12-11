# Phase 10.5.4 — Detection Run Lifecycle Management

The worktree started clean on `main` at `bc90599` (Implement secure detection run listing and details). The developer previously verified all 831 tests (417 unit, 378 integration, 36 end-to-end) with live MySQL. These are historical results. The implementation follows the approved lifecycle, run architecture and authorization matrix and reuses the existing submission, read, prepared-report and project locking contracts.

## State machine

| Current | Decision | Result and timestamp |
| --- | --- | --- |
| `submitted` | Claim in an active project | `running`, set start |
| `submitted` | Queued cancellation | `cancelled`, set finish, preserve null start |
| `running` | Acknowledge handled cancellation | `cancelled`, set finish |
| `running` | Record incomplete outcome | `incomplete`, set finish |
| `running` | Record failure | `failed`, set finish |
| `running` | Complete | Policy permits `completed` after a required durable outcome. The current store returns `CompletionDeferred` and writes nothing. |
| Terminal | Compatible repeat | Return the current state and stamps without writing |
| Terminal | Claim or incompatible terminal decision | Reject without writing |

Every unsupported transition is rejected. The two cancellation forms are distinguished by expected state and by whether a cancelled row has a start timestamp. A running claim returns `AlreadyClaimed`. It grants no new claim. A queued cancellation that loses to a claim returns `StateConflict`. Different competing terminal decisions return `StateConflict`. An expected-state update affecting no row also returns `StateConflict`. Non-managed, configuration-less or absent scoped rows return `Missing`. A valid claim against an archived project returns `ProjectArchived`. Invalid states, inconsistent active-state timestamp presence and unsupported decisions return `InvalidTransition`. An actual write returns `Transitioned` after commit.

## Architecture and persistence

The pure Domain policy `ManagedRunLifecycle` determines allowed transitions, repeated outcomes and timestamp changes. `ManageDetectionRunLifecycle` in Application exposes `ClaimAsync`, `CancelSubmittedAsync`, `AcknowledgeCancellationAsync` and a typed `FinishAsync` for failure or incomplete outcomes. The port and implementation are registered as scoped services. The Application uses no HTTP, EF or provider-specific types. The store accepts an exact project and run key from trusted internal application code. No public route resolves or exposes this capability. Existing owner-scoped submission and GET authorization are preserved.

`EfDetectionRunLifecycleStore` opens a fresh context and a short Read Committed transaction. It locks the project first via the shared helper, then the exact managed run, and evaluates the policy on that locked state. The update predicates are project, run, managed kind, configuration version and prior status. Only status and the operation's start or finish timestamp are set. Configuration and dependency references and the creation timestamp stay unchanged. Non-transition results do not write. Transaction disposal handles rollback for failed or cancelled writes before commit. No ambiguous outcome is retried automatically.

Timestamps come from the server clock, truncate to UTC microseconds, and are clamped to creation and existing start time if the clock regresses. Terminal decisions preserve the original start. A compatible repeat or invalid transition preserves every stored timestamp. Archived projects still reject submissions and pause claims. Archive and claim contend on the same project row. The claim wins only if it commits while active, and a running row may terminalize after archive. Queued cancellation also works in either archive state. Restoring a project re-enables claims for its submitted rows.

The transition to running records a claim only. Completion orchestration and a verified durable result contract are deferred. The application does not dispatch execution, start a worker, publish a cancellation endpoint, create a report, store findings or attempt recovery. No durable lease, distributed cancellation or exactly-once execution guarantee is introduced.

## Files and coverage

| Area | Added | Updated |
| --- | --- | --- |
| Domain | `ManagedRunLifecycle.cs` | |
| Application | `ManageDetectionRunLifecycle.cs` | |
| Infrastructure | `EfDetectionRunLifecycleStore.cs` | `ProjectRowLock.cs`, `PersistenceServiceCollectionExtensions.cs` |
| Tests | `ManagedRunLifecycleTests.cs`, `MySqlDetectionRunLifecycleTests.cs` | |
| Documentation | This report | `README.md`, run architecture, lifecycle and authorization matrix |

New NUnit cases cover all state and decision combinations, clock regression, archive handling, completion prerequisites, non-managed and unknown states, scoped delegation and cancellation. Existing cases are preserved. The seven new live variants use independent connections, explicit barriers and fresh reads. They cover claim/claim, archive/claim, claim/archive, queued-cancel/claim, claim/queued-cancel, fail/incomplete and claim/cancelled database wait. They also check rollback via a synthetic failure after the SQL update, repeated outcomes with a later clock, immutable associations, legacy graphs, post-restore claiming, archived terminal persistence and GET visibility.

## Database First and independent verification

Release build passed with zero warnings and errors. The full Release test suite ran with serialized MSBuild scheduling, including the architecture tests. Solution formatting and `git diff --check` passed. Git emitted LF/CRLF notices for five files. This phase added 54 cases (47 unit and 7 opt-in MySQL). No existing cases were modified or removed. The worktree contains six modified and six added files.

| Suite | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| Unit | 464 | 0 | 0 | 464 |
| Integration | 330 | 0 | 55 | 385 |
| End-to-end | 36 | 0 | 0 | 36 |
| **Total** | **830** | **0** | **55** | **885** |

`BOLA_PERSISTENCE_TEST_CONNECTION` and `BOLA_SCHEMA_READ_CONNECTION` were absent from process, user and machine scopes. The seven variants of `LifecycleSerializesAndPreservesRunMetadata` and the 48 earlier cases [listed in Phase 10.5.3](implementation-v10-5-3-detection-run-listing-and-details.md#sql-preservation-and-live-limitations) require a configured live MySQL fixture. There was no physical comparison of the 19 table definitions and row counts in this environment, and synthetic cleanup against live data was not exercised. Independent verification should run the complete suite with both existing opt-ins and inspect the before/after snapshots and cleanup assertions.

The physical schema, EF mappings and local SQL scripts were unchanged by this work. All 11 SQL scripts remain ignored, none is tracked, and their hashes match pre-edit values. There were no migrations, stage, commit or push operations.

| File | SHA-256 before and after |
| --- | --- |
| `001_identity_schema.sql` | `BDDEF1D47CFC508A929384D335749A700279924FA1518B1E6F168B7A35970BAE` |
| `001_identity_schema_verify.sql` | `132E8A52AE75F7B982D624711461ABE1828E8CE15835062DF2FCCB0F3F16B76A` |
| `002_project_configuration_schema.sql` | `F22BB7DDD826F7B8D1FC41AF36B854A6AB279C10ECE8055D83222099E1E29CA8` |
| `002_project_configuration_schema_verify.sql` | `5C177D99E6179CC12E03DF6F79533CB8854D89EFCF4B96CCFB5C5C798DB24FB9` |
| `003_detection_run_finding_schema.sql` | `D2944FA59866A94351D5207989D2CFA4B47DE13ADED1426C8D783CD23C3E22FA` |
| `003_detection_run_finding_schema_verify.sql` | `B2EA51B27CCDF4E1D8FF5C5FFB0053F8CBE779A75D722A6E74FB507954C11A4D` |
| `004_report_lifecycle_schema.sql` | `2759F30C66E3FE8368F9D740ACDB66DFDA524DB7E9215034FDF6295C74B4CC30` |
| `004_report_lifecycle_schema_verify.sql` | `5C283A0A5E5E5904F97DEDE93AD1D25C7D620C52F1261535BE7029CF2AF5C540` |
| `005_replay_artifact_schema.sql` | `42869A145789030471DD846A73512DFA712C51CA9737F642143F1129977966F4` |
| `005_replay_artifact_schema_verify.sql` | `5A726C777F48FE5A466FE00B7EDC559A97C9A986FE37D86B452E09D677D63C07` |
| `006_database_schema_validation.sql` | `30D3A1C6F32983E5DBC0C1272DFF040A8A3078921DA23E2E0156B43994E1472B` |

**Acceptance is conditional on live MySQL verification.** Engine integration remains outside this phase.
