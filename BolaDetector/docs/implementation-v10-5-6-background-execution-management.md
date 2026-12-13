# Phase 10.5.6 – Background execution management

## Deployment boundary

`BolaDetector.Worker` is a separate .NET Generic Host. Starting the API does
not start polling. The worker has no HTTP listener or public routes. Application
defines discovery, coordination and dispatch contracts. Infrastructure implements
EF discovery and shares persistence and offline planning registrations with the
API. The worker omits Identity registration, report writers and HTTP execution.
Hosting, service scopes, timers and logging stay in the outer process.

**The production host discovers candidates only.** There is no implementation
of `IManagedRunDispatcher` in production and no switch to bypass this guard.
Starting the host with valid settings cannot authorize a claim. Offline previews
remain available through the read-only `PrepareManagedDetectionRun.PlanAsync`
use case. The worker avoids repeatedly generating those plans while disabled.

## Configuration

Supply the existing MySQL connection through external configuration
(`ConnectionStrings__Default` in the environment). Start the dedicated project
with `dotnet run --project src/BolaDetector.Worker -c Release` from the solution
directory. This begins database reads immediately. Settings bind once at startup.

| Environment variable | Default | Inclusive range |
| --- | ---: | ---: |
| Worker__PollSeconds | 15 | 1–3600 |
| Worker__BatchSize | 20 | 1–100 |
| Worker__MaxConcurrency | 2 | 1–16 |

Missing connection settings, malformed numeric values and out-of-range options
reject startup. Provider errors during polling produce a fixed warning and the
normal delay. The host restricts logging to the worker category and omits
exception objects, identifiers, connection strings and configuration content.

## Discovery and claim flow

1. Each poll opens a discovery scope. `EfSubmittedRunDiscovery` selects active
   projects' submitted managed rows with positive configuration references.
   MySQL orders by creation time, binary project ID and binary run ID ascending
   before limiting the batch. The no-tracking projection returns only the owner
   and both IDs. UUID conversion follows the existing big-endian storage format.
2. The discovery scope closes before processing. No queue, checkpoint or
   in-memory ownership record is required after restart. The next query sees
   committed submitted work, including eligible restored projects. Older rows
   that remain submitted can occupy the whole batch. There is no fairness
   guarantee across projects.
3. `Parallel.ForEachAsync` bounds active work per host. Each item receives an
   independent async scope and scoped EF services. The next delay starts after
   the entire batch settles. Polls never overlap within one host.
4. `CoordinateManagedRun` requires a ready dispatcher before preparation. It
   uses the existing owner-scoped lookup, pinned dependencies and immutable
   planning pipeline. A second readiness check after planning prevents a claim
   if availability changed. The existing public preparation signature remains
   intact.
5. The lifecycle store rechecks the locked project and run, including archive
   state and the submitted transition. Only a committed fresh claim with the
   planned configuration and a managed running state reaches dispatch.
   Duplicate, terminal, missing, rejected and uncertain claims stop there.
   Planning precedes the transaction and dispatch follows commit.
6. Controlled test doubles exercise dispatch. A claim is still subject to
   the Phase 10.5.5 completion gate. The coordinator never writes completion
   or creates historical or analysis reports.

## Shutdown and outstanding work

Host shutdown cancels the delay, discovery, parallel scheduling and active
token-aware operations. BackgroundService awaits the active batch and async
scope cleanup within the host shutdown deadline. Synchronous scenario generation
still checks cancellation only at its boundaries. A cancellation or crash after
commit can leave a running row. Discovery excludes it. There are no automatic
claimed-work retries, leases, abandoned-run recovery or exactly-once guarantees.

Phase 10.5.7 owns public cancellation, failure classification and abandoned-run
handling. Phase 10.6 owns durable managed outcome attachment, findings and
evidence. Keep dispatch unavailable until those guarantees are supported.
The Database First schema and physical indexes are unchanged. Assess global
ordering costs on representative live data before increasing polling frequency.

## Verification

Unit tests check absent and unavailable dispatch and cancellation. Integration
tests exercise the worker service graph, provider query translation, fixture
filtering, readiness loss, simultaneous stale candidates, archive rejection,
scope disposal, concurrency bounds, controlled polling time and sanitized
failure handling. Existing MySQL lifecycle cases now query discovery before
and after transitions and after restore. The architecture suite includes the
worker project references.

Release build produced zero warnings and errors. Solution-wide
`dotnet format whitespace --no-restore --verify-no-changes` passed.
NUnit discovered 926 cases, up 17 from the independently verified 909.
475 unit, 360 integration and 36 end-to-end cases passed, with no failures.
55 live MySQL cases were skipped because both BOLA_PERSISTENCE_TEST_CONNECTION
and BOLA_SCHEMA_READ_CONNECTION were absent. Live locking, archive and restore
discovery and physical schema checks remain unverified in this run.
The worker executable rejected an invalid polling interval with exit code 1
and a fixed error. Git ignored all 11 local SQL scripts and tracked none.
