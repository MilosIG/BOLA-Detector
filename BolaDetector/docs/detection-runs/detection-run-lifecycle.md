# Managed detection run lifecycle

**Internal lifecycle implemented through Phase 10.5.4.** Submission creates `managed/submitted` rows with `createdAt` and unset start and finish timestamps. Trusted code can claim, cancel before a claim, acknowledge cancellation following a claim, or terminalize as incomplete or failed. Completion is specified in the policy and a new completed state is deferred until a durable result writer exists. Existing imported and analysis rows, including historical `unknown`, retain their stored meaning.

```mermaid
stateDiagram-v2
    [*] --> submitted
    submitted --> running: active project and successful claim
    submitted --> cancelled: cancellation committed before claim
    running --> completed: required durable outcome
    running --> incomplete: interrupted or required outcome missing
    running --> failed: known execution or admission failure
    running --> cancelled: cooperative cancellation acknowledged
```

| Current | Event and guard | Next |
| --- | --- | --- |
| None | Active owner, exact existing project configuration, durable insert | `submitted` |
| `submitted` | Trusted executor claims under active project lock | `running` |
| `submitted` | Trusted queued cancellation wins the state update, either archive state | `cancelled` |
| `running` | Required profile outcome durably recorded | `completed` |
| `running` | Interrupted attempt, incomplete required outcome, or recovery of an abandoned attempt | `incomplete` |
| `running` | Known failure and no higher-priority terminal decision committed | `failed` |
| `running` | Execution acknowledges cancellation and bounded cleanup reaches a known outcome | `cancelled` |
| Terminal | Repeat the same terminal write | Return stored state and timestamps if the existing decision is compatible |
| Terminal | Claim, restart, or different terminal decision | No transition. Public repeat cancel returns the cancelled row only if already cancelled. |

Each other transition is invalid. Terminal statuses are completed, incomplete, failed and cancelled. Completion concerns the declared profile's execution and durable output. Finding verdict, evidence sufficiency and cleanup are separate outcomes. A completed run may have confirmed or potential findings. If cleanup assurance required by the profile is missing, the result is incomplete even after cancellation was requested.

The internal operation returns `Transitioned` only after commit. A claim against `running` returns `AlreadyClaimed`. A compatible repeat returns `Repeated` and the original timestamps. Queued and acknowledged cancellation are compatible only with a cancelled row of the same start-time shape. A competing incompatible terminal decision, queued cancellation after a committed claim, or a failed guarded update returns `StateConflict`. Missing keys, non-managed runs and managed rows without a configuration return `Missing`. A valid submitted claim against an archived project returns `ProjectArchived`. A new completion returns `CompletionDeferred` through the current persistence store. Other unsupported combinations return `InvalidTransition`.

Use UTC server timestamps truncated to database microseconds. Assign `createdAt` at submission, `startedAt` once when the claim commits and `finishedAt` once when terminalization commits. Pending cancellation keeps `startedAt` null. For clock regression, clamp start to creation and finish to the latest of known creation/start. Never replace timestamps on an idempotent read or repeat terminal update.

Under the project lock, the store locks the exact managed run and compares its expected state in the update. Queued cancellation and claim serialize. If cancellation wins, a claim is rejected. If claim wins, queued cancellation cannot terminalize the running row. A separate internal acknowledgement represents cancellation already handled by the future executor. The first terminal commit wins. The store does not retry ambiguous writes.

Future execution management will coordinate handoff from claim commit to dispatch and register a cancellation handle. A proposed running cancellation request signals the handle and returns a pending response. The schema provides no durable pending flag. No host, signal, public cancellation route or recovery process is installed in this phase.

The future shutdown design stops new claims and requests cooperative interruption with a bounded drain. Use a separate short persistence token for terminalization so an already-cancelled execution token cannot block it. After restart and verified exclusive executor handoff, the proposed recovery reconciles orphaned running rows as incomplete without rerunning them. If old execution might still be active, preserve the row and require operator reconciliation. Elapsed time alone is insufficient proof of abandonment. The coordinator should reconcile an ambiguous start or terminal commit by the scoped key.

Never dispatch after an ambiguous claim unless the same live coordinator can establish both that it owns the committed claim and that it has not started the attempt. A restarted coordinator treats a running row as an ambiguous prior attempt.
