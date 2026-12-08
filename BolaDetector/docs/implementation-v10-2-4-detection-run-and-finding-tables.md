# Phase 10.2.4 — Detection run and finding tables

Database First continues with local SQL under `BolaDetector/database/scripts/`. Git excludes this directory. The academic requirement prohibits committing or pushing SQL scripts, database dumps, and physical database files. This increment builds on the eleven existing Identity and application tables. The [Phase 10.1 design](database/database-design.md), [ER model](database/entity-relationship-model.md), and [ingestion contract](database/persistence-ingestion-contract.md) define the storage and admission rules.

## Physical columns

All three tables use InnoDB Dynamic, with table defaults `utf8mb4` and `utf8mb4_0900_ai_ci`. UUID columns use `BINARY(16)` in RFC 4122 byte order. All timestamps use application-supplied UTC `DATETIME(6)`. Optional columns are marked **nullable** and default to SQL NULL. Every other column is required with no declared default. The schema has no generated IDs or timestamps. ASCII tokens use `CHARACTER SET ascii COLLATE ascii_bin`. Resource identifiers use `CHARACTER SET utf8mb4 COLLATE utf8mb4_bin`.

| Table and purpose | Complete physical columns in order |
| --- | --- |
| `detection_runs` stores the project-scoped platform run envelope | `project_id BINARY(16)`, `run_id BINARY(16)`, **nullable** `configuration_version_no INT UNSIGNED`, `run_kind VARCHAR(24)` ASCII, `status VARCHAR(24)` ASCII, `created_at DATETIME(6)`, **nullable** `started_at DATETIME(6)`, **nullable** `finished_at DATETIME(6)` |
| `scenario_executions` projects verified runtime occurrences | `project_id BINARY(16)`, `run_id BINARY(16)`, `execution_id BINARY(16)`, **nullable** `scenario_id BINARY(16)`, `execution_source VARCHAR(40)` ASCII, **nullable** `execution_status VARCHAR(24)` ASCII, **nullable** `operation VARCHAR(8)` ASCII, **nullable** `resource_type VARCHAR(100)`, **nullable** `resource_id VARCHAR(512)`, **nullable** `started_at DATETIME(6)` |
| `findings` projects admitted engine findings | `project_id BINARY(16)`, `run_id BINARY(16)`, `execution_id BINARY(16)`, `finding_id BINARY(16)`, `original_verdict VARCHAR(24)` ASCII, `recorded_at DATETIME(6)` |

## Keys and constraints

| Table | Primary and foreign keys | Secondary indexes |
| --- | --- | --- |
| `detection_runs` | PK `(project_id, run_id)`. Required FK `(project_id)` to `projects(project_id)`. Optional FK `(project_id, configuration_version_no)` to `detection_configuration_versions(project_id, version_no)`. | `(project_id, created_at, run_id)` for listing and `(project_id, configuration_version_no)` for the version FK. |
| `scenario_executions` | PK `(project_id, run_id, execution_id)`. Required FK `(project_id, run_id)` to `detection_runs(project_id, run_id)`. | Unique `(project_id, execution_id)`. Index `(project_id, run_id, scenario_id)` for scenario lookup. |
| `findings` | PK `(project_id, run_id, execution_id, finding_id)`. Required FK `(project_id, run_id, execution_id)` to `scenario_executions(project_id, run_id, execution_id)`. | Unique `(project_id, finding_id)`. Index `(project_id, original_verdict, recorded_at, finding_id)` for verdict and time filtering. |

Each project can have zero or more runs. Each configuration version can be referenced by zero or more runs. A run can have zero or more executions, and an execution can have zero or more findings. All four FKs use `ON DELETE RESTRICT ON UPDATE RESTRICT`. Primary-key prefixes support the project, run and execution FKs. The configuration FK has its own ordered index and matches the deployed 002 key types, including unsigned `version_no`. A null configuration version skips only the optional FK. All populated references match the full parent key, which enforces project and run scope. The largest declared key uses 64 bytes of column data, within InnoDB's 3,072-byte limit at 16 KiB. [MySQL foreign keys](https://dev.mysql.com/doc/refman/8.4/en/create-table-foreign-keys.html) · [Nullable composite foreign keys](https://dev.mysql.com/doc/refman/8.4/en/ansi-diff-foreign-keys.html) · [InnoDB limits](https://dev.mysql.com/doc/refman/8.4/en/innodb-limits.html)

- Run kinds are `managed`, `historical`, and `analysis`. Run statuses are `submitted`, `running`, `completed`, `incomplete`, `failed`, `cancelled`, and `unknown`. Managed runs cannot use `unknown`. Known envelope times must follow creation, start, and finish order. Missing start or finish is allowed. A historical ingestion envelope can contain executions with earlier source timestamps because this check is local to the run envelope.
- Execution sources are `ReadExecution`, `OwnerRuntime`, `AuthorizedHttpLifecycle`, and `AuthorizedInMemoryLifecycle`. An available execution status follows the current `ExecutionStatus` values `Pending`, `Running`, `Completed`, and `Failed`. An available operation is `Read`, `Write`, or `Delete`.
- Findings accept the original `ConfirmedViolation` or `PotentialViolation` verdict. Binary comparisons make the enum token checks case-sensitive and reject padded tokens.

Phase 10.1 delegates checks involving FK columns to Application when MySQL disallows combining them with explicit referential actions. Accordingly, SQL permits a null version for any run row. The future writer must require a verified, same-project configuration for a managed run before execution and preserve its exact version. Historical and analysis envelopes may omit unknown configuration references. This physical split preserves the required managed-run invariant at the write boundary without changing the approved columns or FKs. [MySQL CHECK restrictions](https://dev.mysql.com/doc/refman/8.4/en/create-table-check-constraints.html)

## Identity, provenance and idempotency

A platform run ID scopes a batch. The source scenario UUID identifies the modeled scenario and may appear on several execution occurrences. The original execution UUID identifies one verified occurrence and is unique within the project. A lifecycle UUID shared by several steps cannot stand in for a verified step execution. Missing execution metadata stays unset. Logical cases and policy-only records remain report evidence, and a completion status does not establish HTTP transport or evidence sufficiency.

A finding row requires the original `VulnerabilityFinding.Id`, a proven link to its execution, trusted engine provenance, and an eligible original verdict. `FindingAnalyzer` and the unified reporting contracts also represent `LimitedVerification` and `NoViolationObserved`, which remain assessment outcomes. Synthetic, logical, recorded or incomplete submissions cannot establish a confirmed runtime finding from their labels or verdicts alone. Several assessment occurrences can reference the same finding. The runtime source field records a category. The future writer must establish collector provenance independently and validate owner scope, run state, evidence sufficiency and attribution.

Execution and finding uniqueness stop conflicting identities across runs within one project. The writer must compare scope and immutable content before reusing an ID. The approved project-scoped idempotency receipt belongs to the future report table and transaction, with same-key same-content retries returning the committed receipt and differing content or scope returning a conflict. No ingestion key or receipt is added here.

These three tables have no JSON payload columns. Redacted evidence is reserved for later report and assessment storage. Credentials, authentication secrets and raw protected response bodies must be excluded at ingestion. The relational constraints establish key integrity. Owner authorization and provenance require Application and Infrastructure checks.

## Manual MySQL Workbench procedure

1. Connect to the existing MySQL instance at `127.0.0.1:3310` and select `bola` as the default schema. Check the server is MySQL 8.4.13, uses 16,384-byte InnoDB pages, and has foreign key checks enabled for the session. Confirm the eleven prerequisite tables are present. Use the local `002_project_configuration_schema_verify.sql` to recheck the prerequisites if needed. Refresh Schemas and confirm that the three new tables are absent.
2. Open local `003_detection_run_finding_schema.sql` through **File → Open SQL Script**. Enable stop on script error and execute once. Check the Action Output for three successful creates and refresh Schemas.
3. Open and run local `003_detection_run_finding_schema_verify.sql` with `bola` still selected. Expect 65 PASS rows across the result sets below. Compare the displayed CHECK expressions and the three final `SHOW CREATE TABLE` outputs against the local DDL. The selected account needs metadata visibility for all listed tables.

| Result set | Expected PASS rows |
| --- | ---: |
| Environment | 1 |
| Tables | 14 (eleven existing and three new) |
| Columns | 27 (24 new and three existing parent-key columns) |
| Primary, unique and secondary indexes | 11 (nine new and two parent PKs) |
| Foreign keys and ordered column mappings | 4 |
| CHECK presence and enforcement | 8 |

A failed DDL statement can leave prior creates committed. Stop at the first error, record it from Workbench, refresh Schemas and inspect each existing definition with Workbench's table definition view or `SHOW CREATE TABLE`. Compare the installed definitions and prerequisites with the local scripts. After resolving the cause, apply only missing statements in dependency order, then run the full verifier. Preserve the existing database and volume.

## Verification status

Reviewed statically against Phase 10.1, the ER model, ingestion and runtime contracts, local 001/002 definitions, and MySQL 8.4 rules. The 65 PASS results for Phase 10.2.3 were reported by the user. Phase 10.2.4 still requires manual execution and verification. Live DDL acceptance, deployed metadata, and data-level constraint behavior remain unverified. This SQL and documentation increment required no C# build or NUnit run.
