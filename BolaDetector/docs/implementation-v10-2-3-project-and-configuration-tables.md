# Phase 10.2.3 — Project and configuration tables

The Database First increment defines four InnoDB tables for platform ownership and project-scoped version history. Local SQL under `BolaDetector/database/scripts/` defines the physical schema and is excluded from Git. The academic requirement prohibits committing or pushing SQL scripts, database dumps and physical database files. The [Phase 10.1 design](database/database-design.md) and [ER model](database/entity-relationship-model.md) supply the application contract.

## Physical columns

All tables use InnoDB Dynamic with default charset `utf8mb4` and collation `utf8mb4_0900_ai_ci`. Every column is required and has no declared default except the two marked **NULL DEFAULT NULL**. There are no generated values or auto-increments. All four `project_id` columns store RFC 4122 UUID bytes in `BINARY(16)`. Use unswapped order for MySQL UUID conversion and an explicit RFC-order conversion for .NET GUIDs. All timestamps are application-supplied UTC in `DATETIME(6)`. The database stores the values without a time-zone conversion or UTC validation.

| Table and purpose | Complete column definitions |
| --- | --- |
| `projects` stores platform ownership and archival state | `project_id BINARY(16)`, `owner_user_id VARCHAR(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci`, `name VARCHAR(160)` using the table defaults, `created_at DATETIME(6)`, `archived_at DATETIME(6) NULL DEFAULT NULL` |
| `openapi_specification_versions` stores the accepted OpenAPI bytes | `project_id BINARY(16)`, `version_no INT UNSIGNED`, `media_type VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin`, `content MEDIUMBLOB`, `content_sha256 BINARY(32)`, `created_at DATETIME(6)` |
| `authorization_model_versions` stores a versioned authorization document | `project_id BINARY(16)`, `version_no INT UNSIGNED`, `schema_version SMALLINT UNSIGNED`, `model JSON`, `content_sha256 BINARY(32)`, `created_at DATETIME(6)` |
| `detection_configuration_versions` stores the safe effective configuration and its exact dependencies | `project_id BINARY(16)`, `version_no INT UNSIGNED`, `openapi_version_no INT UNSIGNED NULL DEFAULT NULL`, `authorization_version_no INT UNSIGNED`, `schema_version SMALLINT UNSIGNED`, `configuration JSON`, `content_sha256 BINARY(32)`, `created_at DATETIME(6)` |

## Keys, cardinalities and constraints

| Table | Primary and foreign keys | Secondary keys and checks |
| --- | --- | --- |
| `projects` | PK `(project_id)`. FK `(owner_user_id)` to `AspNetUsers(Id)`. Each project has exactly one owner, and a user can own zero or more projects. | Listing and FK index `(owner_user_id, archived_at, created_at, project_id)`. Names must contain a non-whitespace character and may repeat. An archive time must be at or after creation. |
| `openapi_specification_versions` | PK `(project_id, version_no)`. FK `(project_id)` to `projects(project_id)`. | Unique `(project_id, content_sha256)`. Version is positive, format is exactly `json` or `yaml`, and content is 1–1,048,576 bytes. The binary comparison rejects padded format tokens. |
| `authorization_model_versions` | PK `(project_id, version_no)`. FK `(project_id)` to `projects(project_id)`. | Unique `(project_id, schema_version, content_sha256)`. Both versions are positive and the JSON root is an object. |
| `detection_configuration_versions` | PK `(project_id, version_no)`. FK `(project_id)` to `projects(project_id)`. Required FK `(project_id, authorization_version_no)` to `authorization_model_versions(project_id, version_no)`. Optional FK `(project_id, openapi_version_no)` to `openapi_specification_versions(project_id, version_no)`. | Unique `(project_id, schema_version, content_sha256)`. FK indexes `(project_id, authorization_version_no)` and `(project_id, openapi_version_no)`. Row and schema versions are positive and the JSON root is an object. |

A project has zero or more versions in each stream. Each authorization or specification version can support zero or more configurations. All six application FKs use `ON DELETE RESTRICT ON UPDATE RESTRICT`. Each project FK in a version table uses the primary-key prefix as its supporting index. The widest new declared key is the owner listing index at up to 1,052 bytes of column data (1,020 + 8 + 8 + 16), below the 3,072-byte limit for 16 KiB InnoDB Dynamic. [MySQL foreign keys](https://dev.mysql.com/doc/refman/8.4/en/create-table-foreign-keys.html) · [InnoDB limits](https://dev.mysql.com/doc/refman/8.4/en/innodb-limits.html)

When `openapi_version_no` is SQL NULL, MySQL skips that composite FK and still enforces the separate project FK. Each populated reference matches the parent by project and version, preventing cross-project links. Parent checks and the FKs enforce positivity for populated reference numbers. This preserves the Phase 10.1 invariant without placing a CHECK on columns subject to explicit referential actions. [Nullable composite FKs](https://dev.mysql.com/doc/refman/8.4/en/ansi-diff-foreign-keys.html) · [CHECK restrictions](https://dev.mysql.com/doc/refman/8.4/en/create-table-check-constraints.html)

### Identity compatibility

Phase 10.2.2 replaced the original `utf8mb4_bin` proposal with the Identity baseline's `utf8mb4_0900_ai_ci`. The DDL copies the baseline's required `VARCHAR(255)`, character set and collation. The reported deployed key type, nullability and charset match. Confirm the exact deployed collation, primary key and InnoDB engine before creation. Earlier verification results cover the reported Identity checks. Phase 10.2.3 checks Identity table presence and the ownership dependency.

The existing EF model exposes a legacy `ApiProject` with GUID, name, base URL and a single OpenAPI document. Platform ownership and version rows require a future mapping and owner-scoped reads and writes. The existing configuration input, validated in-memory snapshot, authorization rules and OpenAPI mapping/inspection contracts remain separate from these physical rows. Modeled test identities, organizations, resources, ownership and relationships live in the versioned model JSON and have no Identity join.

## Versioning responsibilities

Future Application and Infrastructure persistence must append versions transactionally within each project stream and enforce owner scope and archive policy. SQL protects referenced history through restrictive FKs. Authorized SQL writers could still modify payloads or remove unreferenced rows, so append-only behavior and retention require application policy and suitable database privileges.

Validate document schemas, supported schema versions, modeled identities and relationships, referenced rules, mappings and configuration semantics before storing snapshots. Reject credentials, authentication secrets and credential references, including secrets in OpenAPI content. Accept the exact validated spec bytes used by the workflow, with any explicitly sanitized bytes admitted as a separate version. Validate digests in the writer. Hash the canonical configuration with both dependency references and compare admitted content before reusing an existing version. A digest uniqueness constraint enforces deduplication scope. Native JSON enforces valid JSON syntax, and the CHECKs enforce an object root. Neither establishes domain validity or content integrity. Historical selection uses explicit version numbers.

## Manual MySQL Workbench execution

1. Connect to `127.0.0.1:3310` in Workbench using an existing permitted account for `bola`. The reported Docker container is `boladetector-mysql-1` and its internal port is 3306. Select `bola` as the default schema.
2. In the current connection, inspect the server version, session settings and schema metadata. Confirm MySQL 8.4.13, schema `bola`, 16,384-byte InnoDB pages and enabled foreign key checks. Refresh the Schemas panel and confirm that none of the four application tables is present. Run the local read-only `001_identity_schema_verify.sql` if the previous results are unavailable or the schema may have changed. Verify that `AspNetUsers.Id` is the single-column primary key in InnoDB, with required `varchar(255)`, `utf8mb4` and `utf8mb4_0900_ai_ci`. Investigate any mismatch before applying the DDL.
3. Use **File → Open SQL Script** to open the local `002_project_configuration_schema.sql`. Enable stop on script error, execute the script once after Identity, and inspect the Action Output for four successful table creations. Refresh Schemas.
4. With `bola` selected, open and execute the local read-only `002_project_configuration_schema_verify.sql`. Expect one environment PASS, 11 table PASS rows (four application and seven Identity), 25 column PASS rows, ten index PASS rows, six FK PASS rows, 11 CHECK presence and enforcement PASS rows, and one owner-key compatibility PASS. Compare the displayed CHECK clauses by meaning and the four table definitions to the local DDL for unexpected keys or constraints.

If DDL fails, stop execution and record the first error. MySQL commits successful creates individually. Use the preflight table inventory, then `SHOW CREATE TABLE` for each present application table and `AspNetUsers`. Compare them with the scripts and inspect the Workbench Action Output. After resolving the cause and confirming the already-applied definitions, execute only the missing statements in dependency order, then run the full read-only verifier. Preserve the Identity tables and existing volume.

## Validation status and limitations

The scripts were reviewed statically against Phase 10.1, the Phase 10.2.2 Identity baseline and MySQL 8.4 documentation. The phase introduces SQL and documentation only. No solution build or NUnit suite was run for this increment. Live DDL execution, deployed metadata, permission checks, and data-level constraint behavior remain unverified. EF Core reverse engineering, UUID round-trip tests and application persistence integration belong to later phases.
