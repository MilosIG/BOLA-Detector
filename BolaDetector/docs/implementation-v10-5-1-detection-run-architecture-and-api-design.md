# Phase 10.5.1 — Detection Run Architecture & API Design

The worktree started clean on `main`, aligned with its upstream tracking branch, at `fa9e0d1` (Complete project management validation and acceptance). The developer's historical baseline was 409 unit, 345 integration, and 36 end-to-end tests passed, with zero failed or skipped, a warning-free Release build and successful formatting. Separate physical definitions and row counts of all 19 tables were not independently confirmed for that revision. This documentation phase did not run a build, tests or database queries.

## Audit outcome

Reviewed AGENTS.md, architecture dependency rules, Phase 10.4 acceptance and API contracts, `ProjectVersionAccess`, `ProjectRowLock`, `ManageDetectionConfigurations`, the Database First mappings and local checks, `IPreparedReportPersistence` and `EfPreparedReportPersistence`, `DetectionReport` and the configured Read, OpenAPI, reproduction, replay and regression entry points. Existing evidence includes `DependencyRulesTests`, project endpoint integration tests, `MySqlPersistenceTests`, `MySqlProjectCoordinationTests` and `LocalRegressionTests`. No production defect was changed.

The composite run and configuration FKs support the proposed managed envelope. Managed configuration presence is an Application invariant because the stored FK is nullable for historical compatibility. The DB checks chronology and value sets. The lifecycle rules are additional management policy. The prepared report path creates historical and analysis graphs and cannot attach results to an existing managed run. A dedicated managed attachment contract belongs in Phase 10.6. The current schema supports atomic claim and terminal writes, with no durable lease, cancellation signal, attempt identity or exactly-once guarantee.

## Decisions and roadmap

| Phase | Delivery and gate |
| --- | --- |
| 10.5.2 Creation | Implement active-owner submission and exact immutable configuration association with the shared project lock. Record submitted state only. Implement a named item location and validate it against the item route specification. Deliver the item route jointly before exposing submission to clients if the route is delivered in 10.5.3. |
| 10.5.3 Listing and details | Deliver managed-only scoped metadata projections and project/filter-bound keyset cursors. Test identical timestamps, UUID tie-breaking, and archived reading. |
| 10.5.4 Lifecycle | Implement state guards, timestamps, archive coordination and synchronous submitted cancellation. Keep running cancellation unavailable until its host contract exists. |
| 10.5.5 Engine integration | Prove exact immutable snapshot resolution and offline planning, with a benign local fixture smoke check through the existing test harness. Gate any profile that requires detailed output on its durable result contract. |
| 10.5.6 Background execution | Introduce bounded single-host claiming and durable submitted discovery. Deliver shutdown handling and prove exclusive recovery conditions before enabling worker execution. |
| 10.5.7 Cancellation and failure handling | Finish cooperative signalling, bounded drain, reconciliation and restart acceptance. Design these contracts in 10.5.4 and verify them before enabling dispatch in 10.5.6. |
| 10.5.8 Validation | Run the complete test suite against the established Database First fixture, verify physical schema and cleanup, and record supported scope and residual limits. |

The designated executor and exclusive handoff mechanism require an operator decision before enabling background work. Pending cancellation is process-local under the current schema. Without measured need, no queue service or dedicated schema is proposed. A durable multi-instance lease, persisted cancellation intent or detailed result attachment must be specified independently before any Database First change.

## Testing and acceptance plan

| Layer | Cases |
| --- | --- |
| Unit | Configuration required and exact, status transition and timestamp guards, idempotent terminal reads, cursor validation, unsupported profile, deterministic claim/cancel/completion/interruption interleavings, persistence reconciliation without execution retry. |
| HTTP integration | Identity cookie, HTTPS, antiforgery, no-store, safe problem codes, malformed body and IDs, last-version nonselection, duplicate submissions, missing or cross-project configuration, cross-owner reads and cancels, archived reads and cancel, stable paging, exclusion of historical and analysis rows. |
| Live MySQL | Use existing independent connection and project-lock barriers for owner/archive/claim/cancel races, collision and rollback, one claim among contenders, historical and analysis coexistence, result-write failure, new-context reconciliation, physical definitions and baseline counts for all 19 tables, cleanup limited to synthetic owners and fixture keys. |
| End-to-end | Cookie-authenticated submission through terminal observation in the approved offline profile, host restart with a paused queue and abandoned execution, controlled fixture safety and absence of external calls. Use existing local harness and synthetic identities. |
| Architecture | Run dependency rules and inspect real references for Domain independence, ports, scoped context and absence of transport access from management validation. |

## Documentation and verification

Added this report and four proposed contracts under `docs/detection-runs/`. The README links to the design. No source, tests, mappings, settings or runtime behavior changed. Git reported no tracked SQL, and all 11 local SQL files remain ignored. No database artifacts or staged changes were introduced. No files were committed or pushed.

- [Architecture and persistence audit](detection-runs/detection-run-architecture.md)
- [HTTP contract](detection-runs/detection-run-api-contract.md)
- [Managed lifecycle and recovery](detection-runs/detection-run-lifecycle.md)
- [Authorization and archive policy](detection-runs/detection-run-authorization-matrix.md)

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

**Architecture accepted for Phase 10.5.2 design handoff.** Runtime behavior, physical concurrency and recovery remain to be verified in their implementation phases. Phase 10.5.2 has not begun.
