# Phase 10.4.1 — Project Management Architecture and API Design

The worktree started clean at `818f3ac` (Complete authentication and authorization validation). The repository owner reported the accepted local backend baseline of 359 unit, 235 integration and 36 end-to-end tests, with all 630 passing against the available MySQL configuration. Production deployment prerequisites remain open from Phase 10.3.

## Review and decisions

Reviewed the repository instructions, architecture rules and compliance checklist, domain glossary, Database First design and ER model, ingestion contract, reverse engineering and persistence reports, authentication architecture and audit, and Phase 10.3.5 and 10.3.6 reports. Checked the source for these areas:

- Project representation, access and writes in `ApiProject`, `IApiProjectReader`, `IProjectAccessReader`, `IProjectPersistence`, `PreparedProjectVersions`, `EfApiProjectReader`, `EfProjectPersistence`, `PreparedPersistenceInput` and the prepared report port and adapter.
- The four EF entities and mappings for projects, OpenAPI versions, authorization model versions and detection configuration versions. Compared column and key definitions against the local Database First inputs and the schema verification test.
- `ProjectEndpoints`, `CurrentPlatformUser`, `ProjectOwnerRequirement`, `ProjectOwnerHandler` and `PlatformErrorMiddleware`.
- Detection configuration and mapping models, `ConfigurationValidator`, `ValidatedDetectionConfiguration`, bounded OpenAPI inspection, discovery, mapping/workflow validation and the existing `AuthorizationOracle`.
- NUnit architecture and configuration tests, OpenAPI inspection and mapping tests, `CurrentUserTests`, `SessionTests`, `ProjectAuthorizationTests`, `DatabaseFirstModelTests`, `MySqlPersistenceTests` and the end-to-end local regression suite.

The current public collection, owner-scoped storage, internal creation and atomic bundled version writes are the starting point. There is no HTTP creation, detail, rename, lifecycle or version management yet. Preserve the legacy list and add an explicit bounded management view. Use the current archive timestamp as lifecycle state. Keep project ownership in the platform and test model identities in the detector.

All proposed core metadata, lifecycle and immutable version operations fit the four existing tables. Mutable version pointers, historical lifecycle events, first-class project descriptions and URLs, and a durable idempotency key for project creation would need separate representation. The schema has no concurrency token. A single project-row locking protocol coordinates archive and active-only writes with no new column. Introducing it in 10.4.4 is a prerequisite for returning successful archive responses.

## Existing limitations and outstanding design decisions

The current bundled writer uses one externally supplied version number for all related rows. It hashes configuration JSON without incorporating references, so two otherwise identical configuration bodies at the same schema version can collide under the existing digest key even when their dependency versions differ. Current MySQL JSON storage also cannot recover the exact original byte sequence from its later serialization. The version phases must pin admission encoding, schema-version values, duplicate comparison and the dependency-aware configuration digest before exposing public writes. Legacy digests and versions stay readable.

The archive race is a future reachability issue. Active-owner checks run in existing version and report transactions, but there is no shared parent row lock or public archive writer today. An archive path must ship together with coordination on all existing active-only writers. No runtime behavior was changed for these findings.

OpenAPI 3.0.x upload reuse depends on the existing bounded inspection profile and a reviewed content admission policy for private examples, embedded secrets and download handling. Define the accepted web DTOs and mapping profile without passing client-controlled file paths into existing file-oriented loaders. Confirm real keyset ordering and query plans before shipping the managed collection.

## Phase 10.4 implementation sequence

| Phase | Scope and exit evidence |
| --- | --- |
| 10.4.1 | Design, compatibility decision, authorization matrix and implementation plan. |
| 10.4.2 | Create active owned projects through the existing write port. Establish shared name validation, creation DTO, HTTPS and antiforgery behavior, and a focused authenticated MySQL round trip. |
| 10.4.3 | Add current-owner details and explicit managed paging. Pin the existing list payload and verify stable ordering and isolation. Enable creation's detail location header with the detail route. |
| 10.4.4 | Add rename, archive and restore. Deploy parent-row coordination for every affected writer in this phase and verify both archive/append orderings before exposing the archive command. |
| 10.4.5 | Add bounded OpenAPI upload and version reads, content admission, exact-byte hashes and duplicate handling. Verify no external fetching and safe content download. |
| 10.4.6 | Add authorization model admission and version reads. Approve the typed encoding and validator reuse before persisting public submissions. |
| 10.4.7 | Add detection configuration versions and same-project dependencies. Preserve null OpenAPI support, pin digest inputs and check prepared report/version integration. |
| 10.4.8 | Run integrated project management acceptance on two synthetic accounts with live MySQL and verify cleanup, table definitions, counts and SQL integrity. |

The existing roadmap order stands. Phase 10.4.4's concurrency requirement is the main additional dependency for subsequent version phases.

## Test plan

Unit-test project name and identity rules, idempotent lifecycle transitions and time handling, allocation bounds, duplicate policies, semantic model and mapping validation, and active/archived policy matrices. Reuse existing authorization rules, fixture builders and architecture reference tests. Treat invalid configuration as an admission problem, separate from detection findings.

Add focused API integration coverage for authenticated creation, collection compatibility and isolation, managed keyset boundaries, detail, rename, archive and restore, scoped `404`, HTTPS, antiforgery and sanitized failure responses. Cover archive and restore repetition, archived append denial, wrong-owner writes, ambiguous version conflicts, version retrieval and same-project reference validation. Test exact-byte upload round trips, rejected formats and external references, bounded content, and secret-free diagnostics.

Use independent MySQL contexts and deterministic coordination for parallel version creation and duplicate convergence, both archive/append commit orders, archive versus restore, transaction rollback, cancellation and the existing report receipt behavior. Exercise malformed and cross-project references against real keys and check query plans for the managed list. Preserve the existing [security and persistence acceptance coverage](implementation-v10-3-6-authentication-and-authorization-validation.md) and Read/CRUD regressions.

The 10.4.8 workflow registers two synthetic users, signs in, creates a project per user, verifies both collection forms and details, renames one project, and creates and reads specification, model and linked configuration versions. The other owner receives the same project response as for a nonexistent ID. Archive preserves reads and denies appends, restore enables a new version, and no earlier version or historical reference changes. Finish with logout, fresh-context fixture cleanup even after failure, and comparison of all 19 table definitions and row counts.

## Deliverables and verification

- [Project management architecture](projects/project-management-architecture.md)
- [Project management API contract](projects/project-management-api-contract.md)
- [Project management authorization matrix](projects/project-management-authorization-matrix.md)

Phase 10.4.1 adds four Markdown documents including this report. Runtime, configuration and test files were untouched. Source and schema definitions were reviewed locally. No build, tests or physical database checks were executed for this documentation-only phase. The live baseline belongs to the preceding independent verification.

The 11 local scripts under `database/scripts` had matching SHA-256 snapshots before and after the design. `git check-ignore` covered every script and `git ls-files -- "*.sql"` returned no files. These checks establish local script integrity and Git exclusion.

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

The final worktree contains the four new documents and no staged changes. Nothing was committed or pushed.

**Ready for Phase 10.4.2.** Creation can use the existing table and scoped write port with the proposed validation and response contract. Later decisions on content encoding, query plans and locking do not block creation. Those decisions remain prerequisites for the corresponding phases.
