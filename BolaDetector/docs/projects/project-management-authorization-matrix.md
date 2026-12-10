# Project management authorization matrix

The platform independently authenticates the Identity application cookie and resolves the configured opaque identifier with `CurrentPlatformUser`. Project decisions come from owner-scoped persisted state. Model actors, modeled organizations, project body fields and query parameters confer no platform authority.

| Operation | Valid platform caller, no target | Active owner | Archived owner | Authenticated non-owner | Missing project | Unauthenticated or invalid identity |
| --- | --- | --- | --- | --- | --- | --- |
| Create a project | Allow, assign caller as owner | N/A | N/A | N/A | N/A | `401` |
| List projects | Allow, return caller's rows only | Included subject to filters | Included subject to filters | Other owners' rows omitted | Omitted | `401` |
| Read project details | N/A | Allow | Allow | `404` | `404` | `401` |
| Rename project | N/A | Allow | `409` | `404` | `404` | `401` |
| Archive project | N/A | Transition | Idempotent success | `404` | `404` | `401` |
| Restore project | N/A | Idempotent success | Transition | `404` | `404` | `401` |
| Create OpenAPI specification version | N/A | Allow | `409` | `404` | `404` | `401` |
| List or read OpenAPI version metadata or content | N/A | Allow | Allow | `404` | `404` | `401` |
| Create or validate authorization model version | N/A | Allow | `409` | `404` | `404` | `401` |
| List or read authorization model versions | N/A | Allow | Allow | `404` | `404` | `401` |
| Create detection configuration version | N/A | Allow | `409` | `404` | `404` | `401` |
| List or read detection configuration versions | N/A | Allow | Allow | `404` | `404` | `401` |

An allow decision assumes valid transport and command input. HTTPS and antiforgery remain mandatory for unsafe requests. For individual resource operations, validate identity before checking existence. Return the same project `404` code, title and response structure for nonexistent and other-owner projects. Return `409 project_archived` only after ownership is established. An owned project with an absent version returns `404 version_not_found`. A missing or cross-project dependency returns the same scoped `422 invalid_version_reference` after the owner and active-state checks. Keep diagnostics safe and avoid treating uniform responses as a timing guarantee. Reserve `403` for non-resource permission denials where disclosure is acceptable.

## Existing and proposed enforcement

- **Existing HTTP enforcement.** Both collection views use the application cookie and a database-filtered owner query with no per-project authorization calls. Creation requires the cookie and antiforgery, derives the owner from the authenticated identity and checks account existence at the insert boundary. Details applies Read through the existing handler with a single owner-scoped projection.
- **Existing reusable requirement.** `ProjectOwnerHandler` authorizes Read in either state and Append for active projects. It denies unsupported operations.
- **Proposed individual-resource integration.** Use Read for individual project or version reads, with a combined owner-scoped projection where equivalent. Reuse the existing active-project Append authorization for version creation and rename. For a dry-run model validation use the same active-owner eligibility check and report eligibility observed at admission.
- **Proposed lifecycle extension.** Add a narrow `ChangeLifecycle` operation admitted for owners in both states. Application still selects a specific archive or restore command. Append's archive restriction must not block restore. The operation grants no additional edits or writes to child resources.
- **Final boundary.** A policy decision can reject early. Every mutation rechecks origin, scope and eligibility against the locked project row, and every child query uses the actual project and version key. The database uses the existing Identity collation. Keep canonical IDs from the trusted cookie and preserve the restrictive foreign keys. There is no implicit elevation when a caller knows a project or version identifier.
