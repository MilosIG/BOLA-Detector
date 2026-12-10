# Phase 10.4.5 — OpenAPI Specification Management

The worktree started clean at `18d0c47` (Implement secure project updates and archiving). The owner independently verified the preceding 713-test baseline with active MySQL, including the Phase 10.4.4 locking cases. This phase has its own verification record below.

Reviewed repository instructions, architecture rules and checklist, glossary, Database First design and ingestion contract, Phase 7 inspection, discovery and mapping, backend persistence, project management design, and Phase 10.4.4. Source review covered the inspector, bounded JSON/YAML preflight and diagnostics, project endpoints and policy, all project write ports, project-row coordination, EF entity and mapping, DI, and existing parser, authorization, lifecycle and live MySQL tests.

## HTTP contract

Routes below are relative to `/api/projects/{projectId}/openapi-specifications`.

| Method and path | Behavior |
| --- | --- |
| `POST` collection | Raw UTF-8 `application/json` or `application/yaml`. `201` with version summary and metadata `Location` for a new specification. `200` with the existing version summary for a verified duplicate. |
| `GET` collection | `200` with `{items,nextBeforeVersion}`. Descending version order, `limit` of 1–100 (default 25), and optional positive `beforeVersion` as an exclusive boundary. One extra metadata row determines the continuation. Duplicate or unknown query parameters return `400 invalid_request`. |
| `GET /{version}` | `200` with a summary containing `projectId`, `version`, `createdAt`, lowercase `contentSha256`, `format` and `contentLength`. |
| `GET /{version}/content` | `200` with the exact stored bytes and corresponding media type, a server-generated attachment filename and `X-Content-Type-Options: nosniff`. |

Identity application cookies and HTTPS are required. Upload also requires the existing antiforgery token. Read permits active and archived owners. Upload checks ownership and archive eligibility before admission and checks both again under the write lock. An owned archived project returns `409 project_archived` even for a duplicate. An inaccessible, missing or malformed project returns the same `404 project_not_found`. Invalid or missing version numbers under an accessible project return `404 version_not_found`. All reads apply both project and owner scope at the store. Individual versions also require the exact composite version key. Responses use `Cache-Control: no-store`.

An unsupported media type or charset returns `415 unsupported_media_type`. An oversized request returns `413 body_too_large`. Invalid content returns `422 invalid_document` with up to eight stable diagnostic codes. The response omits submitted values, input fragments and parser exception details. Inconsistent duplicate content or format returns `409 version_conflict`; exhausted unsigned version numbers return `409 version_limit_reached`. Provider errors use the existing sanitized platform response. There are no automatic write retries.

## Admission, content and integrity

HTTP reads at most 1,048,577 bytes, including when content length is absent. An admitted document occupies 1–1,048,576 raw bytes. The application decodes strict UTF-8 and removes an optional leading BOM only from the parser input. Storage, digest and downloads retain that BOM, line endings, whitespace and property order. Media type is normalized to the existing `json` or `yaml` token. SHA-256 covers the exact admitted bytes and is calculated server-side. Semantically equivalent documents in different encodings or formatting can have distinct versions.

The in-memory upload adapter runs the existing OpenAPI 3.0.x inspector. Its preflight rejects malformed or duplicate-key documents, YAML aliases and anchors, excess depth (64) or nodes (50,000), unsupported versions and unsupported reference forms. Only the inspector's established internal component references are accepted. The reader has external resolution and external loading disabled. Upload does not fetch URLs, read referenced files, execute API operations, or infer authorization. File-oriented CLI inspection retains its existing behavior.

Upload adds a conservative scan of the bounded syntax tree for credential fields and examples, obvious authorization literals and private keys, explicit private markers, and credential-bearing HTTP URLs. Suspicious content is rejected rather than redacted. Arbitrary prose, samples and encoded data can still contain confidential content. Uploaders must sanitize their specifications. Existing internal bundle data predates this upload policy and is served to its owner as an attachment. Content retrieval verifies the stored digest against the bytes before serving.

## Persistence and lifecycle coordination

The existing table stores `project_id BINARY(16)`, positive `version_no INT UNSIGNED`, `media_type`, `content MEDIUMBLOB`, `content_sha256 BINARY(32)` and `created_at DATETIME(6)`. Its composite primary key and project-local digest uniqueness are unchanged. Metadata queries project the digest and byte length rather than loading the blob. Downloads retrieve only one scoped version.

The upload use case finishes input preparation before the transaction. Infrastructure acquires the existing owner-scoped project row lock in a read-committed transaction, checks active state, looks up the digest and checks exact bytes and format. A match returns the existing row without allocating or writing. A byte or format mismatch is treated as a conflict, including identical bytes submitted under a different format token. New uploads allocate the project-local maximum version plus one under the lock and commit one immutable row. The server timestamp uses UTC with microsecond precision. Rollback and cancellation release the lock. An upload that commits before archive stays readable. An archive that commits first blocks a queued upload. Restoring permits subsequent writes.

The bundled writer still uses the caller-supplied number for its model and configuration. It keeps allocating that same number to a new, distinct specification, so an occupied number for distinct content still causes the original atomic failure. Before inserting, it now checks the existing project digest under the shared lock and binds the configuration FK to the exact existing specification version when format and bytes match, even when that version number differs from the bundle number. This resolves the standalone/bundle collision without changing legacy keys or rewriting any stored reference. Mismatched bytes or format fail the bundle. Later configuration management should resolve an exact same-project specification version and retain that immutable key.

## Verification

Tests cover real in-memory inspector reuse, strict encoding, byte and digest preservation, store outcomes, protected-cookie HTTP endpoints, approved response shapes, page boundaries, scoped reads, archive and restore behavior, and sanitized input and provider failures. The opt-in HTTP fixture covers two accounts and independent project histories, physical JSON/YAML round trips, archive rejection, historical reads and restoration. The new opt-in cases use independent MySQL connections, the existing lock barriers and a separate lock probe for distinct and duplicate uploads, both archive orders, both standalone/bundle orders, rollback and cancellation. Fresh contexts check committed bytes, digests, versions and configuration references. Scoped cleanup compares all 19 physical table definitions and row counts.

Added 8 unit and 16 integration cases, including 8 opt-in concurrency cases. Extended one existing opt-in HTTP case and removed none. Initial verification caught a resource-constructor compile error and initializer formatting, both corrected. The final Release build had zero warnings and errors. Formatting and whitespace checks passed. The serial suite passed 391 unit, 285 integration and 36 end-to-end tests, for 712 passing, zero failing and 25 MySQL cases skipped. A connection-free provider test confirmed server-side byte-length translation. The test process disabled Windows Event Log output under sandbox permissions.

Neither MySQL connection setting was available and Docker access was denied. No physical database, concurrency, cleanup or row-count checks ran in this sandbox.

## Local SQL integrity

The before-and-after SHA-256 snapshots matched for all 11 SQL files under `database/scripts`. All 11 remained ignored and Git listed zero tracked SQL files.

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

**Acceptance:** Conditionally accepted for the implemented scope, subject to live MySQL persistence, concurrency, configuration-reference compatibility and cleanup verification. Phase 10.4.6 remains open.
