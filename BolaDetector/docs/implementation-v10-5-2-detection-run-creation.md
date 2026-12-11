# Phase 10.5.2 — Detection Run Creation

## Initial state and scope

The worktree started clean at `baeacdf` on `main`, aligned with its upstream tracking branch. The last developer-verified executable baseline was 790 passing tests, with 409 unit, 345 integration and 36 end-to-end passes, zero skips, a warning-free Release build and successful formatting. Phase 10.5.1 was documentation only. Those results are historical.

This phase follows the approved run architecture, HTTP contract, lifecycle and authorization design. Source review covered the existing project and configuration admissions, principal and project authorization handlers, error middleware, Database First run and configuration entities, project-row transaction helper, prepared-report writer, dependency rules and authenticated and live coordination fixtures.

## Implemented contract

`POST /api/projects/{projectId}/detection-runs` accepts `{"configurationVersion":2}` as UTF-8 `application/json` up to 4 KiB. Both fixed and streamed inputs are bounded. Only one exact property with a positive UInt32 JSON integer is admitted. Additional, duplicate, mistyped and server-managed fields are rejected.

An owned active project receives `201 Created` on commit, with a server-issued run UUID and `Location: /api/projects/{projectId}/detection-runs/{runId}`. The receipt contains `projectId`, `runId`, `kind` (`managed`), `status` (`submitted`), `configurationVersion`, `authorizationModelVersion`, nullable `openApiSpecificationVersion`, UTC `createdAt`, and null `startedAt` and `finishedAt`. The Location URI is reserved for 10.5.3. No GET handler or other lifecycle route is installed.

The existing application cookie, trusted identity resolver, HTTPS gate, antiforgery check, resource-based owner check and no-store behavior protect submission. Missing, malformed and inaccessible project selectors share `404 project_not_found`. An owned archived project returns `409 project_archived`. A valid number absent in this project, including one that exists only elsewhere, returns `422 invalid_version_reference`. Invalid body inputs use `400 invalid_request`, `413 body_too_large` or `415 unsupported_media_type`. The existing platform error middleware sanitizes persistence failures. Receipts and errors contain no configuration payload, credential, finding or provider diagnostic.

## Application and persistence

`SubmitDetectionRun` checks the trusted owner, nonempty project and positive version before calling `IDetectionRunSubmissionStore`. It generates a UUID and trims UTC sub-microsecond ticks. The port returns an immutable status and optional metadata receipt. The Application has no dependencies on EF, ASP.NET Core or execution infrastructure.

`EfDetectionRunSubmissionStore` creates a fresh context and opens the established Read Committed transaction. It takes the owner-scoped project lock first, rechecks owner and archive state, and projects exact dependency keys from the requested configuration within the project. It writes only one managed run using the existing composite keys, RFC 4122 binary UUID representation and time precision. The successful receipt follows commit. Nullable configuration remains available for existing historical or analysis records, while this path always writes a positive configuration key. No existing versions or prepared report semantics change.

Admission checks existence and identity only. Stored content remains unchanged, including older prepared-bundle content. Future execution preparation will validate the exact stored configuration and dependencies for its supported profile. Submission resolves neither credentials nor execution eligibility. It creates no scenario, finding, lifecycle observation, report, assessment or replay record and schedules no work.

When submission takes the lock first, a subsequent archive preserves its submitted row. When archive wins, submission observes archived state and creates no row. Configuration writers share this lock. Concurrent successful submissions intentionally create separate run IDs. Cancellation reaches the transaction operations, and failed or uncommitted work is disposed through the existing EF transaction boundary. The writer does not retry a constraint failure or ambiguous commit. A lost response can leave a committed row, and public reconciliation via list and item reads awaits 10.5.3.

## Files

| Area | Added | Updated |
| --- | --- | --- |
| API | `DetectionRunCreationEndpoint.cs` | `ProjectEndpoints.cs`, `ProjectJsonAdmission.cs`, `Program.cs` |
| Application | `SubmitDetectionRun.cs`, `IDetectionRunSubmissionStore.cs` | |
| Infrastructure | `EfDetectionRunSubmissionStore.cs` | `PersistenceServiceCollectionExtensions.cs` |
| Tests | `SubmitDetectionRunTests.cs`, `DetectionRunCreationTests.cs`, `MySqlDetectionRunCreationTests.cs` | |
| Documentation | This report | `README.md`, run architecture, HTTP contract, lifecycle and authorization matrix |

## Database First and acceptance

The final Release build passed with zero warnings and errors. The complete test suite passed with serialized MSBuild scheduling. All 18 new HTTP cases passed, and the unit suite includes the architecture dependency rules. The phase adds 29 test cases (6 unit, 18 HTTP and 5 opt-in MySQL), with no existing cases modified or removed. Solution formatting and the Git whitespace check passed. Git issued LF/CRLF notices for six tracked files. The worktree has nine modified tracked files and eight new untracked files.

| Release suite | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| Unit | 415 | 0 | 0 | 415 |
| Integration | 320 | 0 | 48 | 368 |
| End-to-end | 36 | 0 | 0 | 36 |
| **Total** | **771** | **0** | **48** | **819** |

The MySQL opt-in variables were absent in process, user and machine scopes. The five new cases of `ManagedRunSubmissionSharesProjectLockAndCommitsOnlyTheRun` require live MySQL. They cover both archive orders, concurrent submissions, cancellation while waiting on the project lock and configuration creation racing with submission. They also check foreign scope, a duplicate-key rollback, post-restore creation, existing historical and analysis graphs, fresh-context run metadata and absence of result children. They compare all 19 table definitions and row counts following synthetic cleanup. The current environment cannot verify those physical results, the pre-existing opt-in regressions or fixture cleanup.

The 43 earlier opt-in cases cover the schema probe, registration and session persistence, the integrated Project Management workflow, prepared graph receipts, and project, OpenAPI, authorization model and configuration lock coordination. Their method names and counts are recorded in the [Phase 10.4.8 report](implementation-v10-4-8-project-management-validation.md#mysql-and-database-first).

No schema, migration, SQL script or database volume was modified. The following before/after hashes matched and Git ignores all 11 scripts. No SQL script is tracked. No files were staged, committed or pushed.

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

**Acceptance is conditional on live MySQL verification.** Phase 10.5.3 remains pending. No worker, execution or run transition was added.
