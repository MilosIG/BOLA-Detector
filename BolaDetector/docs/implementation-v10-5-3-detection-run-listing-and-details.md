# Phase 10.5.3 — Detection Run Listing & Details

The worktree started clean on `main` at `772ce29` (Implement secure detection run creation). The independently verified previous release had 819 passes (415 unit, 368 integration and 36 end-to-end), zero failures and zero skips. This is historical evidence.

Reviewed the repository instructions, run design and phase 10.5.2, project and configuration query precedents, cookie and project access handlers, the run/configuration Database First mappings, and the submission, architecture and persistence tests.

## API contract

`GET /api/projects/{projectId}/detection-runs` returns `200` with `{"items":[],"nextCursor":null}` when no managed runs match. `GET /api/projects/{projectId}/detection-runs/{runId}` returns `200` with the same safe metadata used in the list and creation receipt. The creation `Location` now points to the named GET item route.

```json
{
  "projectId": "e9a40dd8-6a50-4d16-b67a-67134494840f",
  "runId": "2158914c-7168-4954-85f5-3af6eb8f9b02",
  "kind": "managed",
  "status": "submitted",
  "configurationVersion": 3,
  "authorizationModelVersion": 2,
  "openApiSpecificationVersion": null,
  "createdAt": "2026-12-11T10:15:00Z",
  "startedAt": null,
  "finishedAt": null
}
```

Lists accept `limit` 1–100 (default 25), optional exact lowercase managed `status`, positive UInt32 `configurationVersion` and `cursor`. Duplicate or unknown keys, out-of-range or malformed values, malformed cursors and reused cursors with different project or filters return `400 invalid_request`. The opaque, canonical base64url cursor carries a version, project, filters and the last returned UTC timestamp and binary UUID. It is an exclusive boundary ordered by `created_at DESC, run_id DESC`. Limit may change across pages. The cursor grants no authority and pages do not promise a snapshot. A lookahead row determines continuation.

Both GETs use the Identity cookie, trusted owner identity, HTTPS and no-store. They accept active and archived projects without antiforgery. Missing, malformed or inaccessible projects return `404 project_not_found`. Within an owned project, missing, malformed, cross-project, historical and analysis item selectors share `404 run_not_found`. Managed rows without configuration are outside the managed public projection. Existing middleware sanitizes provider and unexpected errors. The metadata excludes configuration JSON, credentials, protected responses, evidence and findings.

## Architecture and database

`ReadDetectionRuns` delegates to `IDetectionRunReader`, validates scope and cancellation, and returns a continuation only when another row exists. The API decodes cursors and keeps HTTP concerns out of Application. The existing public receipt shape is shared as `SubmittedDetectionRun`. `EfDetectionRunReader` uses a scoped context, no tracking and SQL predicates for ownership, project, run kind, filters and exact keys. The parameterized seek follows the existing binary UUID project-list pattern. The composite navigation resolves dependency version metadata from the immutable configuration actually referenced by the run. UTC kinds are restored after materialization and nullable times stay nullable. Each request performs project authorization and one bounded metadata query, with no per-row lookups, transaction, lock or writes.

The physical mapping is unchanged. No migrations, runtime execution, workers, lifecycle updates, cancellation endpoints, finding or evidence retrieval were introduced.

## Files and coverage

| Area | Added | Updated |
| --- | --- | --- |
| API | `DetectionRunReadEndpoints.cs`, `DetectionRunPageQuery.cs` | `DetectionRunCreationEndpoint.cs`, `ProjectEndpoints.cs`, `Program.cs` |
| Application | `ReadDetectionRuns.cs` | |
| Infrastructure | `EfDetectionRunReader.cs` | `PersistenceServiceCollectionExtensions.cs` |
| Tests | `ReadDetectionRunsTests.cs` | `DetectionRunCreationTests.cs`, `MySqlDetectionRunCreationTests.cs` |
| Documentation | This report | `README.md`, run API contract, architecture and authorization matrix |

The HTTP suite covers the creation receipt followed by GET, status/version filtering, cross-project and filter-bound cursors, duplicate and invalid query parameters, empty collections, archived reads, owner/anonymous/HTTPS boundaries and safe provider errors. Application tests cover trusted delegation, cancellation and continuation. Existing opt-in submission cases additionally exercise the real read queries, archived reads, binary UUID ties, scoped historical and analysis exclusion, preservation of the earlier configuration after a newer version is written, status, UTC timestamps, no tracking and synthetic cleanup. The live fixture seeds a terminal row directly for timestamp coverage. The application remains read-only.

## Verification

Release solution build passed with zero warnings and errors. The complete suite with serialized MSBuild scheduling, the 28-case focused HTTP suite, formatting and Git's whitespace check all passed. Git printed LF/CRLF notices. There are ten modified tracked files, six new files, no removed files and no staged changes. The phase adds 12 cases (2 unit and 10 HTTP), updates one existing HTTP case and extends five existing parameterized MySQL cases. No tests were removed.

| Release suite | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| Unit | 417 | 0 | 0 | 417 |
| Integration | 330 | 0 | 48 | 378 |
| End-to-end | 36 | 0 | 0 | 36 |
| **Total** | **783** | **0** | **48** | **831** |

## SQL preservation and live limitations

All 11 local SQL files remain ignored, no SQL is tracked and their SHA-256 hashes match the pre-edit values. No staging, commit, push or database change was made.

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

The live test opt-in variables are absent in this environment. Skipped cases are the 43 existing schema, project, Identity, OpenAPI, model, configuration and prepared graph cases [listed in the Phase 10.4.8 report](implementation-v10-4-8-project-management-validation.md#mysql-and-database-first) plus the five `ManagedRunSubmissionSharesProjectLockAndCommitsOnlyTheRun` cases (both archive orders, concurrent submissions, waiting cancellation, and configuration creation racing with submission). The latter now also validate read projections. Physical comparisons across all 19 tables and live fixture cleanup were not executed. Independent verification should run the full suite with `BOLA_SCHEMA_READ_CONNECTION` and `BOLA_PERSISTENCE_TEST_CONNECTION` available, including the before/after schema and row-count agreements.

**Acceptance is conditional on live MySQL verification.** Lifecycle work remains outside this phase.
