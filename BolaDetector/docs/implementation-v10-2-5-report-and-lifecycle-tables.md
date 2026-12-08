# Phase 10.2.5 — Report and lifecycle tables

Database First uses local scripts in `BolaDetector/database/scripts/`, which Git excludes. The academic requirement prohibits committing or pushing SQL scripts, database dumps, and physical database files. This increment follows the [Phase 10.1 design](database/database-design.md), [ER model](database/entity-relationship-model.md), and [ingestion contract](database/persistence-ingestion-contract.md).

## Physical columns

All three tables use InnoDB Dynamic with default charset `utf8mb4` and collation `utf8mb4_0900_ai_ci`. In the table below, UUID means `BINARY(16)` in RFC 4122 byte order, UTC means application-supplied `DATETIME(6)` in UTC, and ASCII means `CHARACTER SET ascii COLLATE ascii_bin`. Source identifiers use `CHARACTER SET utf8mb4 COLLATE utf8mb4_bin`. Columns marked **nullable** default to SQL NULL. Every other column is required with no declared default. IDs, ordinals, timestamps and digests are supplied by the future persistence implementation.

| Table and purpose | Complete physical columns in order |
| --- | --- |
| `run_lifecycles` stores scoped, redacted lifecycle history | `project_id` UUID, `run_id` UUID, `lifecycle_id` UUID, `schema_version SMALLINT UNSIGNED`, **nullable** `unresolved_cleanup TINYINT UNSIGNED`, `history JSON`, `content_sha256 BINARY(32)`, `created_at` UTC |
| `detection_reports` stores the immutable redacted report and ingestion receipt | `project_id` UUID, `run_id` UUID, `report_id` UUID, `schema_version SMALLINT UNSIGNED`, **nullable** `source_report_id VARCHAR(255)`, `ingestion_key VARCHAR(128)` ASCII, `request_sha256 BINARY(32)`, `report JSON`, `created_at` UTC |
| `report_assessments` projects individual report assessment and verification occurrences | `project_id` UUID, `run_id` UUID, `report_id` UUID, `entry_kind VARCHAR(16)` ASCII, `entry_no INT UNSIGNED`, **nullable** `source_assessment_id VARCHAR(255)`, **nullable** `execution_id` UUID, **nullable** `finding_id` UUID, **nullable** `lifecycle_id` UUID, **nullable** `source VARCHAR(40)` ASCII, **nullable** `operation VARCHAR(8)` ASCII, **nullable** `verdict VARCHAR(24)` ASCII, **nullable** `expected_allowed TINYINT UNSIGNED`, `evidence_status VARCHAR(20)` ASCII, **nullable** `evidence JSON` |

## Keys and constraints

| Table | Primary and foreign keys | Secondary indexes |
| --- | --- | --- |
| `run_lifecycles` | PK `(project_id, run_id, lifecycle_id)`. Required FK `(project_id, run_id)` to the run PK. | Unique `(project_id, lifecycle_id)`. |
| `detection_reports` | PK `(project_id, run_id, report_id)`. Required FK `(project_id, run_id)` to the run PK. | Unique `(project_id, ingestion_key)`. Report listing index `(project_id, run_id, created_at, report_id)`. |
| `report_assessments` | PK `(project_id, run_id, report_id, entry_kind, entry_no)`. Required FK `(project_id, run_id, report_id)` to the report PK. Optional `(project_id, run_id, execution_id)` to the execution PK, `(project_id, run_id, execution_id, finding_id)` to the finding PK, and `(project_id, run_id, lifecycle_id)` to the lifecycle PK. | `(project_id, run_id, execution_id, finding_id)` covers both execution and finding FKs. `(project_id, run_id, lifecycle_id)` covers the lifecycle FK. |

All six FKs use `ON DELETE RESTRICT ON UPDATE RESTRICT`. Each parent can have zero or more children. Required FKs use primary-key prefixes on the child side. The existing 003 run, execution, and finding keys match in type and order. The largest declared key uses 144 bytes of column data, below the 3,072-byte limit for 16 KiB InnoDB Dynamic. [InnoDB limits](https://dev.mysql.com/doc/refman/8.4/en/innodb-limits.html)

- Lifecycle checks enforce a positive schema version, a JSON object root, and a nullable 0/1 cleanup projection.
- Report checks enforce a positive schema version, a JSON object root, and an ingestion key without trailing ASCII spaces. Source report IDs may repeat.
- Assessment checks enforce kind `assessment` or `verification`, a positive ordinal, nullable 0/1 `expected_allowed`, and the four existing verdicts when present. Evidence status is `sufficient`, `insufficient`, `unknown`, or `policy_only`. Policy-only rows must have a null verdict. Binary comparisons enforce exact case and reject padded enum tokens. The optional evidence column uses native JSON with payload shape validated by the future writer.

### Optional association boundary

MySQL skips a composite FK when any child component is SQL NULL. A populated execution or lifecycle reference must match its exact project and run. A finding with both IDs supplied must match the exact project, run, and execution. If a finding ID is supplied alone, the FK cannot validate it. The future writer must reject that partial tuple, require null execution and finding IDs for policy-only rows, and validate any lifecycle association against the assessment's resource and observation window. These checks involve FK columns with explicit referential actions, so the approved design assigns them to Application. The scalar policy-only verdict rule stays in SQL. No schema redesign is needed. [Nullable composite foreign keys](https://dev.mysql.com/doc/refman/8.4/en/ansi-diff-foreign-keys.html) · [MySQL CHECK restrictions](https://dev.mysql.com/doc/refman/8.4/en/create-table-check-constraints.html)

## Lifecycle and evidence admission

Versioned lifecycle JSON retains resource identities and parent-child bindings, expected and observed owner and organization, ordered events, operation acknowledgements, independent state observations, creation correlation and recovery, unresolved creation, per-resource cleanup, completion, and limitations. The writer must validate resource references, ordering, acyclicity, attribution, document version, and consistency of the cleanup projection with history. Keep fallback cleanup separate from operation evidence. Cleanup success cannot establish that the tested Delete operation succeeded.

Each report belongs to one run. Entry kind and ordinal identify an occurrence within the report. Preserve source labels and the original assessment verdict as provenance, and populate relational links only for verified existing identities. Synthetic, recorded, historical, unexecuted and policy-only entries can retain their admitted evidence and limitations without fabricated runtime links. Authorized observations still require verified scope and evidence sufficiency. Preserve `ConfirmedViolation`, `PotentialViolation`, `LimitedVerification`, and `NoViolationObserved` as distinct outcomes. Multiple occurrences can link to one finding, so report aggregation counts occurrences and distinct finding IDs separately. An original finding verdict is a recorded classification. Replay readiness depends on the existing evidence and scope checks. Replay storage is deferred.

Validate owner scope, trusted collector provenance, and supplied summaries before writing. Retain redacted evidence, including namespaced references that have no verified relational association. Exclude credentials, authentication secrets, raw protected response bodies and unnecessary sensitive content. SQL enforces relational integrity and JSON syntax. Document shape, semantic evidence checks, and authorization belong to Application and Infrastructure.

## Project-scoped idempotency

The unique project and ingestion-key index reserves one receipt per admitted key across runs. Keys are case-sensitive opaque ASCII values up to 128 characters. The approved `ascii_bin` collation pads comparisons, so the CHECK rejects trailing ASCII spaces to keep exact equality over admitted keys. The writer must validate canonical key form before storage and must preserve case. This physical safeguard keeps the approved type, collation and uniqueness scope. [MySQL trailing-space handling](https://dev.mysql.com/doc/refman/8.4/en/char.html)

The future writer must compute `request_sha256` over canonical admitted input, including project and requested run scope or creation mode, excluding server-assigned IDs and receipt time. Equal key, scope, and admitted content return the original committed receipt. Conflicting content or scope must be rejected. Validate immutable identity reuse, write the receipt and related records in one transaction, and resolve concurrent unique-key conflicts by rereading the committed receipt after rollback. SQL uniqueness prevents duplicate receipt rows. Transaction orchestration, immutability, digest verification and retry behavior are deferred.

## Manual MySQL Workbench procedure

1. Connect to `127.0.0.1:3310` and select `bola`. Confirm MySQL 8.4.13, 16,384-byte InnoDB pages, and enabled session FK checks. Confirm the fourteen prerequisite tables and absence of the three new tables. The local 003 verifier can recheck the prerequisites. Existing 001 through 003 tables stay in place.
2. Use **File → Open SQL Script** to open local `004_report_lifecycle_schema.sql`. Enable stop on script error and execute once. Check Action Output for three successful creates and refresh Schemas.
3. Open local `004_report_lifecycle_schema_verify.sql` with `bola` selected and run it using an account with metadata visibility for all expected tables. Expect **88 PASS rows**. Compare the displayed CHECK clauses and the three final `SHOW CREATE TABLE` outputs with the local DDL.

| Result set | Expected PASS rows |
| --- | ---: |
| Environment | 1 |
| Tables | 17 (14 existing and 3 new) |
| Columns | 41 (32 new columns and 9 existing parent-key columns) |
| Indexes | 11 (8 new indexes and 3 existing parent PKs) |
| Ordered FKs and referential actions | 6 |
| CHECK presence and enforcement | 12 |

A failed CREATE can leave earlier successful statements committed. Stop at the first error, capture the Action Output and refresh Schemas. Inspect any created definitions and the parent keys with Workbench's table definition view or `SHOW CREATE TABLE`. After resolving the cause and confirming the existing definitions, apply only the missing statements in dependency order and rerun the verifier.

## Validation status

The user reported 65 PASS rows for the Phase 10.2.4 verification. Phase 10.2.5 was reviewed statically against the approved design, ER and ingestion contracts, local 001 through 003 SQL, and the existing lifecycle and reporting contracts. Live DDL acceptance, metadata results, and data-level behavior remain pending. No build or NUnit run was needed for these SQL and documentation changes.
