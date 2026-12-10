# Phase 10.4.3 — Project Listing and Details

The worktree started clean at `c448b15` (Implement secure project creation). The repository owner independently verified the preceding 656-test baseline with live MySQL. This report distinguishes that prior baseline from the current phase's verification.

## Review

Reviewed AGENTS.md, the architecture rules and compliance checklist, domain glossary, Database First design and ingestion contract, Phase 10.2.9 persistence, Phases 10.3.5 and 10.3.6 authorization, the Phase 10.4.1 design documents and Phase 10.4.2 implementation. Source review covered `ApiProject`, `IApiProjectReader`, `EfApiProjectReader`, `IProjectAccessReader`, `IProjectPersistence`, `EfProjectPersistence`, `ProjectOwnerRequirement`, `ProjectOwnerHandler`, `CurrentPlatformUser`, `PlatformUserId`, project routes and creation, `CreateProject`, `ProjectName`, platform errors, DI and the EF mapping. Test review covered current user, session, project creation and authorization, Database First and persistence fixtures.

## Collection contract

The legacy `GET /api/projects` without `view` still returns a bare array with `id`, `name`, `baseUrl` and `openApiDocument`. It preserves the empty placeholders, archive visibility, owner predicate and unspecified ordering. Legacy callers retain the original response even if they supply query values other than `view`.

`GET /api/projects?view=managed` returns `{"items":[...],"nextCursor":null}`. Item fields are `id`, `name`, `createdAt` and nullable `archivedAt`. The only managed parameters are `view`, `state` (`all`, `active`, or `archived`), `limit` (1–100), and optional `cursor`. Defaults are all states and 25 items. Query keys follow ASP.NET Core's case-insensitive matching. Values are exact. Duplicate keys, unknown keys, an unknown view, malformed or overflowing limits, and invalid or mismatched cursors produce `400 invalid_request`. Name search, custom sorting, offsets and counts were outside the approved initial contract.

Ordering is descending `created_at`, then descending RFC 4122 UUID bytes. The versioned opaque base64url cursor combines the filter and last returned timestamp/UUID. It is validated for shape, format version, state, UUID and UTC microsecond timestamp. It can be reused at a different page size. Every query applies the current trusted owner regardless of token origin. On an unchanged dataset the exclusive boundary produces stable pages and the one-row lookahead sets `nextCursor` only when another row is available. Empty pages have empty `items` and a null cursor. Requests are ordinary reads. Project creation and archive changes between pages can affect membership.

## Details and creation location

`GET /api/projects/{projectId}` requires the Identity application cookie over HTTPS. ID selectors must be nonempty UUIDs in the standard hyphenated format. The endpoint passes a request-local detail selector to the existing Read requirement and handler. For this selector the handler reads projected metadata by both trusted owner and project ID once. It makes that metadata available to the endpoint only on success. Existing metadata-only handlers retain their narrower lookup and archive semantics. Both active and archived projects are readable by the owner. Other owners, missing projects and invalid selectors share `404 project_not_found`. No second unrestricted read occurs.

The detail contract matches the managed item and uses UTC for both timestamps. It carries no owner ID, internal binary ID or child content. Safe GETs need no antiforgery token. Existing cookie challenges supply the generic `401`; provider failures use the existing sanitized error middleware. Successful reads and problems use no-store.

`POST /api/projects` still returns `201` and the creation DTO. It now uses the named details route to generate the relative `Location` path. The existing creation test follows that URI as the owner and checks denial for a different owner. Creation rules and the retry contract remain unchanged.

## Database and architectural decisions

The EF reader applies a database-side owner predicate, archive filter, ordering and bounded take before materialization. It uses no-tracking projections, one query per page, no count, no per-project authorization checks and no read transaction. Continuation uses a fixed, parameterized EF SQL fragment for the binary UUID comparison, composed with the owner-filtered query. No caller query values become SQL identifiers or syntax.

The mapped index and local physical schema definition agree on `ix_projects_owner_archive_created (owner_user_id, archived_at, created_at, project_id)`. The owner prefix and active equality support narrowing the data read. An all-state query or a non-null archive range may require a sort because the archive column precedes creation and UUID. The existing schema does not ensure a particular plan for small fixtures. The opt-in test reports representative `EXPLAIN` observations for all projects, active and archived filters, and a continuation. Neither the physical index nor query plans could be checked in this sandbox.

Application exposes a typed page query and result and an explicit owner-scoped port. EF owns the database query. API owns query decoding, response DTOs, route generation and policy integration. The only request-local detail state belongs to the authorization selector. No new global identity state, persistence schema changes or Phase 10.4.4 write coordination were introduced.

## Verification and live acceptance

Unit coverage exercises default and invalid page queries, scope and cancellation, lookahead and persistence failures. TestServer cases use the real Identity cookie middleware with synthetic protected tickets and a controlled reader. They check managed opt-in, invalid queries, bounded page results, filter-bound cursors, empty and out-of-scope results, archive visibility, uniform missing-resource responses, no-store and safe errors. The creation case now verifies `Location` and follows it, while keeping its legacy collection assertions.

Added 7 unit cases and 20 integration cases. Two existing integration cases were extended, the creation contract case and the opt-in MySQL creation workflow. No cases were removed. The Release build completed with zero warnings and errors. Formatting and Git whitespace checks passed. The serial full suite passed 374 unit, 268 integration and 36 end-to-end tests, for 678 passing, zero failing and five opt-in MySQL cases skipped. The test process disabled Windows Event Log output under sandbox permissions.

The existing opt-in creation workflow now checks details and UUID tie-breaking with two real Identity accounts, same-name and same-time fixtures, Unicode and physical collation comparison, archive state prepared directly within the fixture scope, both owners' pages, repeatable boundaries, and inaccessible and missing details. It still cleans up in `finally`, verifies absence with fresh contexts and compares 19 table definitions and row counts. Neither MySQL environment setting was present and Docker access was denied. No live fixtures, cleanup assertions, physical schema comparisons or query-plan observations ran here.

## Local SQL integrity

All 11 local scripts under `database/scripts` retained their before-and-after SHA-256 hashes. Git continued to ignore all 11, and `git ls-files -- "*.sql"` returned no tracked scripts.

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

**Acceptance:** Conditionally accepted for the implemented scope, subject to the live MySQL read, query-plan and cleanup checks. Phase 10.4.4 remains open. No archive or restore endpoints, version management, or frontend features were added.
