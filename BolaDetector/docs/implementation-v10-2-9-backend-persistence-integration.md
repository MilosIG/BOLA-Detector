# Phase 10.2.9 — Backend persistence integration

The baseline worktree was clean at `323f3de`. The existing 19-table MySQL schema is authoritative. All eleven local SQL scripts, dumps and physical database files stay excluded from Git and GitHub.

## Persistence contracts

| Application port | Infrastructure adapter | Scope |
| --- | --- | --- |
| `IApiProjectReader` | `EfApiProjectReader` | Lists projects belonging to the authenticated Identity caller. |
| `IProjectPersistence` | `EfProjectPersistence` | Creates an owned project and appends a prepared, immutable configuration bundle with its authorization model and optional OpenAPI specification. |
| `IPreparedReportPersistence` | `EfPreparedReportPersistence` | Atomically appends a prepared historical or analysis run and report with new scoped executions, findings, lifecycle histories, assessments, replay artifacts and replay results. Returns a receipt. |

Each contract accepts an owner identifier supplied by a trusted application boundary. The existing authenticated project-list endpoint resolves its owner through the configured Identity claims and rejects a missing owner claim. HTTP callers cannot supply an owner override. New write operations are internal application ports with no HTTP endpoints. Adapter queries scope version lookup and receipts to the project. Prepared runtime references can target rows within the submitted graph only, and FK enforcement provides a second line of defense. Identity configuration and authorization policy development remain separate work.

The aggregate inputs express immutable prepared data using CLR types. Infrastructure copies binary payloads and encodes UUIDs in RFC 4122 byte order. JSON stored in MySQL is validated as an object where required. Input must already be redacted and admitted by its caller, including canonical version JSON and the canonical request digest. The writer validates typed replay artifacts with the existing validator, serializes with the existing canonical writer and hashes the exact bytes separately from the artifact ID. MySQL JSON formatting has no role in artifact integrity. Timestamps must be UTC and aligned to one microsecond. MySQL DATETIME does not retain the time zone.

## Transactions and receipts

The scoped registrations share the existing EF model. Each write gets a fresh context from the scoped factory, so a failed graph cannot contaminate a later operation's tracking state. Version bundle and report writes open short EF transactions that recheck the active project and commit after the entire graph is saved. Disposing an uncommitted transaction rolls back the graph, including failures and cancellation. These operations perform no HTTP or detection execution.

The report receipt is backed by the physical unique project and ingestion-key index. Case and scope are preserved. Same project, key and canonical digest return the committed IDs. The same key with another digest returns an explicit conflict and no IDs. On a duplicate-key exception the writer disposes the failed transaction before querying for the winner with a fresh context. If no matching receipt exists, the integrity error propagates. The digest is supplied by the trusted canonicalization boundary. The current operation creates a fresh run, so assigned IDs do not contribute to the receipt identity. General envelope admission, existing-run attachment, version allocation, reuse of previous occurrences or artifacts, and other business orchestration remain subsequent work.

## Local MySQL verification

Set `BOLA_PERSISTENCE_TEST_CONNECTION` through local secret configuration to explicitly enable writes for tests. The suite requires user `bola`, database `bola`, host `127.0.0.1`, port `3310` and server version 8.4.13 for the write-enabled fixture. Set `BOLA_SCHEMA_READ_CONNECTION` independently to enable the Phase 10.2.8 read-only checks.

Run from `BolaDetector/`.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet test BolaDetector.sln -c Release --no-build
dotnet format BolaDetector.sln --verify-no-changes --no-restore
git diff --check
Remove-Item Env:BOLA_PERSISTENCE_TEST_CONNECTION, Env:BOLA_SCHEMA_READ_CONNECTION -ErrorAction SilentlyContinue
```

The write fixture generates two isolated owners and project UUIDs. It checks for collisions, commits a prepared report graph and materializes the twelve application tables through a fresh context. It exercises owner isolation, scoped version lookup, run associations, cancellation, receipt retries, conflicts and concurrent submissions. A second write attempts to append an existing artifact under a different ingestion key to verify transaction rollback. Cleanup uses an independent timeout and deletes only the reserved fixture scope in reverse FK order. The test checks the users and projects are absent and compares all 19 physical table definitions before and after the run.

| Table materialized | Verified values |
| --- | --- |
| `projects` | RFC 4122 project ID in the owner-filtered reader, microsecond timestamp and null archive time |
| `openapi_specification_versions` | Original binary content and SHA-256 digest |
| `authorization_model_versions` | JSON object semantics and linked version |
| `detection_configuration_versions` | JSON object semantics and version links |
| `detection_runs` | Run ID, exact status and project configuration |
| `scenario_executions` | Run ID and exact operation |
| `findings` | Execution association and original verdict |
| `run_lifecycles` | Nullable cleanup flag and assessment association |
| `detection_reports` | Request digest and synthetic JSON marker |
| `report_assessments` | Report, finding and lifecycle references |
| `replay_artifacts` | Byte-for-byte canonical payload and SHA-256 digest |
| `report_replay_results` | Artifact and original assessment associations and exact outcome |

The MySQL suite passed both the read-only metadata check and the write-enabled fixture. The fixture verified one complete graph across all twelve tables and three additional committed run/report pairs. The failed duplicate-artifact write and the losing concurrent submission left no extra run or report. Both synthetic owners and projects were removed, with matching table definitions and row counts before and after the fixture.

Release built with zero warnings and errors. All 584 NUnit tests passed (358 unit, 190 integration, 36 end-to-end), with zero failures or skips. Existing architecture tests, formatting verification and Git whitespace checks passed. All eleven SQL SHA-256 hashes matched and no SQL scripts are tracked.

## Deferred work

Managed run and project management workflows, end-user authorization policies, report admission and redaction orchestration, general read APIs, and existing-run ingestion remain subsequent phases. The fixture data represents synthetic persistence verification.
