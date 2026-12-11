# Detection run HTTP contract

**Submission, listing and details implemented through Phase 10.5.3.** All paths are relative to `/api/projects/{projectId}/detection-runs`. Public history is managed-only. Historical and analysis rows retain their existing storage and receipt contracts.

| Method and path | Contract |
| --- | --- |
| `POST /` (collection) | Accepts UTF-8 `application/json` up to 4 KiB including streamed input. Body is `{"configurationVersion":3}` with exactly one positive unsigned 32-bit integer. Returns `201 Created`, the persisted submitted summary and `Location` at the run item. |
| `GET /` (collection) | Returns `200` with `items` and nullable `nextCursor`. |
| `GET /{runId}` | Returns `200` with the same safe projection, independent of related reports or findings. |
| `POST /{runId}/cancel` (proposed) | Empty body. Returns `200` with a newly or previously cancelled row, or `202` with the current running summary and item `Location` after a live cancellation signal is accepted. The item remains authoritative. Running cancellation becomes available with the designated executor. |

Submission durably records intent to use the selected configuration. The service checks association and defers configuration content, compatibility and execution eligibility to future preparation. POST is non-idempotent and each accepted submission creates a server-generated UUID. The `Location` URI resolves to the item endpoint. If the response is lost, the insert may already have committed. Consult the scoped list before considering a new submission.

The exact immutable configuration is looked up by project and version; the latest is never selected implicitly. Missing keys in this project and keys existing only elsewhere have the same response. Reject duplicate or unknown properties, incorrectly typed keys and any attempt to assign owner, status, UUID, timestamps, profile, credentials or verdict. The response includes metadata only. Dependency version numbers come from the referenced configuration.

```json
{
  "projectId": "e9a40dd8-6a50-4d16-b67a-67134494840f",
  "runId": "2158914c-7168-4954-85f5-3af6eb8f9b02",
  "kind": "managed",
  "status": "submitted",
  "configurationVersion": 3,
  "authorizationModelVersion": 2,
  "openApiSpecificationVersion": null,
  "createdAt": "2026-12-10T10:15:00.000000Z",
  "startedAt": null,
  "finishedAt": null
}
```

Order by `created_at DESC, run_id DESC` using the repository UUID byte order. Use an exclusive versioned opaque cursor with the last time and UUID, project and filter binding, and fetch one extra row. Validate it independently of authorization. Accept `limit` 1–100, default 25, plus optional exact managed `status` and positive `configurationVersion`. Reject duplicate and unknown parameters. Always apply trusted owner and project predicates. Changes between pages may change membership; there is no snapshot guarantee.

For example, `GET ?status=submitted&limit=25` returns `{"items":[],"nextCursor":null}` when there are no matching runs. An opaque continuation is returned only when a further matching row exists.

Both GET routes accept active and archived projects and require no antiforgery token. Managed status filters are case-sensitive and support `submitted`, `running`, `completed`, `incomplete`, `failed` and `cancelled`. A cursor can be reused with a different limit and the same project and filters.

| Status | Public error |
| --- | --- |
| 400 | `https_required` where handler reached, `invalid_antiforgery`, or `invalid_request` for malformed body, selectors other than resource UUIDs, filters or cursor |
| 401 | `authentication_required` |
| 404 | `project_not_found` for missing, malformed or inaccessible project. `run_not_found` for missing, malformed or out-of-scope managed run in a readable project. |
| 409 | `project_archived` for submission; `run_state_conflict` for impossible cancellation; `cancellation_unavailable` for running cancellation when the executor cannot accept it |
| 413 / 415 | `body_too_large` / `unsupported_media_type` |
| 422 | `invalid_version_reference` for an unresolved same-project configuration. `invalid_document` for incompatible execution input is reserved for later validation. |
| 503 | `platform_unavailable` for handled persistence failures |

Use the existing sanitized problem envelope and no-store on success and errors. Require HTTPS and the Identity application cookie. Both POST routes require antiforgery. No credentials, destination overrides, raw protected responses, report JSON, internal exception details or verdicts appear here.
