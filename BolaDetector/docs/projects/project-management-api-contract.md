# Project management HTTP contract

The project, OpenAPI specification, authorization model and detection configuration routes are implemented. The [authorization matrix](project-management-authorization-matrix.md) defines the lifecycle decisions and the [architecture](project-management-architecture.md) defines the storage boundaries.

## Common rules

Every route requires HTTPS and the Identity application cookie. Unsafe requests require the existing antiforgery cookie and `X-CSRF-TOKEN`. A same-origin frontend obtains the token from `GET /api/auth/antiforgery` after session changes. The API derives owner scope from the authenticated Identity ID. A request-supplied owner or role is outside the contract.

Send JSON as UTF-8 `application/json` where required. Reject unknown and duplicate fields in command envelopes and require the declared fields and types. Name commands have a 4 KiB request limit. JSON version commands have a proposed 1 MiB request limit, including the envelope, and bounded parser depth and complexity. Apply byte limits to streamed or chunked requests as well. OpenAPI uploads use a separate raw-byte limit. Archive and restore take no payload. Dates are UTC ISO 8601 timestamps with up to six fractional digits. Project IDs are nonempty UUID strings. Version numbers are JSON integers from 1 to 4,294,967,295 and schema versions are positive unsigned 16-bit integers from the supported profile.

All responses, including problems and content downloads, use `Cache-Control: no-store`. Errors use `application/problem+json` with a fixed public `title`, `status` and stable `code`. Validation may add bounded `errors` entries with a safe field or path and a diagnostic code. Omit submitted secrets, raw documents, underlying database details, owner IDs and stack traces.

| Status | Contract |
| --- | --- |
| `400` | `https_required` if an HTTP request reaches a handler, `invalid_antiforgery` for unsafe cookie requests, or `invalid_request` for malformed input, invalid names or malformed paging inputs. The cookie policy may challenge HTTP before invoking the handler. |
| `401` | `authentication_required` for missing, rejected or invalid platform identity. API problems replace login redirects. |
| `403` | `access_denied` for an authenticated non-resource permission failure where disclosure is acceptable. |
| `404` | `project_not_found` for the same response whether a project is missing or outside caller scope. A malformed project selector follows the same rule. An absent or malformed child version under a readable project returns `version_not_found`. |
| `409` | `project_archived` for an active-only command by the actual owner, `version_conflict` for inconsistent duplicates or unrecoverable allocation conflicts, or `version_limit_reached` at stream exhaustion. |
| `413`, `415` | Body size or content type rejection with `body_too_large` or `unsupported_media_type`. |
| `422` | `invalid_document` or `invalid_version_reference` for well-formed but inadmissible content or unresolved dependencies. A missing same-project reference and a reference that only exists elsewhere receive the same response. |
| `503` | Sanitized `platform_unavailable` for handled persistence unavailability or exhausted transient retries. A client must reconcile uncertain creation outcomes before resubmission. |

Example resource failure envelope: `{"title":"Project not found.","status":404,"code":"project_not_found"}`.

## Project operations

`ProjectDetails` and the managed list item have `id`, `name`, `createdAt` and `archivedAt` (nullable). The frontend derives active state from the nullable field. The API never serializes EF entities or returns the owner identifier.

| Method and route | Request and response | Persistence and concurrency |
| --- | --- | --- |
| `POST /api/projects` | `{"name":"Example API"}` → `201 Created` with `ProjectDetails` and `Location: /api/projects/{id}`. Reject invalid name or body, unauthenticated caller, CSRF failure or unavailable store. | Validate the shared name rule, use the trusted owner, assign UUID and timestamp, and commit one insert through the existing create port. The owner FK covers account deletion races. Repeated POSTs can create distinct projects. |
| `GET /api/projects` | Existing `200` list by default. Explicit `view=managed` opts into the bounded management representation below. | One owner-filtered read, with paging in SQL for the managed view. Archived projects remain readable. |
| `GET /api/projects/{projectId}` | No body → `200` with `ProjectDetails`; generic project `404` for inaccessible or missing project. | Owner-scoped projection by UUID in either state, with no write transaction. Combine read authorization and projection where possible. |
| `PATCH /api/projects/{projectId}` | `{"name":"New name"}` → `200` with updated `ProjectDetails`. Accept only the name field and require the same validation as creation. An unchanged name succeeds. Owner of archived project receives `409`. | Read requirement checks ownership before the command. Active state and ownership are checked under the shared write lock. Concurrent valid renames are last committed write wins. |
| `POST /api/projects/{projectId}/archive` | No body → `200` with current `ProjectDetails`. A repeated archive keeps the existing timestamp. | The lifecycle requirement admits the owner in either state. Acquire the project row lock and set archive time only for an active project. |
| `POST /api/projects/{projectId}/restore` | No body → `200` with current `ProjectDetails`. A repeated restore leaves an active project unchanged. | Use the lifecycle requirement and the same row lock. Clear the archive timestamp if needed. |

All individual mutations also use the common authentication, antiforgery, size and scoped `404` rules. An archive conflict is returned only after establishing ownership. A state transition and the success representation come from the same transaction. Responses describe state at commit and can be superseded by later operations.

If the create port detects that the authenticated account disappeared before insertion, return the generic authentication problem. A confirmed owner-FK failure from the same race maps to that problem. Other integrity and provider failures use their applicable safe error mapping.

## Collection compatibility and paging

The current bare array contains `id`, `name`, `baseUrl` and `openApiDocument`. The latter two serialize as empty strings because the database query only sets `Id` and `Name`. Keep the bare array and its existing membership for clients that omit `view`. It remains unbounded and has no ordering guarantee.

`GET /api/projects?view=managed` opts into `{"items":[...],"nextCursor":null}`. In this view, `state=all|active|archived` defaults to `all`; `limit` defaults to 25 and ranges from 1 to 100; `cursor` is optional. Reject unknown view values or invalid managed paging values. Order by `created_at` descending and project UUID bytes descending as the tie-breaker. Fetch one extra row to find the next page. The opaque, versioned cursor contains the last ordering key and filter. Validate its shape and filter and apply the current owner predicate on every page. The cursor has no authorization authority. Inserts or archive changes between requests can change membership. The read does not promise a fixed snapshot across pages.

The owner/archive/creation index provides owner scoping and supports the active subset where archive time is null. All-state and non-null archive scans can require a database sort because archive time precedes creation in the index. Verify plans in 10.4.3. Initial delivery omits name search. A later optional prefix filter should define literal matching under the column collation, escape wildcard characters and measure the plan. There is no name index or need for a count query in the current schema.

Query keys are case-insensitive and values are exact. Duplicate keys or unsupported managed parameters, including name search, custom sort and offsets, return `400 invalid_request`. A cursor is filter-bound and can be used with a different limit. Project details accepts a nonempty hyphenated UUID. The Phase 11 frontend should use the explicit managed view for paging and follow `Location` after creation. Retire the legacy shape only with a documented, separately versioned migration when existing consumers are accounted for.

## Immutable version operations

The paths below are relative to `/api/projects/{projectId}`. Version reads admit active and archived owners. Create and validate commands require an active owner. Creation applies the shared transaction, duplicate and allocation rules. Lists and item reads use project-scoped projections. Cross-owner or missing projects disclose no version metadata. Every mutation uses the common HTTPS, cookie, antiforgery and error contract.

| Paths | Proposed request | Success response |
| --- | --- | --- |
| `POST /openapi-specifications` | Raw UTF-8 bytes with `application/json` or `application/yaml`, 1–1,048,576 bytes. Validate the supported OpenAPI profile and the upload admission rules. The server maps the media type to the stored token and allocates a version. | `201` with `SpecificationVersion` and metadata location, or `200` with the existing matching version for a verified duplicate. |
| `GET /openapi-specifications`, `GET /openapi-specifications/{version}` | No body. Collection takes bounded version paging. | `200` with a page of `SpecificationVersion` or a single `SpecificationVersion`. |
| `GET /openapi-specifications/{version}/content` | No body. | `200` with exact admitted bytes using the accepted content type, `Content-Disposition: attachment` with a server-derived filename and `X-Content-Type-Options: nosniff`. No client filename is stored. |
| `POST /authorization-models` | `{"schemaVersion":1,"model":{...}}`. The model uses the existing detection model JSON vocabulary and must pass structural and semantic admission. | `201` with `ModelVersion` and item location or `200` with the verified existing version. |
| `POST /authorization-models/validate` | Same envelope as creation. Validate the current scope and model without making any persistence write or allocating a version. | `200` with `{"valid":true}` for accepted input. Invalid content uses the common `422` envelope. |
| `GET /authorization-models`, `GET /authorization-models/{version}` | No body. Collection takes bounded version paging. | `200` with a page of summaries or a single `ModelVersion` with `model`. |
| `POST /detection-configurations` | `{"schemaVersion":1,"authorizationModelVersion":3,"openApiSpecificationVersion":null,"configuration":{...}}` illustrates the envelope. Require both reference properties and permit explicit null for OpenAPI. Resolve dependencies within the project before admission and recheck inside the transaction. | `201` with `ConfigurationVersion` and item location or `200` with the verified existing version. |
| `POST /detection-configurations/validate` | Same envelope and active-owner admission as creation. Checks the exact same-project dependencies and content without a write or version allocation. | `200` with `{"valid":true}` for admitted input. |
| `GET /detection-configurations`, `GET /detection-configurations/{version}` | No body. Collection takes bounded version paging. | `200` with a page of summaries or a single `ConfigurationVersion` with `configuration`. |

Every version summary has `projectId`, `version`, `createdAt` and the persisted `contentSha256` as 64 lowercase hexadecimal digits. `SpecificationVersion` adds `format` and `contentLength`. `ModelVersion` adds `schemaVersion`. `ConfigurationVersion` adds `schemaVersion`, `authorizationModelVersion` and nullable `openApiSpecificationVersion`. Lists and POST receipts carry summary fields only. JSON item responses include the relevant stored object, omitting secrets and internal provenance. The stored JSON digest is an admission identifier and is not promised to match JSON reserialized for download.

Version collections use `limit` of 1–100 (default 25) and optional positive `beforeVersion` as an exclusive boundary, with version descending. Return `{"items":[...],"nextBeforeVersion":null}` with the last returned version as the next boundary when another row exists. No lists include the binary or JSON content body. Owner checks and child reads apply the actual project ID and version together. No route downloads or runs anything from a source named inside a specification, model or configuration.

OpenAPI duplicates require matching bytes and the stored format. The digest is over the complete admitted byte sequence, including any UTF-8 BOM. A digest match with inconsistent bytes or a different format returns `409 version_conflict`. Upload diagnostics expose bounded error codes without submitted text. [OpenAPI specification implementation](../implementation-v10-4-5-openapi-specification-management.md)
