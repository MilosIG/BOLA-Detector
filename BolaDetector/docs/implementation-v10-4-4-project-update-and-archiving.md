# Phase 10.4.4 — Project Update and Archiving

The worktree started clean at `1b4d4dd` (Implement secure project listing and details). The repository owner independently verified the previous 683-test baseline with live MySQL. This report distinguishes the current phase from that baseline.

Reviewed the repository instructions, architecture rules and checklist, glossary, Database First design and ingestion contract, backend persistence and authentication reports, and project design, creation and read-side reports. Source review covered project name and platform ID validation, the current-user resolver, project query and write ports and adapters, both active-only persistence writers, the project EF mapping and context, API endpoint and authorization registrations, and the project, Identity and MySQL fixtures.

## HTTP and lifecycle contract

| Route | Request | Successful response |
| --- | --- | --- |
| `PATCH /api/projects/{projectId}` | UTF-8 JSON object containing exactly one `name` string, at most 4 KiB. | `200` with current project details. Repeating the same normalized name succeeds without writing. An owned archived project returns `409 project_archived` for a valid rename. |
| `POST /api/projects/{projectId}/archive` | No request body. | `200` with project details. Sets a server UTC timestamp at microsecond precision, clamped to the creation timestamp if the clock runs behind. A repeated archive keeps the stored timestamp. |
| `POST /api/projects/{projectId}/restore` | No request body. | `200` with project details. Clears the archive timestamp and preserves the project identity and creation metadata. Repeated restoration succeeds without writing. |

Responses expose only `id`, `name`, `createdAt` and nullable `archivedAt` and use `Cache-Control: no-store`. The shared name parser retains the creation envelope rules, content type, size bound and error mapping. Both write paths use `ProjectName` for trimming, UTF-16 length and Unicode/control character checks. Duplicate names remain valid.

The Identity application cookie, HTTPS, configured caller claim and antiforgery token are required. Invalid or missing identity is challenged with `401`. Invalid antiforgery or unsafe request data returns the existing problem format. Missing, malformed and inaccessible project IDs share `404 project_not_found`. The existing ownership handler recognizes ChangeLifecycle for archive and restore in either state. Rename uses Read for the preliminary ownership check so an archived owner can receive a conflict from the authoritative locked check. This differs from the design's suggested active-only preflight, while preserving its ownership, lifecycle and status contract. No mutation relies on its preliminary authorization result alone.

Legacy and managed listing, cursor ordering, the creation `Location` and project detail shape remain compatible. Archived projects stay readable and appear in the all and archived views. Rename effects and restored membership are visible on subsequent reads. The only stored lifecycle state is `projects.archived_at`.

## Transaction and writer coordination

`ProjectRowLock` opens a read-committed transaction and issues a parameterized InnoDB locking read scoped by the binary project primary key and trusted owner. The locking query returns the current row into an untracked instance. The lifecycle writer attaches that fresh row and saves only changed metadata. It commits after the permitted update or an idempotent success. Missing or archived-conflict results leave without a write. The same context and connection hold the lock through transaction completion.

| Writer | Before locking | While holding the parent row lock |
| --- | --- | --- |
| Rename, archive, restore | Resolve caller, validate HTTP input, and check preliminary ownership. | Recheck owner through the locking read, decide state, update only the applicable field and commit. |
| Prepared configuration bundle | Prepare the immutable rows and compute existing content digests. | Recheck owner and active state, then insert the model, configuration and optional OpenAPI graph atomically. |
| Prepared report, including duplicate recovery | Admit and prepare the graph before the transaction. A duplicate-key recovery starts a fresh context after rolling back. | Recheck owner and active state before reading receipts, verifying same-project dependencies or inserting a graph. Recovery reacquires that same lock before reading the winning receipt. |

The project row is always acquired before configuration, receipt or graph rows. Creation of a new project retains its single insert and owner FK check. There is no archive row to coordinate before creation. Locks are not held during external requests or document preparation. Future active-only writers must take this same parent lock before checking eligibility or touching child tables.

If an append, report or rename commits first, archive preserves the result. If archive commits first, a queued append or report fails the active-project check and a queued rename receives the lifecycle conflict. Archive-versus-restore results follow commit order, and competing archives preserve the first committed timestamp. A report retry still requires an active project even to read an existing receipt. After restoration the same committed ingestion key returns its original receipt without another graph write. Receipt conflict and digest rules are unchanged.

The existing middleware maps provider failures, including MySQL lock timeouts and deadlocks, to sanitized `503` responses. Unexpected failures use generic `500` responses. Cancellation propagates through queries, reads, writes and commit. Disposal releases locks and rolls back unfinished transactions. There are no new automatic mutation retries. A client that loses the response around commit must reconcile persisted state before retrying. No new optimistic token, distributed lock, schema change or history mutation was introduced.

## Verification

The unit cases cover name normalization, owner and project propagation, cancellation and lifecycle outcomes. TestServer cases use real Identity cookie middleware with controlled fixtures to cover request validation, antiforgery, authentication, ownership, no-store, safe failures and read compatibility. The existing live HTTP workflow now exercises rename, archive and restore with two owners. The existing prepared persistence workflow verifies linked configuration, findings, reports, lifecycle and replay data across archive and restoration, and checks writes and receipt recovery after restoration.

The new opt-in MySQL cases coordinate independent contexts and connections with command barriers around the actual locking read. A third connection checks that the server refuses an immediate lock on the same project before the second writer starts. They cover both archive/append and archive/report serialization orders, competing lifecycle commands, rename races, a duplicate-insert rollback followed by archive, and cancellation of a contender after it reaches the locking command. Cancellation coverage does not assert that the server admitted the waiter before the cancellation arrived. The cases verify committed state and related row counts using fresh contexts, clean up in `finally`, and compare all 19 physical table definitions and baseline row counts. [MySQL lock error reference](https://dev.mysql.com/doc/mysql-errors/8.4/en/server-error-reference.html#error_er_lock_nowait)

Neither MySQL test connection setting was available, and Docker access was denied. No live concurrency, HTTP workflow, physical schema/row-count comparison, cleanup or query-plan observation ran here. The previously documented managed-listing plan review remains outstanding.

Added 9 unit cases and 21 integration cases, including 12 opt-in coordination cases. Extended two existing opt-in cases for the HTTP lifecycle and historical graph preservation. No tests were removed. An initial build caught a fixture call to an interface default method through the concrete type, and initial formatting caught a multiline initializer. Both were corrected. The final Release build had zero warnings and errors. Formatting and Git whitespace checks passed. The serial suite passed 383 unit, 277 integration and 36 end-to-end tests, with zero failures and 17 MySQL cases skipped. The test process disabled Windows Event Log output for sandbox permissions.

## SQL integrity

All 11 local scripts under `database/scripts` retained matching before-and-after SHA-256 snapshots. Each remained ignored and Git listed no tracked SQL files.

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

**Acceptance:** Conditionally accepted for the implemented scope, subject to real MySQL concurrency, persistence, historical graph and cleanup verification. Phase 10.4.5 remains open until the lock protocol is demonstrated in the owner's live environment.
