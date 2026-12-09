# Phase 10.3.2 — User registration

The starting tree was clean at `a504e59`. This phase introduces a bounded registration workflow for platform accounts using the existing `IdentityUser`, `UserManager`, EF user store and Database First schema.

## HTTP contract

Registration is off by default. Enable `Registration__Enabled=true` only for the approved local HTTPS environment. The existing HTTP-only Compose binding is intentionally insufficient for registration. Obtain the request token from `GET /api/auth/antiforgery` on the same HTTPS origin, retain the associated cookie, and send the request token in `X-CSRF-TOKEN`. The antiforgery cookie is host-only, Secure, HttpOnly, SameSite=Strict and scoped to `/`. Both responses are marked `no-store`.

`POST /api/auth/register` accepts an UTF-8 `application/json` object with `email` and `password`. A sanitized request example, with a password placeholder to replace in an isolated development fixture, follows.

```json
{"email":"registration-example@example.invalid","password":"<synthetic passphrase>"}
```

| Status | Meaning |
| --- | --- |
| 202 | Accepted request or existing account. Same body in both cases: `{"message":"Registration request accepted."}`. Registration issues no authentication credentials. |
| 400 | Invalid JSON, unsupported fields, invalid email or password, missing antiforgery proof, or HTTP instead of HTTPS. |
| 413 | The body exceeds 4 KiB, including bodies sent without a declared length. |
| 415 | Unsupported content type or charset. |
| 429 | Registration was throttled. A retry interval is supplied by the limiter. |
| 503 | Account persistence is temporarily unavailable. |
| 404 | The endpoint is disabled or the client requested a removed route. |

Errors are Problem Details with a fixed public title, status and stable `code`. An example is `{"title":"Provide a supported email address.","status":400,"code":"invalid_email"}`. The endpoint does not reflect submitted values, provider diagnostics or Identity persistence fields. Unmapped request properties are rejected, including any attempted role or owner assignment.

## Identity and uniqueness

Registration trims the email, checks the syntax and Identity username character policy, caps it at 254 characters, and checks normalized values against the 256-character column capacity. No provider-specific aliases are folded. The password accepts 15–128 Unicode code points, preserves all characters including leading and trailing spaces, excludes blank values and checks a small local common-password blocklist. Identity performs final validation and standard hashing. The small offline blocklist is initial coverage and does not establish compromised-password screening for public use.

The request supplies no Identity-owned fields. `UserManager.CreateAsync` assigns normal account state through Identity and the existing store. Both `UserName` and `Email` use the same validated value and are normalized by Identity. Email confirmation remains false; delivery is not implemented.

The unique MySQL index on `NormalizedUserName` arbitrates concurrent creation. There is **no unique normalized email index**. An additional user validator checks normalized email for collisions with legacy rows that may use another username. For supported writers the email-as-username invariant makes the username index authoritative. The MySQL adapter classifies only a duplicate-key error for `UserNameIndex` as the same generic acceptance response. Other write failures remain distinguishable as a sanitized service failure. Existing legacy accounts are not migrated. Database collation may treat additional spellings as equivalent; the database index is authoritative.

Process-local fixed-window limiters allow 20 POSTs per minute per address bucket and five validated POSTs per ten minutes per normalized-identifier bucket. Both use a bounded 4,096-bucket space and no queue. Buckets can share quota, and separate API processes do not share counters. Generic responses reduce enumeration through status and response shape. Database and hashing work can still cause timing differences.

The API owns DTOs, HTTP validation, HTTPS and antiforgery checks, rate limits and public errors. Infrastructure owns the additional EF email check and MySQL exception classification. Identity owns account creation, hashing and normalization. Domain, Application and Engine dependencies are unchanged.

## Route transition

The entire legacy `/auth` framework group was removed. This removes registration, login, token issuance and refresh, confirmation, recovery, and account-management entry points. `GET /health` and the authenticated, owner-scoped `GET /api/projects` remain mapped. Existing Identity authentication services remain registered for later phases. This phase creates no new sessions and does not revoke already issued credentials. Dedicated login, logout and cookie lifetime configuration belong to Phase 10.3.3. Public registration remains gated on trusted HTTPS deployment, browser session validation and real email verification.

## Verification

Set `BOLA_PERSISTENCE_TEST_CONNECTION` through local secret configuration for explicit fixture writes, and set `BOLA_SCHEMA_READ_CONNECTION` separately for schema verification. The live fixture requires MySQL 8.4.13 at `127.0.0.1:3310`, database `bola`, user `bola`. Run from `BolaDetector/`.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet test BolaDetector.sln -c Release --no-build
dotnet format BolaDetector.sln --verify-no-changes --no-restore
git diff --check
Remove-Item Env:BOLA_PERSISTENCE_TEST_CONNECTION, Env:BOLA_SCHEMA_READ_CONNECTION -ErrorAction SilentlyContinue
```

The integration fixture uses newly generated `example.invalid` identities, checks collisions before writes, synchronizes two equivalent registration requests before inserts, and reads committed accounts through a fresh scope. Cleanup uses exact generated identifiers and Identity IDs with an independent timeout, checks no fixture user remains, and compares schema definitions and row counts for all 19 tables. SQL scripts, dumps and physical database files stay local and excluded from Git.

The Release build completed with zero warnings and errors. The complete suite passed all 603 tests (358 unit, 209 integration, 36 end-to-end), with zero failures or skips. One live registration test verified two committed accounts across the ordinary and synchronized concurrent scenarios, with exactly one account for each normalized identifier. Standard Identity password verification succeeded for the original passphrase and failed after its leading and trailing spaces were removed. No pre-existing users outside the normalized email-as-username invariant were observed. Cleanup removed both synthetic accounts and all 19 table definitions and row counts matched the pre-test snapshot. The expected duplicate insert produces an EF error diagnostic with redacted SQL parameters; the HTTP response remains the same generic `202`.

Architecture, formatting and whitespace checks passed. All eleven SQL files are still ignored individually, their SHA-256 hashes match the starting values, and no SQL files are tracked. Phase 10.3.3 can begin from the registration and antiforgery plumbing.
