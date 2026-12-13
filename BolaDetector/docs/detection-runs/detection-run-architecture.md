# Detection run architecture

**Phase 10.5.7** adds owner-scoped submitted cancellation, guarded failure handling and [explicit reconciliation](../implementation-v10-5-7-cancellation-and-failure-handling.md). The dedicated worker discovers candidates. Automatic dispatch and durable completion remain disabled.

## Existing storage and implementation

The Database First sources are the local schema, the EF configurations and the database design and ingestion contracts. No database connection was used for this audit.

| Table | Existing scope and role |
| --- | --- |
| `projects` | Platform owner through the Identity FK. Archive is a timestamp. |
| `detection_configuration_versions` | Key `(project_id,version_no)`. Exact model and optional OpenAPI references use same-project composite FKs. |
| `detection_runs` | Key `(project_id,run_id)`. The envelope associates a run with its project and optional exact configuration version. |
| `scenario_executions` | Key `(project_id,run_id,execution_id)`. Child of the run. Its execution status is distinct from the run lifecycle. |
| `findings` | Key `(project_id,run_id,execution_id,finding_id)`. Finding verdict belongs to a scoped execution. |
| `run_lifecycles` | Key `(project_id,run_id,lifecycle_id)`. Observations about resource lifecycles, independent of run state transitions. |
| `detection_reports` | Key `(project_id,run_id,report_id)`. Scoped report JSON and project-scoped ingestion receipt. |
| `report_assessments` | Key `(project_id,run_id,report_id,entry_kind,entry_no)`. Scoped associations to the report and applicable execution, finding or lifecycle observation. |

`DetectionRunEntity` and `DetectionRunConfiguration` map required binary(16) project and run UUIDs in repository byte order, required ASCII binary-collated varchar(24) kind and status, required UTC `created_at` and nullable `started_at` and `finished_at` as datetime(6). The nullable unsigned configuration number is bound by `fk_runs_configuration` to the same project's configuration. `fk_runs_project` and the configuration FK are restrictive. Indexes are `ix_runs_project_configuration` on project/configuration and `ix_runs_project_created` on project/creation/run UUID.

The local schema and EF mapping agree on kinds `managed`, `historical`, `analysis` and statuses `submitted`, `running`, `completed`, `incomplete`, `failed`, `cancelled`, `unknown`. Checks enforce kind, status, exclusion of managed `unknown` and timestamp chronology when timestamps are present. The database design requires a configuration for managed runs, but neither the local DDL nor EF mapping enforces that condition. The creation use case enforces it. Transition rules and state-specific timestamp presence also belong to application policy.

A managed run is a platform-owned, server-identified instance referencing an immutable configuration. Imported historical runs record prior activity. Analysis runs record offline analysis. Executions, findings, resource observations and reports are independently scoped children. `EfPreparedReportPersistence.AppendAsync` constructs a new historical or analysis run and graph, under the active-owner project lock. Its receipt retry is scoped by project, ingestion key and digest. Passing an existing managed run's ID does not attach a report. That path and its historical receipts retain their current contract.

`SubmitDetectionRun` validates trusted scope and allocates the UUID and UTC microsecond timestamp. `IDetectionRunSubmissionStore` provides the atomic submission boundary. `EfDetectionRunSubmissionStore` locks the owner-scoped project before querying the exact configuration's dependency keys, then commits only the new run row. Admission establishes association and leaves content preparation and execution eligibility to a later phase.

`ReadDetectionRuns` uses `IDetectionRunReader` to return metadata identical in shape to the submission receipt. The EF reader filters by owner, project and managed kind, projects exact composite configuration dependencies, and applies filters and the binary UUID cursor in SQL. Both archive states are readable. These queries take no explicit transaction or write lock.

## Layer responsibilities

- **Domain** owns managed lifecycle invariants when implemented and existing policy and outcome semantics. Keep EF, JSON, HTTP, clocks and scheduling outside Domain.
- **Application** owns submit, read, claim and transition use cases and their ports. Resolve the exact configuration and dependencies, apply policy for the named execution profile and carry one immutable validated snapshot. Reuse existing validation and planning contracts.
- **Engine** retains existing scenario semantics and result contracts. No second authorization oracle.
- **Infrastructure** implements scoped EF projections and conditional writes, JSON loading, server-configured fixture adapters and runtime-only credentials. A host coordinator manages fresh scopes and cancellation.
- **API** applies Identity, project ownership, antiforgery and request/response contracts. Internal work has separate trusted admission and no public lifecycle override.

## Capability inventory and integration boundary

| Existing entry point | Current capability and proposed boundary |
| --- | --- |
| `RunDetection.ExecuteAsync` | Configured Read using `ValidatedDetectionConfiguration.Create`, `IScenarioGenerator` and `IDetectionEngine`, returning `DetectionReport` with per-scenario traces. This is an existing entry point, separate from public run submission. |
| `ValidateOpenApiWorkflow`, `ManageDetectionConfigurations` | File-oriented OpenAPI workflow and project-backed offline admission respectively. Reuse inspection, discovery, mapping, coverage, logical planning and consistency checks. Logical planning performs no target calls. |
| `ObserveOpenApiOwnerRead`, `ReproduceAuthorizedSequence` | Existing controlled runtime workflows with their own input, session and evidence contracts. A stored project configuration alone does not supply those runtime inputs. Authorized functional reproduction does not establish exploit reproduction. |
| `ReanalyzeRecordedEvidence`, `RunReplayWorkflow` | Recorded evidence validation and reanalysis. Inputs are recorded artifacts and results remain offline. |
| `ReduceDocumentRegressionSequence` | Functional regression reduction under its existing dependency and outcome checks. This does not minimize a vulnerability-specific execution. |

Use managed admission and scheduling for offline validation and planning first. Verify separately, through the existing test harness, a fixed benign local fixture operation with synthetic data and its approved server-side profile. Public submissions may not select a network destination, inject transport settings, resolve arbitrary environment variable names or dispatch user-defined target sequences. Keep existing controlled runtime and reproduction entry points separate. Before any future fixture adapter is enabled, require an explicit operator-configured allowlist of fixture identities and fixed operations, deny outbound targets outside the isolated fixture, preserve disabled redirects and proxies, and keep credentials scoped, short-lived and out of stores, receipts and logs. Do not use URLs or symbolic credentials from stored documents as runtime authority.

On claim, reload the exact project/configuration key and its exact immutable dependencies. Reapply the established admission rules and freeze one snapshot before invoking an approved offline or fixture profile. Propagate a finite duration and host cancellation. Expired or unsupported inputs yield a sanitized lifecycle outcome. Never substitute newer dependencies after submission.

## Background work and transactions

Recommend one designated ASP.NET Core background host for execution, with bounded concurrency, periodic discovery of durable submitted rows, and an optional bounded in-memory wake-up hint. Empty, full or lost hints may affect latency only. Use a short fresh scope and context for discovery/claim, a separate execution scope without an open DB transaction, and another fresh context for terminalization. Poll a bounded candidate batch without taking cross-project locks and claim within one project at a time. Existing indexes favor project-scoped queries. Measure submitted discovery at realistic scale before considering a new index.

The lifecycle store takes locks in the order **project then run** in a short Read Committed transaction. It uses the shared `ProjectRowLock` with a project-key query reserved for trusted internal use. Public project writers keep the owner-scoped variant. The store then locks the exact managed run and guards the update by project, run, kind, configuration version and expected status. Claims require an active project. Internal cancellation and terminal decisions may write in either archive state. Competing claims cannot both commit `submitted → running` for the same row.

`ManagedRunLifecycle` owns transition and time rules in Domain. The Application service exposes typed claim, queued cancellation, acknowledged cancellation and terminal decisions. The Infrastructure store commits only status and the appropriate timestamp. It supplies the clock and cannot attest a durable outcome, so it never writes a new completed state.

The schema has no claim owner, lease, heartbeat, durable cancellation intent, attempt identity or outcome staging column. The proposed single-host operational boundary requires an externally enforced handoff before recovery, with no overlapping old executor. Multiple API instances are possible around one designated executor. Multiple independent executors with automated stale recovery and durable cross-process cancellation require a separately approved coordination design and possibly a Database First schema revision. If the exclusive handoff cannot be established, leave ambiguous rows for operator reconciliation. A side-effecting attempt is never automatically replayed after uncertain execution or commit.

## Durable result boundary

Phase 10.5 owns the run envelope, status and timestamps. A status-only offline profile may complete once its declared outcome is durably represented by the terminal row. A profile whose contract requires durable detailed output cannot be exposed as completed with that output only in memory. If work ended but required detail is unavailable, terminalize as `incomplete` once possible, or leave `running` for reconciliation while MySQL is unavailable. After an ambiguous commit, reread the exact run before attempting another state update. Retry at most a permitted idempotent persistence operation, never the execution itself.

Phase 10.6 owns scenario, finding and evidence associations. Propose a dedicated Application result-attachment operation and Infrastructure writer anchored to an existing managed `(project_id,run_id)`. Validate the exact configuration and child graph; atomically commit the required graph and terminal state under the shared lock, with verified retry identity and no replacement run row. Existing graph validation and receipt logic may be reused where compatible. Full detailed execution remains gated until this contract is available.
