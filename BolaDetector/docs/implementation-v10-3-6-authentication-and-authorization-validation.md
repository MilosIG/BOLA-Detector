# Phase 10.3.6 — Authentication and Authorization Validation

The worktree started clean at `e95caf1` (Implement resource-based authorization). The repository owner reported 626 passing tests with MySQL for Phase 10.3.5. The results below apply to this phase's run and distinguish checks exercised in the sandbox from checks requiring the physical database.

## Endpoint inventory

| Endpoint | Access | Behavior |
| --- | --- | --- |
| `GET /health` | Intentionally public, including over HTTP | Minimal liveness response. It does not query Identity or persistence. |
| `GET /api/auth/antiforgery` | Public over HTTPS | Issues the request token and antiforgery cookie. Response is non-cacheable. Rejects HTTP. |
| `POST /api/auth/register` | Public when enabled, HTTPS and antiforgery | Bounded credentials input. Generic `202` for successful registration and duplicates. Creates an unconfirmed account without a session. |
| `POST /api/auth/login` | Public over HTTPS, antiforgery | Bounded credentials input. Generic `401` for invalid, locked or ineligible accounts. Successful login issues the Identity cookie and returns `204`. |
| `POST /api/auth/logout` | Identity cookie over HTTPS, antiforgery | Clears the browser session cookie and returns `204`. |
| `GET /api/auth/me` | Identity cookie over HTTPS | Reads the authoritative account and returns exactly `id`, `email` and `emailConfirmed`. A missing or invalid identity or account returns `401`. |
| `GET /api/projects` | Identity cookie over HTTPS | Runs one database-filtered collection query for the trusted owner. Invalid caller IDs produce `401`. Successful responses use `Cache-Control: no-store`. |

The Identity application cookie is the default and the only scheme accepted by the protected platform routes. The other registered Identity handlers also use cookies and have no standalone platform login surfaces. The legacy `/auth` group is absent. Authentication precedes authorization. The cookie challenge and permission denial return problem details with `401` and `403` respectively, without HTML redirects. Individual-resource `404` handling is deferred to actual resource routes. It must use the same public response for missing and inaccessible resources. Timing and size remain separate review items.

## Security control coverage

| Control and implementation | Automated evidence | Assessment |
| --- | --- | --- |
| Cookie-only composition, legacy routes, target separation and protected routes | `RegistrationTests`, cookie scheme inventory and protected-route assertions in `CurrentUserTests`, unsafe-route checks in `SessionTests` | Verified in TestServer. |
| Registration enablement, HTTPS, antiforgery, 4 KiB bounded JSON, allowed email, 15–128 Unicode code-point passphrase and address throttling | `RegistrationTests` validation and throttle cases, shared `AuthenticationHttp` input reader | Verified for the implemented checks. The built-in common-password blocklist is small and breach-corpus screening is deferred. |
| Identity hashing, unconfirmed account, normalized username uniqueness, duplicate/race acknowledgement and no implicit login | `RegistrationTests.LiveMySqlCommitsOneAccountPerNormalizedEmailIncludingConcurrentRequests`, session fixture registration | Implemented. Current live verification is open. Account creation and duplicate paths can have different timing despite the shared public response. No role assignment, claim assignment or privileged registration path exists. |
| Login input, antiforgery, HTTPS, limiter and generic failures | Offline `SessionTests` and opt-in login workflow | Transport and throttling verified. Correct passwords, generic store-backed rejections, five-attempt lockout and five-minute lockout duration rely on Identity and live evidence. Fixed-window limits are per process. |
| Confirmation policy, cookie attributes, restart and logout | `SessionTests.LiveMySqlSupportsCookieSessionsLockoutRestartAndVerifiedCleanup` | Implemented. Current live rerun is open. Email confirmation is required unless explicitly allowed in Development. Shared persistent key storage enables cross-instance continuity. |
| Expiry and periodic stamp validation | `CurrentUserTests` deterministic clock and opt-in session test | Verified with controlled cookies and store. Session expiry stays fixed at 30 minutes. The five-minute stamp interval can leave an earlier ticket usable until evaluation. Removing the browser cookie does not revoke saved copies. |
| Current-user identity, authoritative DTO, missing account, opaque IDs and no-store behavior | `CurrentUserTests` including stale email claims, concurrent requests, missing account and request-supplied values | Verified with controlled store. The handler checks account existence immediately. Listing uses the trusted ticket ID and periodic stamp validation. |
| Reusable project ownership requirement, archive handling and operation allowlist | `ProjectAuthorizationTests`, opt-in EF and real Identity principal cases in `MySqlPersistenceTests` | Handler matrix verified with a controlled scoped reader. Physical ownership and archive evidence remains open for this phase. The public collection uses its original scoped query. |
| Safe failure responses and project caching | New failure cases and existing collection case in `CurrentUserTests` | Verified in TestServer. The error boundary covers pre-response errors during authentication and endpoint execution. |
| Ownership, version and report scope, archive guards, rollback and idempotency | `DatabaseFirstModelTests`, `MySqlPersistenceTests`, Read/CRUD regressions | Mapping and available regressions run locally. Physical keys, cross-scope writes, rollback and concurrent receipts require the opt-in suite. |
| Architecture and request lifetime | Compiled and declared dependency rules in `DependencyRulesTests` and review of API DI registrations | Verified. Domain and Application remain framework-independent. Infrastructure has no HttpContext dependency. The platform handler and current-user service are scoped. Singleton throttles store bounded counters. The detection oracle is separate. |
| Browser deployment controls, production delivery and global logout | Configuration and route inventory | HTTPS termination, trusted proxies, protected key storage and browser integration are deployment prerequisites. Email delivery, distributed throttles and immediate global revocation are deferred. Bearer and external sign-in are outside scope. |

## Project authorization matrix

| Caller and resource | Read | Append |
| --- | --- | --- |
| Owner, active project | Allow | Allow |
| Owner, archived project | Allow | Deny |
| Authenticated non-owner | Deny | Deny |
| Unauthenticated caller | Deny | Deny |
| Missing project | Deny | Deny |
| Invalid identity | Deny | Deny |

The handler rejects unsupported operations before querying. Its scoped adapter filters by project UUID and the ID from the configured Identity claim. The public collection remains database-filtered without per-project handler calls. There is no administrator override or alternate ownership channel.

## Identity IDs and MySQL collation

The checked-in EF mapping and local schema definitions put the Identity primary key and the project owner FK under `utf8mb4_0900_ai_ci`. The database considers case and accent variants equal. Its primary key prevents two accounts from coexisting in that equivalence class. The restrictive FK and owner predicates use the same equality. A project owner value entered by a trusted database operator may be collation-equivalent to the account's exact ID. Both database queries still point to the same account class.

Registration uses Identity's generated ID and does not accept one from HTTP. Login loads the persisted account before signing the application cookie. The Identity principal factory emits the persisted canonical ID. The resolver preserves the trusted string without case conversion. `/me` checks exact ordinal equality after its Identity lookup. Project reads and writes use database equality. A manually constructed alias principal could therefore behave differently on these paths. Source review found no supported path that issues such a principal or lets the caller select its ID. Database imports and future principal issuers must preserve canonical stored IDs. Collation alone did not establish an authorization defect.

The extended live fixture queries one synthetic owner by uppercase and accent aliases, checks that Identity resolves the same persisted account and that its real principal carries the canonical ID, and checks that the same alias remains outside the other project's scope. The live schema test independently compares physical columns, collations, unique keys and foreign keys with EF. Those checks were unavailable in this run.

## Integrated workflow and persistence

The existing session fixture covers two registrations, login and cookie issuance, authoritative current-user reads, owner-isolated collections, logout and later rejection. The persistence fixture uses two database-backed Identity principals and exercises owner and non-owner decisions, archive restrictions, cross-project configuration references, report graph validation, rolled-back writes and concurrent receipts. The existing fixtures cover complementary parts of the workflow without adding public management routes. No integrated live steps ran in this sandbox.

Project creation checks the account and relies on the restrictive owner FK. Version and report appends check ownership and active state inside their write transaction. Historical and analysis runs, findings, lifecycle histories, reports, assessments, replay artifacts and replay results use scoped keys and graph validation. The duplicate receipt path rechecks ownership after rollback. There are no current public archive or transfer writers that can race these checks. Phase 10.4 and subsequent phases must validate the actual parent keys and owner, give missing and inaccessible resources equivalent responses, and coordinate authorization with any concurrent owner or archive changes. Framework decisions remain separate from transactional validation.

## Findings and corrections

| Finding | Impact and action |
| --- | --- |
| Exception disclosure on project reads and pre-handler stamp validation | Confirmed, medium in Development if exposed. Provider failures could escape the existing endpoint catches and reach the developer exception response. The API boundary now returns generic `503` problem details for known persistence failures and `500` for unexpected pre-response errors. HTTP request errors retain their client status. Responses are non-cacheable. The boundary logs exception type and request trace ID without passing exception text to the logger. |
| Successful project responses lacked an explicit no-store directive | Confirmed, low risk on shared clients or intermediary configurations. The authenticated collection now sets `Cache-Control: no-store`, covered by the existing collection test. |
| Deployment and residual risk | Production delivery, trusted TLS termination, external key storage with access controls and encryption at rest, shared keys only among intended instances, and provider/proxy logging policy remain deployment prerequisites. The application uses a Data Protection discriminator and an optional absolute key directory. The directory must be protected and outside the checkout by deployment configuration. Rate limits are local, logout clears a browser cookie, and the small app blocklist and timing differences limit account-enumeration and password defenses. Source review found no app-level logging of credentials or EF sensitive-data logging. Infrastructure logging and reverse-proxy settings require deployment review. |

HTTP concerns remain in the API and EF lookups remain in Infrastructure. The error boundary centralizes response sanitization while existing endpoint-specific `503` responses retain their contracts. No schema change, new identity mechanism, project management route, or detection-engine change was required.

Authentication checks the HTTPS scheme seen by ASP.NET Core. Throttles use the connection's remote address. This application does not enable forwarded-header middleware. Any proxy deployment needs a trusted configuration that preserves those inputs. `Session:KeyRingPath` checks that a configured path is absolute. Filesystem protection, encryption at rest, and keeping keys outside the checkout depend on deployment. Discriminator configuration was reviewed in source. Production proxy behavior and cross-application key isolation were not exercised in this sandbox.

## Live acceptance and repository integrity

The Release build completed with zero warnings and errors. Formatting and Git whitespace checks passed. The serial Release suite ran with Windows Event Log output disabled for the test process under sandbox permissions. It passed 359 unit, 231 integration and 36 end-to-end tests. Four opt-in integration cases were skipped, for 626 passed, zero failed and 630 total cases. The run includes the architecture and Read/CRUD regressions.

Four cases were added, seven existing cases were extended, and none were removed. New cases verify the registered cookie schemes and rejection of bearer and target credentials, plus safe responses for project persistence failure, stamp validation failure and unexpected pre-response failures. Existing cases now verify project no-store behavior, both operations on denied callers, and MySQL identifier aliases.

Neither `BOLA_SCHEMA_READ_CONNECTION` nor `BOLA_PERSISTENCE_TEST_CONNECTION` was available, and this sandbox could not access the Docker engine. Physical account, collation, ownership, archive, rollback, cleanup and schema comparisons remain outstanding. No live fixtures were written. The opt-in fixtures keep cleanup in `finally`, use fresh contexts for lookup after deletion, and compare table definitions and row counts where those fixtures take a database snapshot.

The following SHA-256 values cover all 11 local scripts in `database/scripts`. Git exclusion and the hash snapshot were checked before and after implementation. No SQL scripts are tracked.

| File | SHA-256 |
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

**Acceptance:** Conditionally accepted for the implemented local backend scope, subject to the outstanding live MySQL evidence. Phase 10.3 as a whole has the same condition. Phase 10.4 readiness depends on confirming the physical schema, identifier comparison, integrated workflow and fixture cleanup in the owner's environment. Production deployment has separate prerequisites.
