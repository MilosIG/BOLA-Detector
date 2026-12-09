# Phase 10.2.6 — Replay artifact tables

The local Database First scripts define the last two tables of the planned schema (seven Identity and twelve application tables). Keep SQL scripts, dumps and physical database files local and excluded from Git and GitHub. The two Phase 005 scripts belong in `BolaDetector/database/scripts/`. The [database design](database/database-design.md), [ER model](database/entity-relationship-model.md) and [ingestion contract](database/persistence-ingestion-contract.md) define the persistence contract.

## Physical columns

Both tables use InnoDB, DYNAMIC row format and table defaults `utf8mb4` and `utf8mb4_0900_ai_ci`. Each listed VARCHAR uses `CHARACTER SET ascii COLLATE ascii_bin`. UUIDs use RFC 4122 byte order. Required columns have no SQL default. Nullable columns explicitly default to SQL NULL.

| Table | Column | SQL type | Nullable | Purpose |
| --- | --- | --- | --- | --- |
| replay_artifacts | project_id | BINARY(16) | No | Owning project UUID |
| replay_artifacts | artifact_id | VARCHAR(96) | No | Canonical validator-issued artifact ID |
| replay_artifacts | artifact_version | SMALLINT UNSIGNED | No | Artifact format version |
| replay_artifacts | canonical_bytes | MEDIUMBLOB | No | Canonical serialized UTF-8 payload |
| replay_artifacts | payload_sha256 | BINARY(32) | No | Raw SHA-256 digest of stored bytes |
| replay_artifacts | created_at | DATETIME(6) | No | Application-supplied UTC creation timestamp |
| report_replay_results | project_id | BINARY(16) | No | Report project UUID |
| report_replay_results | run_id | BINARY(16) | No | Report run UUID |
| report_replay_results | report_id | BINARY(16) | No | Owning report UUID |
| report_replay_results | result_no | INT UNSIGNED | No | Positive report-local result ordinal |
| report_replay_results | artifact_id | VARCHAR(96) | Yes | Optional same-project artifact |
| report_replay_results | original_entry_kind | VARCHAR(16) | Yes | Optional assessment key kind |
| report_replay_results | original_entry_no | INT UNSIGNED | Yes | Optional assessment key ordinal |
| report_replay_results | outcome | VARCHAR(16) | No | Exact comparison outcome |
| report_replay_results | original_verdict | VARCHAR(24) | Yes | Recorded verdict |
| report_replay_results | calculated_verdict | VARCHAR(24) | Yes | Independently recomputed verdict |
| report_replay_results | details | JSON | No | Redacted result context, source, limitations and diagnostics |

## Keys and checks

The artifact primary key is `(project_id, artifact_id)`. The comparison primary key is `(project_id, run_id, report_id, result_no)`. These keys supply all approved uniqueness. `ix_replay_results_artifact` and `ix_replay_results_original` index the child columns of the two optional links below in FK order. The primary-key prefixes cover the mandatory links. The largest explicitly declared key has 112 bytes of column payload, within the 3,072-byte limit for DYNAMIC with 16 KiB pages, including room for InnoDB's appended primary-key columns.

| Child | Child key in order | Referenced primary key |
| --- | --- | --- |
| replay_artifacts | project_id | projects(project_id) |
| report_replay_results | project_id, run_id, report_id | detection_reports(project_id, run_id, report_id) |
| report_replay_results | project_id, artifact_id | replay_artifacts(project_id, artifact_id) |
| report_replay_results | project_id, run_id, report_id, original_entry_kind, original_entry_no | report_assessments(project_id, run_id, report_id, entry_kind, entry_no) |

All four FKs use `ON DELETE RESTRICT ON UPDATE RESTRICT`. MySQL 8.4's implementation permits these actions alongside child-column checks. Its restriction applies to actions that rewrite child values, including `ON UPDATE CASCADE` and `SET NULL`. The Phase 004 types and order match, including `VARCHAR(16)` with `ascii_bin` and `INT UNSIGNED` in the assessment key. [MySQL 8.4 implementation](https://github.com/mysql/mysql-server/blob/mysql-8.4.9/sql/sql_table.cc#L6345-L6364)

An artifact must be version 1 with a payload of 1 through 1,048,576 bytes. SQL requires a positive result ordinal, a complete or entirely absent original assessment pair, and an artifact for every linked assessment. A NULL component bypasses the composite FK lookup, so the pair and outcome checks explicitly test NULLs. Binary token comparisons reject incorrect case and trailing spaces. Separate length checks on both artifact ID columns prevent trailing spaces from aliasing an ID under the PAD SPACE collation. The assessment kind tokens are `assessment` and `verification`. Verdict tokens are `NoViolationObserved`, `PotentialViolation`, `ConfirmedViolation` and `LimitedVerification`.

| Outcome | Artifact | Original verdict | Calculated verdict | Original assessment |
| --- | --- | --- | --- | --- |
| Match | Required | Required | Required and equal | Optional |
| Mismatch | Required | Required | Required and different | Optional |
| Unavailable | Required | Required | NULL | Optional |
| InvalidInput | NULL | NULL | NULL | Absent |

## Artifact and comparison semantics

The existing strict version 1 reader and validator govern admission. Preserve the canonical serialized bytes byte for byte in the BLOB. The validator derives the `evidence-v1-` ID from its version-defined identity input. The persistence digest covers the full stored payload and checks byte integrity. Authenticity and trusted provenance require independent controls.

An artifact can belong directly to a project without a run, execution, finding or report. Original evidence, recorded verdict, provenance, readiness and limitations retain their existing artifact representation. The approved artifact table has no separate JSON projection. Queryable outcome and verdict columns and the result `details` JSON describe the comparison. MySQL validates JSON syntax. The ingestion contract owns the details shape, root and size because the approved DDL specifies no JSON root constraint for this column.

A report comparison records offline reanalysis of prepared evidence. A match indicates agreement with the recorded classification. The original verdict carries the original evidence's provenance and limitations. The optional original assessment link requires evidence that the artifact and source context belong to that exact assessment. Keep unverifiable source execution and finding identifiers in admitted redacted context where appropriate and leave the association absent.

Future ingestion must validate the canonical ID and UUID form, strict parsing and semantic consistency, digest computation and verification, UTC timestamps, redaction, immutable byte persistence, and consistency between the artifact, original assessment and result projection. It must reject contradictory or partially populated links, allocate report ordinals consistently, and establish project ownership before reads and writes. FKs establish database scope. Authorization belongs to the application. Persist only approved redacted evidence and diagnostics. Exclude credentials, authentication secrets and raw protected responses.

## Manual MySQL Workbench procedure

1. Open the existing local connection to `127.0.0.1:3310` for `boladetector-mysql-1`. Check MySQL 8.4, the 16,384-byte InnoDB page size and enabled foreign key checks. Select `bola` as the default schema.
2. Confirm scripts 001 through 004 were applied and their verification passed. Confirm that the seventeen expected base tables exist and both Phase 005 tables are absent. Preserve the existing volume.
3. Open the local `005_replay_artifact_schema.sql` in Workbench. Enable stopping on error and execute it once on the selected connection.
4. Open and execute `005_replay_artifact_schema_verify.sql` in the same schema. Confirm all 66 rows are PASS and inspect both SHOW CREATE TABLE results for normalized expressions and the complete constraint and index sets.

### Recover from MySQL error 3812

The manual run on MySQL 8.4.13 created `replay_artifacts` and rejected `report_replay_results` with error 3812. MySQL requires a boolean CHECK expression and classified the outer scalar CASE expression as non-boolean even though its branches returned truth values. The corrected `ck_replay_results_outcome` uses four boolean branches joined by OR, with AND predicates inside each branch. Binary comparisons preserve exact tokens and verdict comparisons. Explicit null guards ensure that an invalid combination evaluates to FALSE because MySQL accepts UNKNOWN in CHECK constraints. [MySQL CHECK constraints](https://dev.mysql.com/doc/refman/8.4/en/create-table-check-constraints.html)

1. In the existing Workbench connection, set `bola` as the default schema and refresh the schema browser. Confirm that 18 base tables are present, including `replay_artifacts`, and that `report_replay_results` is absent. Inspect the existing artifact definition against the first CREATE statement. If the state differs, stop and diagnose it before continuing.
2. Open the corrected local `005_replay_artifact_schema.sql` from disk. Select only the second CREATE statement, starting at CREATE TABLE for `report_replay_results` and ending at its terminating semicolon. Use **Query → Execute (All or Selection)** with that selection active and check Action Output for success. Leave the existing artifact table in place and skip the full creation script during recovery.
3. Open and run the read-only verification script in `bola`. Expect 19 base tables, 66 PASS rows and two SHOW CREATE TABLE grids. Compare the normalized outcome check in the results grid with the corrected local definition.

| Verification result set | Expected PASS rows |
| --- | ---: |
| Environment | 1 |
| Exact base-table count | 1 |
| Table presence and application storage settings | 19 (17 existing, 2 new) |
| Column shape, order, nullability, character settings and defaults | 26 (17 new, 9 existing parent-key columns) |
| Index order, uniqueness and metadata | 7 (4 new, including 2 primary and 2 secondary, plus 3 existing parent primary keys) |
| FK columns, order, target keys and restrictive actions | 4 |
| Named CHECK presence and enforcement | 8 |
| Total | 66 |

The two SHOW CREATE TABLE grids are additional inspection outputs. The compatibility fix was reviewed statically. Manual creation of `report_replay_results` and metadata confirmation remain pending. Data-level constraint validation belongs to Phase 10.2.7. Reverse engineering and ingestion are later integration work.
