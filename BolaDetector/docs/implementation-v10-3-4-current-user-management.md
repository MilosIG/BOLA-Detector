# Phase 10.3.4 — Current User Management

Implementation began from a clean worktree at `953da0d` (Implement secure login and session management).

## Identity and ownership

`CurrentPlatformUser` is a stateless API service registered per request. It reads the configured Identity user ID claim from the authenticated primary identity. The resolver requires exactly one claim with a nonblank string key, within the existing key length and without control characters. It preserves the opaque string, including non-GUID keys. Request bodies, query strings, routes and headers, including the detection target's `X-Test-User`, carry no platform identity authority.

`GET /api/auth/me` and `GET /api/projects` explicitly require the Identity application cookie and share ID resolution. Project listing passes that ID through the existing owner-scoped reader contract to the existing EF query. Project access continues to rely on the cookie's periodic account validation. The current-user endpoint additionally checks the account on every request because it needs current profile fields.

Identity resolution and the response DTO live in the API because both consumers are HTTP endpoints. Application and persistence continue to take explicit trusted IDs. The resolver holds no mutable identity state across concurrent requests.

## HTTP contract

Send `GET /api/auth/me` over HTTPS with the existing Identity application cookie. A request needs no body, owner parameter or antiforgery token. The existing unsafe authentication endpoints continue to require antiforgery protection.

| Status | Response |
| --- | --- |
| `200 OK` | JSON with exactly `id` (string), `email` (string or null) and `emailConfirmed` (boolean). |
| `401 Unauthorized` | Problem details with `code: authentication_required` for a missing, rejected, or expired session, a malformed identifier, or a missing account. The HTTPS policy rejects a cookie submitted over HTTP, which produces the same challenge. |
| `503 Service Unavailable` | Problem details with `code: current_user_unavailable` when the account lookup hits a handled persistence failure. |

The handler sets `Cache-Control: no-store`. The cookie challenge and access-denied events also set it and return problem details without redirects. The Identity lookup supplies the current email and confirmation flag even when the ticket contains stale claims. An explicit projection excludes hashes, stamps, credentials, tokens, recovery codes, roles, lockout counters and other persistence fields. The handler performs a read. The cookie middleware retains responsibility for normal stamp validation and cookie handling.

At frontend startup, request this endpoint using the same-origin session cookie. Initialize signed-in state from `200`, signed-out state from `401`, and an unavailable state from a transient failure. Registration leaves the browser signed out. The frontend can repeat the request after login or logout to recover the current state.

## Session boundaries and deferred work

The fixed 30-minute expiry and five-minute security stamp validation policy still apply. A stamp change takes effect when the middleware evaluates the stamp. Ordinary logout clears the browser cookie, and a previously copied ticket can survive ordinary logout until expiry or stamp rejection. The fresh account read makes a deleted account ineligible for `/api/auth/me` even before the next stamp check.

Profile, email and password changes, recovery and confirmation delivery, account deletion, administration, roles, sharing, organization membership, new project endpoints, bearer authentication and frontend implementation remain deferred. Resource-based authorization and its broader acceptance belong to Phases 10.3.5 and 10.3.6.

## Verification

Nine new integration cases cover anonymous and insecure requests, malformed identifiers, the configured claim type, opaque string IDs, authoritative email and confirmation, field allowlisting, cache controls, concurrent user isolation, request-supplied identifiers, missing accounts, expiry and stamp evaluation. One existing opt-in MySQL case now checks `/me` after registration, login, logout, stamp invalidation, expiry and deletion. It uses synthetic fixtures and verifies cleanup through a fresh context, then compares all 19 table definitions and row counts.

The Release build completed with zero warnings and errors. Formatting and Git whitespace checks passed. The complete Release suite ran serially with `Logging__EventLog__LogLevel__Default=None` for the test process because Windows Event Log writes were denied in the sandbox. The run passed 358 unit, 217 integration and 36 end-to-end tests, for 611 passing and four opt-in integration cases skipped. Unit and end-to-end results include the architecture and existing Read/CRUD regression checks.

Live MySQL verification was unavailable. The opt-in connection setting was absent and the existing Docker engine was unavailable. No live fixture cleanup or physical table comparison was performed.

## Local SQL script integrity

The table records the before and after SHA-256 values for the 11 local files under `database/scripts`. Each value matched. Git reported all 11 scripts as ignored through `git check-ignore` and returned an empty tracked list for `git ls-files -- "*.sql"`.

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
