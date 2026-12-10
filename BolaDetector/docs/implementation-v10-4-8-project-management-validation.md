# Phase 10.4.8 — Project Management Validation

The acceptance review covers authenticated project lifecycle, immutable OpenAPI, model and detection configuration versions, and the existing prepared persistence paths. The worktree started clean on `main` at `828242c` (Implement secure detection configuration management), aligned with its upstream tracking branch. The developer's previous live-MySQL baseline is 790/790, comprising 409 unit, 345 integration and 36 end-to-end passes, with no skips. That baseline precedes the extended workflow in this phase.

## Audit and acceptance matrix

Reviewed AGENTS.md, solution dependencies, architecture rules, Phase 10.4.1–10.4.7 reports, API and authorization contracts, endpoint guards, EF Database First mappings, the shared project lock, prepared configuration/report writers and corresponding tests. Existing endpoint tests were sufficient for isolated transport and admission behavior. Existing independent-connection MySQL fixtures already cover serialization, rollback, cancellation, and both orders for relevant archive races, so the audit adds no duplicate concurrency case.

| Area | Status | Evidence |
| --- | --- | --- |
| HTTPS, cookie identity, antiforgery, ownership and resource masking | PASS | Existing session, authorization, project creation/read/mutation and child endpoint tests exercise public status codes and scoped decisions. The extended live lifecycle adds cross-owner configuration access, rename and restore denial and compares inaccessible and nonexistent item errors. |
| Managed listing, details, rename and idempotent archive/restore | PARTIALLY VERIFIED | API regressions cover these operations. Live persistence of identity, owner, timestamps, stable list cursor and lifecycle values is covered by the opt-in session test. |
| Offline configuration admission and exact project-local dependencies | PASS | API tests cover valid direct and OpenAPI mappings, same-owner cross-project rejection, dry-run, invalid documents and historical read safety. OpenAPI inspection, discovery, mapping, coverage and logical planning tests cover existing relationship and context semantics. No target client, credential resolver or run writer is part of the management validation pipeline. |
| Integrated configuration lifecycle with a real session and database | NOT VERIFIED | Extended `LiveMySqlCreatesEmptyActiveProjectsThroughTheCookieAndAntiforgeryWorkflow` connects the existing two-user lifecycle to both configuration modes. This case requires live MySQL. |
| Archived resource restrictions and restoration | PARTIALLY VERIFIED | Existing endpoint tests and the authorization matrix verify transport policy. The extended session test checks blocked configuration create/validate and model validate, archived configuration reads, and creation after restore. Existing workflow checks archived upload and model creation. |
| Version identity, pagination and historical content | PARTIALLY VERIFIED | Local regressions cover exact byte identity for OpenAPI, lexical digest plus structural checking for models, dependency-aware configuration identity, paging and safe historic reads. The live workflow compares the original configuration before and after archive, restore and creation of both newer dependency versions. |
| Prepared bundles, report persistence, concurrency and rollback | PARTIALLY VERIFIED | Source inspection confirms the same owner-scoped lock and Read Committed transaction boundary. Existing opt-in persistence and concurrency cases remain the physical evidence for contention, cancellation, rollback, bundle compatibility and prepared report behavior. |
| Error safety and credential boundaries | PASS | Existing tests exercise bounded bodies, no-store and generic persistence errors. Application diagnostics use bounded codes and safe paths. Repository logging review covers the platform paths, which omit raw documents, credentials and underlying exception text in the platform error log. Secret heuristics do not prove absence of arbitrary secrets in admitted strings. |
| Architecture and dependency boundaries | PASS | The dependency-rule tests and source review confirm Domain independence, Application ports, Infrastructure EF and JSON adapters, and API ownership and HTTP responsibilities. Scoped EF adapters consume the scoped context factory. Stateless parser, clock and offline analysis services fit their registered lifetimes. |
| Database First scripts and Git exclusion | PASS | All 11 local hashes match the baseline hashes and all files remain ignored. No tracked SQL files, staged files or migrations. |
| Physical schema and fixture cleanup | NOT VERIFIED | Existing schema probe and snapshot/cleanup assertions need live execution. |
| Detection execution, scheduling, findings and UI | NOT APPLICABLE | These areas are outside this validation phase. |

## Changes and coverage

No production defect requiring a correction was demonstrated. Documentation now describes enforced input limits and the existing project-row lock for lifecycle and prepared report writes.

The authenticated MySQL workflow previously stopped after model management. It now verifies validation with no configuration row, version allocation starting at one, both configuration representations, mapped duplicate reuse, exact references, metadata-only history and continuation, scoped errors, archived reads, archive admission, and restore followed by a configuration referencing newly created dependency versions. It compares historical metadata and contents across those transitions. Cleanup deletes configuration rows before restrictive dependency rows and reuses the existing synthetic-owner filter, fresh-context absence assertions and before/after database snapshot. One existing case was extended. No cases were added or removed.

Version identities are distinct contracts. OpenAPI matches exact uploaded bytes and media format. Authorization models match the raw digest and structurally verified JSON. Managed configurations include both exact version references in the digest and check stored structural equivalence. Legacy bundle rows preserve raw JSON digests and exact historic references. No new equivalence guarantee is introduced.

The locking review covered lifecycle, specification, model, managed configuration, prepared bundle and prepared report writers. New project creation inserts a new row under the existing owner FK. Existing-project mutations use the project lock. Public validation runs before the write transaction; configuration creation rechecks the owner, active state and dependency keys on the locked path. Prepared report receipt reads retain their established scope. Neither management validation nor the write transaction performs target requests.

## MySQL and Database First

The schema and persistence opt-in variables were absent at process, user and machine scope. The current run cannot retest the live schema-read probe, Identity registration and session cases, the full authenticated project workflow, the prepared persistence graph, or the independent-connection project, OpenAPI, model and configuration coordination cases. No physical SQL inspection or synthetic fixture cleanup ran in the sandbox. Independent live verification must exercise the expanded workflow and rerun the complete suite, compare all 19 table definitions and baseline row counts, and confirm cleanup. The earlier developer baseline is evidence for the previous revision only.

| Opt-in test | Cases |
| --- | ---: |
| `LiveSchemaMatchesModelAndProjectQueryExecutes` | 1 |
| `LiveMySqlCommitsOneAccountPerNormalizedEmailIncludingConcurrentRequests` | 1 |
| `LiveMySqlSupportsCookieSessionsLockoutRestartAndVerifiedCleanup` | 1 |
| `LiveMySqlCreatesEmptyActiveProjectsThroughTheCookieAndAntiforgeryWorkflow` | 1 |
| `PreparedGraphRoundTripsWithIsolationRollbackAndConcurrentReceipts` | 1 |
| `ProjectRowLockSerializesIndependentMySqlWriters` | 12 |
| `OpenApiUploadsCoordinateWithIndependentMySqlWriters` | 8 |
| `ModelWritersShareThePhysicalProjectLock` | 9 |
| `ManagedConfigurationsSerializeAndRoundTripOnMySql` | 9 |

No database schema, SQL script, database volume or migration was changed. All scripts remain ignored by `BolaDetector/.gitignore`. No files were staged, committed or pushed.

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

## Files

- `tests/BolaDetector.IntegrationTests/SessionTests.cs`
- `README.md`
- `docs/projects/project-management-architecture.md`
- `docs/projects/project-management-api-contract.md`
- `docs/projects/project-management-authorization-matrix.md`
- `docs/implementation-v10-4-8-project-management-validation.md`

## Build and verification

Release solution build exited successfully with zero warnings and errors. The complete Release test run used serialized MSBuild scheduling and exited successfully. Solution-wide `dotnet format --verify-no-changes --no-restore` and `git diff --check` passed. Git reported LF-to-CRLF notices for the five modified tracked files. The final worktree contains five modified tracked files and this new report. The index is empty.

| Suite | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| Unit | 409 | 0 | 0 | 409 |
| Integration | 302 | 0 | 43 | 345 |
| End-to-end | 36 | 0 | 0 | 36 |
| **Total** | **747** | **0** | **43** | **790** |

## Acceptance and readiness

**PARTIALLY VERIFIED.** Local verification and the live baseline are separate evidence. Phase 10.5 is pending independent verification of the current live workflow and physical database checks.
