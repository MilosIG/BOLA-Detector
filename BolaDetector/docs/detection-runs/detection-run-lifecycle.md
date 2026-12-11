# Managed detection run lifecycle

**Submission implemented.** Phase 10.5.2 creates `managed/submitted` rows with `createdAt` and unset start and finish timestamps. The transitions below are proposals. Existing imported and analysis rows, including historical `unknown`, retain their stored meaning.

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
| `submitted` | Owner cancellation wins the state update, either archive state | `cancelled` |
| `running` | Required profile outcome durably recorded | `completed` |
| `running` | Interrupted attempt, incomplete required outcome, or recovery of an abandoned attempt | `incomplete` |
| `running` | Known failure and no higher-priority terminal decision committed | `failed` |
| `running` | Execution acknowledges cancellation and bounded cleanup reaches a known outcome | `cancelled` |
| Terminal | Repeat the same terminal write | Return stored state and timestamps if the existing decision is compatible |
| Terminal | Claim, restart, or different terminal decision | No transition. Public repeat cancel returns the cancelled row only if already cancelled. |

Each other transition is invalid. Terminal statuses are completed, incomplete, failed and cancelled. Completion concerns the declared profile's execution and durable output. Finding verdict, evidence sufficiency and cleanup are separate outcomes. A completed run may have confirmed or potential findings. If cleanup assurance required by the profile is missing, the result is incomplete even after cancellation was requested.

Use UTC server timestamps truncated to database microseconds. Assign `createdAt` at submission, `startedAt` once when the claim commits and `finishedAt` once when terminalization commits. Pending cancellation keeps `startedAt` null. For clock regression, clamp start to creation and finish to the latest of known creation/start. Never replace timestamps on an idempotent read or repeat terminal update.

Under the project lock, the exact run transition compares its expected state. Queued cancellation and claim serialize. If cancellation wins, no execution starts. If claim wins, cancellation is cooperative. The designated host registers the cancellation handle before releasing its claim gate and coordinates handoff from claim commit to dispatch. The running-state cancellation request signals this handle once and returns a pending response. Completion may still win. Only acknowledgement and a successful guarded terminal write make cancellation durable. Duplicate signals are harmless. Missing handle, unreachable designated host or unsupported cancellation returns a conflict. The schema provides no durable pending flag. The first compatible terminal commit wins and the losing writer rereads it.

Shutdown stops new claims and requests cooperative interruption with a bounded drain. Use a separate short persistence token for terminalization so an already-cancelled execution token cannot block it. After restart, submitted rows are discoverable and archived submitted rows remain paused. After exclusive executor handoff is verified, reconcile orphaned running rows as incomplete without rerunning them. If old execution might still be active, preserve the row and require operator reconciliation. Without a lease or heartbeat, elapsed time alone is insufficient proof of abandonment. When persistence is unavailable, retry or reconcile only the state write under the expected-state guard. An ambiguous start or terminal commit is reread by the scoped key.

Never dispatch after an ambiguous claim unless the same live coordinator can establish both that it owns the committed claim and that it has not started the attempt. A restarted coordinator treats a running row as an ambiguous prior attempt.
