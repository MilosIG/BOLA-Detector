# Phase 10.3.1 — Authentication architecture and security audit

The audit started on clean commit `7dfee15`, which contains the Phase 10.2.9 implementation. Source inspection confirmed the existing ASP.NET Core 8 Identity cookie and opaque bearer configuration, the framework routes mounted at `/auth`, and the owner-scoped project listing. The previous phase established the 19-table Database First baseline and reported 584 passing tests.

The [authentication architecture](security/authentication-architecture.md) defines the proposed same-origin cookie design and API. The [security audit](security/authentication-security-audit.md) separates current framework behavior, application behavior, deployment assumptions and deferred controls. No source, tests, project dependencies, deployment configuration or database files changed during this phase.

## Architectural decisions

- Use the standard Identity application cookie for the React browser client and a same-origin HTTPS entry point. Keep Data Protection in the framework and require antiforgery validation for unsafe requests.
- Replace the blanket Identity route group with an explicit platform route set in the subsequent implementation phases. Preserve the existing Identity store and schema. Record any client compatibility requirement before changing the route surface.
- Keep platform accounts and modeled test identities separate. API authenticates HTTP requests and resolves the trusted Identity owner. Application accepts trusted caller context through its contracts. Infrastructure persists and scopes records. Domain and Engine carry no platform authentication dependency.
- Treat the unique normalized username as the database arbiter for initial email-as-username registration. This decision requires an invariant across supported account writers and legacy data review. Any independent email uniqueness constraint would require separate Database First approval.
- Prioritize restricted route exposure, credential throttling, CSRF controls, TLS and a defined session lifetime before public deployment. No administrator, sharing, external-provider or custom credential cryptography work is planned.

## Remaining Phase 10.3 work

| Subphase | Scope and expected components | Dependencies and acceptance tests | Deferred or gated |
| --- | --- | --- | --- |
| 10.3.2 — User Registration | Minimal register DTO and handler using existing UserManager, normalized identifier validation, allowed lengths, password blocklist, standard hashing and generic collision response. Add bounded request limits and registration antiforgery token delivery and validation. Retire the alternate framework registration and unsupported manage/recovery surfaces as part of the route transition. | Begin from the approved cookie design. Verify accepted registration, normalization, invalid inputs, hashing, concurrent duplicates, no session issuance, invalid CSRF rejection and sanitized responses. Review legacy identifier consistency before enabling the route. Keep external exposure disabled until the login and browser security gates pass. | Confirmation delivery, email editing, password recovery, MFA. If the blanket group is removed wholesale, platform login is unavailable until 10.3.3 replaces it. |
| 10.3.3 — Login & Session Management | Cookie-only login and logout, fixed ticket lifetime, lockout and throttling, API 401/403 events, trusted HTTPS/proxy configuration and persistent keys. | Depends on the account and antiforgery foundation. Verify cookie flags, no bearer fallback, generic failures, login/logout CSRF, expiry, lockout, throttling, absence of open redirects, stamp invalidation and restart behavior. | Persistent login, refresh API, immediate per-session revocation and external issuers. Public registration still requires real confirmation delivery. |
| 10.3.4 — Current User Management | Resolve verified current user from the trusted principal and return a small `/api/auth/me` DTO. Share trusted caller resolution across authenticated endpoints where needed. | Depends on cookie sessions. Verify unauthenticated, stale or malformed principals, safe field projection, and resistance to owner overrides in client input. | Profile editing, account recovery, external identities and user administration. |
| 10.3.5 — Resource-Based Authorization | Consistent owner and resource scopes, explicit archive rules, scoped query predicates and write guards reusable by project and detection-run management. | Depends on trusted caller resolution. Verify same-owner access, other-owner and missing resources with equivalent responses, nested cross-project/run scope, archived read/write policy, and separation from synthetic target authentication. | Sharing, administrative overrides and management endpoints belonging to later phases. |
| 10.3.6 — Authentication & Authorization Validation | Full platform workflow against the existing local MySQL database with uniquely scoped synthetic test accounts and verified cleanup. Browser security and deployment configuration checks. | Depends on 10.3.2–10.3.5. Verify registration, session issuance, renewal policy, logout, expiry, stamp invalidation, rate limits, antiforgery, CORS, sanitization, multi-user isolation and schema preservation. Run architecture, Release, integration, regression and formatting checks. | Production mail, external providers and deployment-scale session infrastructure require separate acceptance criteria. |

## Verification and readiness

The three documents were checked for agreement on the current route surface, proposed account and cookie policies, ownership scope, and roadmap. Whitespace checks passed. No build or test suite was rerun because this phase changed documentation only.

The Phase 10.3.4 implementation records the current endpoint contract, shared platform identity resolution and verification results. [Current User Management](implementation-v10-3-4-current-user-management.md)

The database was neither connected to nor changed during the audit. Physical schema evidence comes from the approved local definitions and the prior live metadata and runtime verification. All eleven local SQL SHA-256 hashes matched the starting values. Each exact script path was verified as ignored, and Git reports zero tracked SQL files. Nothing was staged or committed.

Phase 10.3.2 can begin with the bounded registration scope. Public readiness depends on the registration, session, browser security and authorization acceptance tests.
