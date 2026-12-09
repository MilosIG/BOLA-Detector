# Phase 10.3.3 — Login and session management

The starting worktree was clean at `a0b145e`. This phase adds Identity application cookie sessions to the existing platform API using the Database First EF user store. Platform account credentials and cookies stay separate from the detection engine and the controlled target API. No current-user management or project management endpoint was added.

## Routes and browser flow

| Route | Contract |
| --- | --- |
| `GET /api/auth/antiforgery` | HTTPS. Available independently of the registration flag. Returns a request token and sets or reuses a Secure, HttpOnly, host-only antiforgery cookie with SameSite=Strict and path `/`. |
| `POST /api/auth/login` | HTTPS plus `X-CSRF-TOKEN`. Accepts `email` and `password` in UTF-8 JSON, with a 4 KiB body cap. Returns `204` and an Identity application cookie on success. Unknown, wrong-password, locked or ineligible accounts receive the same `401 invalid_credentials`. Validation and antiforgery failures return sanitized `400`, oversized bodies `413`, unsupported media `415`, throttled requests `429` and Identity store outages `503`. Passwords are verified as supplied, with no registration minimum imposed on existing passwords. |
| `POST /api/auth/logout` | Requires an authenticated HTTPS session and valid antiforgery token. Returns `204` with an expired application cookie. Missing authentication returns `401`, invalid antiforgery returns `400`. |
| `GET /api/projects` | Uses the existing owner-scoped reader. Missing sessions return `401` and authorization failure returns `403`, without redirects. |

The browser first fetches the antiforgery token, then includes it in the login request with cookies enabled. After login, fetch a fresh token for the authenticated principal before sending unsafe requests. After logout, fetch a new anonymous token before another login or registration. Use relative URLs on the same HTTPS origin. Registration remains opt-in and does not issue a session. The previously removed `/auth` routes remain absent. API authentication uses the Identity application cookie and no longer registers the opaque bearer handler.

## Session and account policy

`__Host-Bola.Session` uses HttpOnly, Secure, SameSite=Lax and path `/`, with no Domain attribute. Login issues nonpersistent cookies with a fixed 30-minute server ticket lifetime and no sliding expiration. Identity verifies security stamps at five-minute intervals. The cookie handler rejects a ticket presented over plaintext HTTP.

Logout signs out the current browser with the standard Identity mechanism. A copied ticket can remain usable until expiry. A security stamp change rejects it at the next stamp validation. The API does not offer a global logout or per-session ticket store. Legacy MFA-enabled accounts cannot establish a password-only session in this flow.

Identity locks eligible accounts for five minutes after five failed attempts. Successful password verification follows Identity's failed-attempt reset behavior. Login has separate process-local fixed windows of 30 requests per minute per connection-address bucket and eight validated requests per ten minutes per normalized identifier bucket. Both use bounded bucket spaces and no queue. Arbitrary forwarded address headers do not determine the partition. Shared buckets and client addresses can share quota. The limits do not coordinate across instances. Generic outcomes reduce public account disclosure, but request timing can still differ.

Email confirmation is required by default. For local testing only, `Session__AllowUnconfirmedDevelopmentAccounts=true` allows unconfirmed accounts when the API runs under the Development environment. Registration remains separately enabled by `Registration__Enabled=true`. No email sender, confirmation UI or public onboarding is implemented. Deployments outside Development cannot use the unconfirmed-user allowance.

## Data Protection and local configuration

The stable application discriminator is `BolaDetector.Platform`. Configure `Session__KeyRingPath` with an absolute directory outside the checkout, writable only by the API identity and accessible to replicas of the same deployment. When this setting is absent, ASP.NET Core uses its environment-specific key repository. Container replacement requires a persistent mount or managed key repository. Docker Compose still exposes the development services over loopback HTTP; use a trusted local HTTPS termination path before trying browser sessions. No container or database volume was recreated for this phase.

The explicit filesystem repository stores XML keys and does not configure key encryption at rest. A production deployment must provide a protected volume or managed key provider, appropriate access permissions, separation between deployments, trusted forwarded-header configuration where needed, and a tested rotation and recovery policy. Never commit the key ring, cookie values or connection secrets. Tests use isolated ephemeral keys for contract checks and a unique temporary filesystem ring for restart verification.

## Verification

Set `BOLA_PERSISTENCE_TEST_CONNECTION` and `BOLA_SCHEMA_READ_CONNECTION` through local secret configuration to opt in to both live test groups. The write fixture checks for MySQL 8.4.13 on `127.0.0.1:3310`, user and database `bola`, before reserving its generated synthetic emails and project IDs. It cleans up only those accounts and projects with an independent timeout, verifies absence in a fresh context, and compares table definitions and row counts for all 19 tables.

```powershell
dotnet build BolaDetector.sln -c Release -m:1 -p:EnableProjectDataOnBuild=false
dotnet test BolaDetector.sln -c Release --no-build
dotnet format BolaDetector.sln --verify-no-changes --no-restore
git status --short
git --no-pager diff --stat
git --no-pager diff --check
git ls-files -- "*.sql"
Remove-Item Env:BOLA_PERSISTENCE_TEST_CONNECTION,Env:BOLA_SCHEMA_READ_CONNECTION -ErrorAction SilentlyContinue
```

Deferred work includes current-user management, broader resource authorization, framework email delivery, recovery, MFA, browser UI integration, production operational configuration and deployment acceptance.

The final Release build passed with zero warnings and errors. All 606 NUnit tests passed (358 unit, 212 integration and 36 end-to-end), with zero failures or skips. Live MySQL tests verified registration, persisted lockout, owner-scoped access, logout, cross-instance ticket acceptance on a shared key ring, security stamp invalidation and fixed expiry. The session test verified that its synthetic rows were absent and that all 19 table definitions and row counts matched the baseline.

An initial regression run caught a missing email assignment after the shared request parser was introduced. The assignment and fixture cleanup were corrected. Four synthetic accounts and two associated projects from that run were removed by their verified identifiers before the final suite. Formatting and whitespace checks passed. All eleven existing SQL hashes matched, each path remained ignored, and Git tracked no SQL scripts.
