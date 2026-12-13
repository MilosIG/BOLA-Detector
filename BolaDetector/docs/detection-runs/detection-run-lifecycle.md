# Managed detection run lifecycle

**Management through Phase 10.5.8.** Submission creates `managed/submitted` rows with `createdAt` and unset start and finish timestamps. Trusted code can claim, cancel before a claim, acknowledge cancellation following a claim, or terminalize as incomplete or failed. Completion is specified in the policy and a new completed state is deferred until a durable result writer exists. Existing imported and analysis rows, including historical `unknown`, retain their stored meaning.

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

Use UTC server timestamps truncated to database microseconds. Assign `createdAt` at submission, `startedAt` once when the claim commits and `finishedAt` once when terminalization commits. Submitted cancellation keeps `startedAt` null. For clock regression, clamp start to creation and finish to the latest of known creation/start. Never replace timestamps on an idempotent read or repeat terminal update.

Under the project lock, the store locks the exact managed run and compares its expected state in the update. Queued cancellation and claim serialize. If cancellation wins, a claim is rejected. If claim wins, queued cancellation cannot terminalize the running row. A separate internal acknowledgement represents cancellation already handled by a controlled dispatcher. The first terminal commit wins. The store does not retry ambiguous writes.

The public cancellation endpoint can cancel submitted runs in active or archived projects. A running request returns `409 cancellation_unavailable`. The API and worker share no durable cancellation signal. Public repetition returns previously cancelled metadata for either start-time shape.

The dedicated worker stops scheduling on shutdown. After confirmed claim and dispatch termination, the coordinator uses an independent five-second cleanup token. Host interruption or a missing required outcome maps to incomplete. Only confirmed user cancellation can acknowledge a running cancellation. The trusted reconciliation use case requires an externally established exclusive handoff and a matching original UTC start. There is no startup recovery or elapsed-time inference.

Never dispatch after an ambiguous claim unless the same live coordinator can establish both that it owns the committed claim and that it has not started the attempt. A restarted coordinator treats a running row as an ambiguous prior attempt.
