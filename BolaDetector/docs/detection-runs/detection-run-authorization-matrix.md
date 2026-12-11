# Detection run authorization

**Submission, metadata reads and internal lifecycle implemented.** Public routes use the Identity application cookie, configured principal ID, existing project-owner boundary, HTTPS and no-store. POST requires antiforgery. Internal lifecycle methods use an exact project and run key in trusted application code. No public route grants that capability. The worker and public cancellation routes remain proposed.

| Operation | Active owner | Archived owner | Authenticated non-owner | Unauthenticated | Trusted internal execution |
| --- | --- | --- | --- | --- | --- |
| Submit | Allow after same-project validation | 409 | 404 | 401 | No public owner impersonation |
| List or retrieve managed run | Allow | Allow | 404 | 401 | Internal projections scoped to exact run/project |
| Cancel submitted run | Allow | Allow | 404 | 401 | Keep terminal persistence bounded to that exact run |
| Request running cancellation | Allow if designated executor accepts | Same | 404 | 401 | Cooperative signal, then guarded terminal write |
| Claim or start | Through trusted coordinator only | Claims paused | No public capability | No public capability | Active project, exact managed run and successful claim |
| Terminalize in-flight run | No public transition override | No public transition override | No public capability | No public capability | Required outcome may be recorded in either project state under expected-state guard |
| Attach managed results | No public append capability | No public append capability | No public capability | No public capability | Future Phase 10.6 path restricted to exact claimed run and child scope |

For any action involving a project, conceal missing and other-owner project IDs with the same response. Within a readable project, manage only runs selected by both project and run key with managed kind. Scope configuration lookup by project and version and enforce it again under the submission lock.

**Archive policy.** Archiving blocks submissions and new claims, and pauses queued rows. Restoration makes queued rows eligible again. If the archive transaction wins before the claim, dispatch never starts; if the claim commits first, consider the attempt in flight. Permit an in-flight attempt to reach a bounded terminal outcome, with user cancellation still available. Permit terminal writes to archived projects without relaxing the existing active-only prepared historical append. Compare alternatives: rejecting archive while any run is active makes the existing lifecycle command depend on queue state; mandatory interruption requires reliable cancellation across process boundaries; allowing new claims while archived defeats the active-only boundary. The recommended pause-and-drain policy preserves read access and avoids stranded outcomes.
