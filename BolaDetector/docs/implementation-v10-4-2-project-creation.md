# Phase 10.4.2 — Project Creation

Implementation started from a clean worktree at `e99feff` (Define project management architecture and API design). The approved project management architecture, API contract, authorization matrix and implementation report were reviewed alongside the architecture rules, compliance checklist, glossary, Database First design, ingestion contract, and Phases 10.2.9 and 10.3.6.

Source review covered the project reader and access reader, scoped project persistence port and EF adapter, entity and owner FK, project endpoints, current-user resolver, error middleware, shared antiforgery helpers, and the existing session, project-authorization and persistence tests.

## HTTP contract

`POST /api/projects` accepts a UTF-8 `application/json` object with exactly one string property named `name`. The endpoint rejects unknown or duplicate fields, nulls, malformed text, non-object payloads and missing bodies. The 4 KiB limit applies to declared-length and streamed requests. Query parameters and headers carry no ownership authority.

The name is trimmed, then validated as nonblank Unicode text without control characters and with a maximum of 160 UTF-16 code units. This matches the existing application limit and fits the MySQL `VARCHAR(160)` column. The endpoint does not truncate names and allows duplicates. For example, `{"name":"  Education Center API  "}` persists `Education Center API`.

The caller needs the Identity application cookie over HTTPS and a valid antiforgery cookie and `X-CSRF-TOKEN` from `GET /api/auth/antiforgery` after login. The endpoint uses the configured trusted Identity claim and passes its opaque string to the use case. No existing-project authorization is needed for the new workspace. The existing persistence port verifies account existence, and the restrictive owner FK protects the insert if the account vanishes after that check.

On success, return `201 Created` with exactly `id`, `name`, `createdAt` and `archivedAt`. The ID is a nonempty server-generated UUID. The timestamp is UTC with microsecond precision, and `archivedAt` is null. The response uses `Cache-Control: no-store`. Phase 10.4.1 specifies omitting `Location` until a detail route exists in Phase 10.4.3. The successful operation inserts one active project and creates no version, run, report, replay or account records.

| Status | Code and behavior |
| --- | --- |
| `400` | `invalid_request`, `invalid_antiforgery` or `https_required` when the HTTP handler is reached. |
| `401` | `authentication_required` for an absent, rejected or malformed session or unavailable caller account. Cookie middleware challenges HTTP cookie requests before the endpoint. |
| `413` | `body_too_large` for more than 4 KiB of request content. |
| `415` | `unsupported_media_type` for an unsupported request content type or charset. |
| `503` | `platform_unavailable` for other handled persistence failures through the platform error middleware. |
| `500` | `internal_error` for unexpected pre-response failures. |

Problems are non-cacheable and omit exception data. Invalid input never invokes the write port. Cancellation propagates to persistence and returns no successful creation before the insert completes.

## Layer boundaries and compatibility

`ProjectName` owns reusable name normalization. Application's `CreateProject` validates trusted caller input, creates the UUID, obtains time through the existing .NET `TimeProvider` abstraction, and truncates once to the precision of `DATETIME(6)`. It provides the same metadata to the existing `IProjectPersistence` port and to the typed result, after the insert succeeds. API DTOs stay separate from EF entities. Identity ID shape validation is shared between current-user resolution and the use case. Its previous opaque-string and comparison behavior is preserved.

Infrastructure writes a single row and stores the UUID as RFC 4122 bytes. It maps the specific owner-FK insert race to the existing unavailable-caller result. The current internal create contract and existing version and prepared-report paths are retained. Project collection results remain the legacy array, and newly created projects appear only in their owner’s collection. Existing authentication and health endpoints retain their contracts. Archive and append coordination stays in Phase 10.4.4.

Project creation has no storage-backed idempotency key or automatic retry. Sending the same command again can create another project, even with the same name. A client that loses a response after a successful database commit must reconcile the outcome before resending.

## Test and live acceptance

Unit cases cover the normalized Unicode boundary, whitespace and control characters, excessive UTF-16 length, unpaired surrogates, invalid owner IDs, cancellation, metadata and token propagation, and a failed write without retry. API cases use real cookie middleware with synthetic protected tickets and controlled persistence. They cover antiforgery, HTTP and authentication challenges, overposting, payload/content limits, safe failures, result shape and unchanged collection serialization.

The Release build completed with zero warnings and errors. Formatting and Git whitespace checks passed. The serial full suite passed 367 unit, 248 integration and 36 end-to-end tests. Five integration cases requiring MySQL were skipped, yielding 651 passed, zero failed and 656 total. The test process disabled Windows Event Log output under sandbox permissions. Added eight unit and 18 integration cases, including one new opt-in MySQL case. No existing cases were changed or removed. Two existing fixtures made their shared helpers accessible to the new tests.

The new opt-in workflow uses the existing registration, login, antiforgery, collection and cleanup helpers. It creates three projects across two real Identity accounts, verifies duplicate names, persisted ownership, physical UUID byte order, the UTC timestamp and null archive state in a fresh context, and checks that an overposted request added no project. Cleanup runs in `finally` and resolves keys from the isolated synthetic accounts so that a failed response check cannot hide a created row. It verifies absence through a fresh context and compares all 19 table definitions and row counts. Both MySQL connection settings were unavailable in the sandbox, and Docker access was denied. No live fixtures were created, and physical cleanup and schema preservation remain to be verified by the opt-in run.

## Local SQL integrity

The SHA-256 snapshots before and after implementation matched for all 11 local files under `database/scripts`. `git check-ignore` listed every script. `git ls-files -- "*.sql"` returned no tracked scripts.

| Script | SHA-256 before and after |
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

**Acceptance:** Conditionally accepted for the implemented scope, subject to the live MySQL round trip, fixture cleanup and physical table comparison. Phase 10.4.3 remains open. The implementation follows the Phase 10.4.1 design, including the temporary omission of `Location`.
