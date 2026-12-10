# Phase 10.4.6 — Authorization Model Management

The worktree started clean at `e445bd5` (Implement secure OpenAPI specification management). Phase 10.4.5 was committed. Its recorded sandbox baseline contains 737 tests, with 712 passing and 25 MySQL cases skipped. The owner reported a subsequent successful local run with MySQL. Exact local counts are unavailable.

Reviewed repository instructions, architecture rules and checklist, glossary, Database First design and ingestion contract, Phase 7 model mapping and configuration validation, the immutable snapshot, Phase 10.2.9 persistence, and Phase 10.4 project contracts and implementations. Source review covered model records, configuration loading and validation, the existing oracle and OpenAPI mapping, project ownership and lifecycle, the application-cookie resolver, provider errors, EF mappings and lock coordination, and the existing local and opt-in regressions.

## HTTP contract

Routes are relative to `/api/projects/{projectId}/authorization-models`.

| Route | Behavior |
| --- | --- |
| `POST` collection | Reads `{"schemaVersion":1,"model":{...}}`. Returns `201` with a version summary and item `Location`, or `200` with the verified existing summary for a duplicate. |
| `POST /validate` | Same request and active-owner admission rules. Returns `200 {"valid":true}` for valid input. Makes no row writes or allocations. Eligibility is observed at preflight. |
| `GET` collection | `200` with `{items,nextBeforeVersion}`. Descending version order, limit 1–100 (default 25), optional positive exclusive `beforeVersion`. Items omit model JSON. |
| `GET /{version}` | `200` with summary fields and the stored JSON object in `model`. Legacy payloads outside the safe public profile remain in storage and visible as summaries. The item returns `409 version_conflict` if its model cannot pass public admission. |

Summaries carry `projectId`, `version`, `schemaVersion`, `createdAt` and lowercase `contentSha256`. All responses are no-store. HTTPS and the Identity application cookie are required, and POST also requires antiforgery. Project ownership comes from the trusted platform principal. Owners of archived projects retain read access. Mutation preflight rejects an archived project with `409 project_archived`, and creation rechecks owner and active state under the lock. Missing, inaccessible or malformed project IDs share one `404 project_not_found` response. Missing and invalid version selectors use `404 version_not_found`. Database reads apply both owner and project scope.

The request limit is 1 MiB including its envelope, enforced even without a declared length. Strict UTF-8 JSON uses an envelope with exactly one integer `schemaVersion` and one object `model`. Malformed envelopes and JSON return `400 invalid_request`, unsupported media or charset returns `415`, and oversized bodies return `413`. Invalid models and unsupported schemas return `422 invalid_document` with up to eight safe error codes and paths. A conflicting digest comparison returns `409 version_conflict`; exhausted versions return `409 version_limit_reached`. Existing middleware sanitizes provider and unexpected failures. Cancellation is propagated and no uncertain write is automatically retried.

## Model semantics and admission

Schema 1 reuses the JSON model already consumed by the OpenAPI mapping loader. It uses the existing `DetectionConfiguration` model vocabulary with required `identities`, `resources`, `operations` and `rules` collections and the existing optional settings and defaults. No separate OpenAPI specification or detection configuration resource is required. The parser reuses the configuration JSON reader and constructs a `ValidatedDetectionConfiguration` snapshot, which applies existing semantic checks and freezes its lists. Optional properties retain their existing defaults. Explicit null is validated by that same profile. Model property matching is case-insensitive as in the existing loader. Duplicate property names, including case variants, unknown properties and invalid types are rejected. Public admission limits nesting to 32, JSON value nodes to 50,000 and each array to 4,096 entries before semantic validation.

The existing model stores organization IDs on identities and resources, without an independent organization registry. Relationship definitions that depend on OpenAPI mapping are outside this model shape. Existing uniqueness, owner-reference, resource type, operation, policy and baseline checks remain unchanged. No new authorization semantics, oracle behavior, or policy inference is introduced. Modeled roles, actors, organizations and ownership confer no platform permissions.

Only symbolic credential references are accepted by the existing model validator. No credentials are resolved, no platform accounts are created from model input and no target operations run. Unknown secret-bearing fields are rejected. A supplementary scan rejects obvious Basic and Bearer values, private keys, credential-bearing URIs, and apparent connection passwords. This is a heuristic and does not detect arbitrary secrets hidden in otherwise valid strings. Submit sanitized models. Stored payloads are checked with the same public admission rules before details responses.

## Digest, storage and locking

SHA-256 covers the exact UTF-8 text of the submitted `model` object, excluding the envelope. This matches the existing bundle's SHA-256 over UTF-8 `ModelJson`. No lexical canonicalization occurs before hashing. Property order, array order, numeric spelling, explicit null and omission, and in-object whitespace all affect the digest. Therefore structurally equivalent submitted models with different raw encodings can have distinct versions. The admitted JSON string and digest are immutable.

MySQL stores structured JSON and can normalize whitespace and object order. The stored digest is an admission identifier. It is not recomputed from a MySQL serialization. A digest match scoped by project and schema is verified using structural JSON comparison, ignoring object order while preserving array order. The API rejects ambiguous duplicate properties before hashing. Existing historical digests and references are not changed. A formerly admitted model may have an unsupported schema or unsafe structure for public download. Its metadata and existing references are retained.

The table uses project/unsigned version as its primary key, stores an unsigned schema number, required JSON object, binary SHA-256 and UTC microsecond timestamp, and enforces project/schema/digest uniqueness and a restrictive project FK. Validation finishes before opening the transaction. The writer acquires `ProjectRowLock`, checks current ownership and active state, and resolves a verified duplicate or allocates maximum model version plus one. It does not share an allocator with specifications. The transaction commits a single immutable row or rolls back. No schema change is needed.

The bundle writer retains its caller-provided configuration number and its existing digest encoding. Under the same lock it reuses the exact existing model when project, schema, digest and structural content match. The configuration then references that model's actual version, even when its number differs from the bundle number. Distinct models that collide with an occupied version still fail atomically. No historical references are rewritten. Phase 10.4.7 must bind the exact same-project OpenAPI and authorization model version keys when preparing a configuration.

## Changed files

| Area | Added | Updated |
| --- | --- | --- |
| API | `AuthorizationModelEndpoints.cs`, `ProjectVersionAccess.cs` | `OpenApiSpecificationEndpoints.cs`, `ProjectEndpoints.cs`, `Program.cs` |
| Application | `IAuthorizationModelStore.cs`, `ManageAuthorizationModels.cs` | |
| Infrastructure | `JsonAuthorizationModelParser.cs`, `AuthorizationModelRows.cs`, `EfAuthorizationModelStore.cs` | `JsonDetectionConfigurationLoader.cs`, `PersistenceServiceCollectionExtensions.cs`, `EfProjectPersistence.cs` |
| Tests | `AuthorizationModelTests.cs`, `AuthorizationModelApiTests.cs`, `MySqlAuthorizationModelTests.cs` | `SessionTests.cs` |
| Documentation | This implementation report | `README.md`, `project-management-api-contract.md`, `project-management-architecture.md` |

## Verification and SQL integrity

The Release build succeeded with zero warnings and errors. Solution-wide formatting verification and `git diff --check` passed. Git emitted line-ending conversion notices for six tracked files. The complete Release test suite ran with serialized MSBuild scheduling.

| Suite | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| Unit | 403 | 0 | 0 | 403 |
| Integration | 293 | 0 | 34 | 327 |
| End-to-end | 36 | 0 | 0 | 36 |
| Total | 732 | 0 | 34 | 766 |

The final worktree contains 10 modified tracked files and 11 new untracked files. The Git index is unchanged.

Tests cover parser and policy reuse, immutable admission and digest input, invalid structure and semantics, sensitive input, dry-run behavior, protected HTTP scope, pagination and historical reads. The extended opt-in HTTP workflow uses two platform accounts and checks independent model and specification histories, archive and restore behavior, and cleanup. New opt-in cases reuse the independent MySQL connections and lock barriers for distinct and duplicate submissions, both archive orders, bundle interaction in both orders, concurrent specifications, rollback and cancellation. They verify committed state and references through fresh contexts and compare all 19 table definitions and row counts after isolated cleanup.

The sandbox lacked both MySQL settings and Docker access. No physical JSON round trip, concurrency, fixture cleanup or schema comparison was executed in this phase.

All 11 local SQL scripts retained the following SHA-256 values and continued to be ignored. Git lists no tracked SQL scripts.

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

**Acceptance:** Conditionally accepted for the implemented scope, subject to the live MySQL and concurrency checks. Phase 10.4.7 remains open.
