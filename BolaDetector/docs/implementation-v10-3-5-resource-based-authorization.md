# Phase 10.3.5 — Resource-Based Authorization

Implementation began from a clean worktree at `6b29c05` (Implement secure current user management).

## Framework authorization and the ownership boundary

`ProjectOwnerRequirement` is evaluated by the scoped `ProjectOwnerHandler` through ASP.NET Core's `IAuthorizationService`. The handler requires an Identity application principal and uses `CurrentPlatformUser` to resolve the configured ID claim. The typed `ProjectAccess` selector carries a project UUID, operation and cancellation token. It carries no owner or archive data. An invalid selector, an unsupported operation, missing authentication or an invalid caller ID cannot satisfy the requirement. The handler keeps no decision state between requests.

Future HTTP callers must require the Identity application cookie at the endpoint and pass the resulting authenticated principal to the handler. The handler's authentication-type check relies on that trusted middleware input.

The API passes the trusted opaque owner ID to the framework-independent `IProjectAccessReader`. The EF adapter performs one no-tracking query by both project ID and persisted owner ID, projecting only the archive flag and returning the resolved project identity. A missing project and a project in another owner's scope both yield no metadata. Project keys preserve the existing 16-byte UUID representation. Owner matching uses MySQL equality on `projects.owner_user_id`, whose `utf8mb4_0900_ai_ci` collation is case- and accent-insensitive and matches the Identity FK's collation. The same database predicate serves the collection and the individual lookup. Consequently two strings that are equivalent under this collation are subject to the same database ownership scope. The trusted cookie supplies the Identity ID and there is no application-side case conversion or secondary comparison.

`Read` permits an owner to read project metadata regardless of archive state, matching the existing collection's visibility. `Append` requires an active project, matching the existing configuration and report append restrictions. Neither operation is a grant for an unspecified operation. The handler and persistence contracts stay independent of the detection engine's authorization model.

## Existing endpoints and response policy

`GET /api/projects` is the only public platform resource endpoint. It retains its single owner-scoped collection query. The individual-project handler is registered and exercised through the framework in tests. There is no public individual-project route in this phase. `GET /api/auth/me` and `POST /api/auth/logout` remain session endpoints.

| Status | Policy |
| --- | --- |
| `401` | Challenge a missing or invalid session. The collection now also challenges a cookie principal that lacks a valid configured ID. |
| `403` | Use for a valid authenticated caller denied by a non-resource permission where disclosure is acceptable. |
| `404` | For future individual resource routes, use the same public response for nonexistent and inaccessible projects. Omit ownership and internal denial details. |

The cookie handler returns problem details without HTML or redirects. HTTPS validation and antiforgery protections continue through the existing session configuration. Uniform resource responses reduce direct existence disclosure. Timing, response sizes and access patterns can still differ and require verification when individual routes are introduced.

## Persistence safeguards

Project creation checks for the trusted account and uses the restrictive owner foreign key. Version appends check both ownership and active archive state inside the write transaction. Report append applies that same guard before receipt lookup and validates configuration within the project. After a duplicate-key rollback, the receipt retry uses a fresh context and rechecks project ownership.

Historical and analysis runs, reports and their related rows carry the same trusted project and run keys. Graph validation and composite foreign keys constrain references between findings, executions, lifecycle histories, assessments, replay artifacts and replay results. The framework decision is advisory to a caller of the write port. Persistence derives the write scope again and applies its checks inside its own transaction. Current public routes cannot transfer project ownership or change archive state. If future writers can change those fields concurrently, the write path must coordinate authorization and the state change through locking or a conditional write. An earlier authorization result cannot substitute for that coordination.

## Future project-scoped access

Use the persisted relationship to the authenticated owner's project in every resource access path. Specification, authorization-model and configuration versions use the project and version key. Configuration references to model and specification versions must stay in the same project. Runs use the project/run key. Executions, findings and lifecycle histories add their actual run and, where present, execution parent. Reports and assessments carry their actual project/run/report ancestry. Replay artifacts use the project/artifact key. Replay results must also verify the report and any referenced assessment or artifact in their respective scopes. Composite keys and FKs enforce associations while owner-scoped reads and writes enforce access.

The individual HTTP routes, resource-specific response mapping and nested handlers described here belong to later backend phases. Project CRUD, sharing, roles, organization membership, administration, detection management routes and frontend work remain deferred. Phase 10.3.6 remains open.

## Verification

Ten new integration cases exercise the registered framework handler with a controlled owner-scoped reader. They cover the owner, other owner, missing project, caller identity and target identity rejection, unsupported and malformed resources, archive state and cancellation forwarding. A new compiled-reference test checks that Infrastructure excludes HTTP and authorization-framework dependencies. Four existing invalid-ID endpoint cases now assert the `401` challenge. The existing opt-in persistence case adds actual Identity principals, authoritative EF access decisions, archive and cross-owner write regressions, and fresh-context cleanup.

The Release build completed with zero warnings and errors. Formatting and Git whitespace checks passed. The completed serial Release suite passed 359 unit, 227 integration and 36 end-to-end tests, for 622 passing, zero failed and four opt-in integration cases skipped. The test process disabled Windows Event Log output to accommodate sandbox permissions. The run includes the existing architecture and Read/CRUD regression checks.

### Live MySQL fixture correction

Independent live verification passed 625 tests and failed `PreparedGraphRoundTripsWithIsolationRollbackAndConcurrentReceipts` during Identity principal creation. The test inserted two Identity users with explicit IDs through EF and left `UserName` null. The framework creates the username claim unconditionally, so `Claim` rejected its null value before authorization ran. The concrete `IdentityUser` constructor already initializes the security stamp. The factory treats an absent email as optional. Production registration supplies the username when it creates the account through `UserManager`. [ASP.NET Core claims factory](https://github.com/dotnet/aspnetcore/blob/v8.0.11/src/Identity/Extensions.Core/src/UserClaimsPrincipalFactory.cs) · [IdentityUser constructors](https://github.com/dotnet/aspnetcore/blob/v8.0.11/src/Identity/Extensions.Stores/src/IdentityUser.cs)

The fixture now uses Identity's username constructor and sets the normalized usernames alongside the existing opaque IDs. It still inserts both users in one save and builds both principals through the real factory. Owner, non-owner, missing-project, archive, and persistence assertions remain in place.

The failing run reported cleanup operations. The test's `finally` attempts cleanup for both fixtures, verifies account and project absence with fresh contexts after commit, and compares all 19 table definitions and row counts against the baseline. The sandbox lacked the opt-in connection and could not access the Docker engine. A live rerun is still required to verify the correction and confirm cleanup and schema preservation from the recorded assertions.

After the correction, the Release build and formatting verification passed with zero build warnings and errors. The serial suite passed 359 unit, 227 integration and 36 end-to-end tests, with four opt-in MySQL cases skipped. The hashes and Git exclusion status of all 11 local SQL scripts matched their pre-correction values.

## Local SQL integrity

The 11 local files under `database/scripts` retained the following SHA-256 hashes before and after implementation. `git check-ignore` listed all 11, and `git ls-files -- "*.sql"` returned an empty set.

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
