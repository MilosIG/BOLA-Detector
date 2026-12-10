# Phase 10.4.7 — Detection Configuration Management

Phase 10.4.7 manages immutable project configuration versions and their exact version references. The worktree started clean at `8975ebd` (Implement secure authorization model management). The owner supplied a live baseline of 403 unit, 327 integration and 36 end-to-end passes, for 766 total, with 19 database tables and 11 local SQL scripts.

The design follows the repository architecture rules, project API and authorization matrix, database design and ER model, ingestion contract and Phase 10.4.5–10.4.6 reports. Existing code supplies two configuration representations, the standalone detection JSON and the local OpenAPI mapping JSON. The local mapping loader resolves an authorization-model filename. The project API resolves the exact authorized version key instead. The prepared bundle stores opaque JSON with a raw SHA-256 and an explicit version number. Its nullable specification FK remains usable by historical and standalone non-OpenAPI configurations.

## HTTP contract

All paths are relative to `/api/projects/{projectId}/detection-configurations`.

| Method | Success |
| --- | --- |
| `POST` | `201` with summary and item `Location`, or `200` with the equivalent stored summary. |
| `POST /validate` | `200 {"valid":true}`. Same admission as creation with no persistence or version allocation. |
| `GET` | `200 {"items":[...],"nextBeforeVersion":null}`. Descending version order, `limit` 1–100 (default 25), optional positive exclusive `beforeVersion`. An additional row determines whether to return the last item's version as the next boundary. |
| `GET /{version}` | `200` with summary fields and the stored `configuration` object if the exact historical dependencies and document pass public admission. |

Both POST routes take UTF-8 `application/json` up to 1 MiB, including the envelope. The exact properties are `schemaVersion`, `authorizationModelVersion`, `openApiSpecificationVersion` and `configuration`. Schema `1` is supported, authorization model version is positive and mandatory, and the OpenAPI key is mandatory with explicit null or a positive version. The configuration is a JSON object. Summaries include `projectId`, `version`, `schemaVersion`, `authorizationModelVersion`, nullable `openApiSpecificationVersion`, UTC `createdAt` and lowercase `contentSha256`. Collection queries project only summary metadata.

| Status | Conditions |
| --- | --- |
| `400` | Invalid request, pagination, JSON, encoding, version field type or antiforgery. |
| `401` | Missing or invalid application cookie identity. |
| `404` | Missing or inaccessible project (`project_not_found`), or missing item within an owned project (`version_not_found`). |
| `409` | `project_archived`, `version_conflict` (identity disagreement or unsafe historical item), or `version_limit_reached`. |
| `413`, `415` | Body size or unsupported media type. |
| `422` | `invalid_version_reference` for an unresolved dependency in the current project, regardless of whether that number exists elsewhere. `invalid_document` carries bounded stable codes and paths for incompatible schema, stored dependency content or configuration. |

Shared platform middleware returns sanitized failures. Requests require HTTPS, the Identity application cookie and the resource-based ownership check. POST also requires antiforgery. Responses use no-store. Owner reads include archived projects. Both POST operations require an active project. Dry-run eligibility is observed at preflight, and writes recheck it under the project lock. Modeled identities, organizations and rules confer no platform permissions.

## Validation and architecture

- With a null specification reference, the existing detection JSON parser and immutable snapshot validator validate the direct configuration. Its embedded model must structurally equal the referenced, separately validated model. Object property order is immaterial. Array order, values, and explicit fields must match. Defaults and differently cased field names are not rewritten.
- With a positive specification reference, provide mapping version 1 with `resources`, `relationships` and `operations`. The envelope replaces the file-oriented `authorizationModel` field. The mapping parser rejects that field and other unknown member names. The existing in-memory OpenAPI upload inspector checks format, supported versions, and reference restrictions. The workflow then performs discovery, explicit mapping, coverage, logical verification planning and stage consistency checks against the same validated model snapshot. Existing operation, resource, identifier, rule, relationship, exclusion and context checks apply. Complete mappings with explicit exclusions or logical coverage gaps can be stored. They are not a declaration of execution readiness.
- Strict JSON admission rejects case-insensitive repeated document keys, limits document depth to 32, limits individual arrays to 4,096 entries, and limits traversal to 50,000 values. Reads allow up to 2 MiB of stored JSON to accommodate MySQL serialization overhead. OpenAPI coverage is bounded to one million aggregate model identity/resource comparisons across mapped operations. The existing secret heuristic rejects obvious inline credentials and is not a guarantee against arbitrary secrets in strings.
- The API shares JSON and project-version admission. Application coordinates exact dependency reads and validation through ports, holds the admitted JSON and selected version keys in immutable records, and passes the frozen model snapshot to the persistence port. Infrastructure owns JSON handling and EF storage. Domain and Engine semantics are unchanged. Validation performs no filesystem lookup, remote reference retrieval, target request generation, target HTTP request, credential resolution or run creation.

## Persistence, identity and historical compatibility

The existing `detection_configuration_versions` mapping uses project/version as primary key, a unique project/schema/digest index, restrictive same-project dependency FKs, a nullable OpenAPI version, an object-valued JSON column, and a microsecond UTC timestamp. No mapping or schema alteration is required.

After validation the standalone store acquires the existing owner-scoped project-row lock. It rechecks owner, active state and existence of the exact dependency keys. The referenced content is immutable. Duplicate detection runs before allocation, then the store allocates the current project's highest configuration version plus one, checks exhaustion and commits one row. Other project writers share this lock. Cancellation is propagated and a commit with an uncertain outcome is not automatically retried.

A standalone digest is SHA-256 over the ASCII domain string `BolaDetector/detection-configuration/1` plus a zero delimiter, then big-endian UInt16 schema and two UInt32 dependency keys in authorization/OpenAPI order (zero encodes null), then the original UTF-8 configuration object. This preserves exact lexical submission identity. Structurally equivalent input with different whitespace can receive a separate version. A digest match additionally requires exact dependencies and structural JSON equality, which accommodates object reordering and whitespace normalization on MySQL retrieval. The digest is an admission identifier, so API clients cannot recreate it from a reserialized response.

Prepared bundles continue writing the legacy SHA-256 of the exact configuration JSON. Standalone admission also probes that legacy digest and reuses the row only if references and structural content match. A legacy digest with different references cannot block a distinct standalone identity. A bundle may reuse a standalone row when it resolves existing immutable dependencies and the row matches the exact originally requested configuration number, schema, content and references. Bundle version conflicts continue to fail atomically. No history or references are rewritten. Rows that fail public detail admission still appear as version summaries.

## Files

| Area | Added | Updated |
| --- | --- | --- |
| API | `DetectionConfigurationEndpoints.cs`, `ProjectJsonAdmission.cs` | `AuthorizationModelEndpoints.cs`, `ProjectEndpoints.cs`, `Program.cs` |
| Application | `IDetectionConfigurationStore.cs`, `ManageDetectionConfigurations.cs` | |
| Infrastructure | `EfDetectionConfigurationStore.cs`, `JsonManagedConfigurationParser.cs` | `EfProjectPersistence.cs`, `JsonAuthorizationModelParser.cs`, `PersistenceServiceCollectionExtensions.cs` |
| Tests | `DetectionConfigurationIdentityTests.cs`, `DetectionConfigurationApiTests.cs`, `MySqlDetectionConfigurationTests.cs` | |
| Documentation | This report | `README.md`, project management architecture, API contract and authorization matrix |

## Verification and acceptance

The Release build and solution formatting verification succeeded with zero build warnings and errors. Git's whitespace check passed. Git emitted LF/CRLF conversion notices for seven tracked files. This phase adds 24 cases (6 unit, 9 HTTP integration and 9 opt-in MySQL integration) and leaves the existing test cases intact.

| Release test suite | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| Unit | 409 | 0 | 0 | 409 |
| Integration | 302 | 0 | 43 | 345 |
| End-to-end | 36 | 0 | 0 | 36 |
| **Total** | **747** | **0** | **43** | **790** |

The MySQL connection was not configured in the sandbox, and the Docker server was inaccessible. The live cases use independent connections with transaction barriers and check stored keys, version allocation, bundle compatibility, cancellation and rollback. Their fixture cleanup targets the synthetic owner and project, with comparison of physical table definitions and row counts before and after. Live JSON round trips, locking behavior, the physical metadata comparison and fixture cleanup remain unverified until the owner reruns the full suite using the existing opt-in connection. No MySQL schema, volumes or scripts were changed.

All 11 local SQL scripts remained ignored via `BolaDetector/.gitignore`. Git lists zero tracked SQL scripts. The worktree contains 10 modified and 10 new untracked files. The Git index is unchanged, and nothing was committed or pushed.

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

**Acceptance:** Conditional on the outstanding live MySQL verification. Phase 10.4.8 remains open.
