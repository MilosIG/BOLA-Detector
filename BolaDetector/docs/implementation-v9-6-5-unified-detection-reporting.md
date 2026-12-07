# Phase 9.6.5 — Unified detection reporting

Phase 6.3's `RunUnifiedDetectionAnalysis` already evaluated submitted Read, Write and Delete inputs with the established evidence evaluators and produced `UnifiedDetectionReport`. The report grouped results by operation, source and verdict. It lacked separate execution and evidence denominators, an explicit count of unique finding identities, a scoped lifecycle summary, and a contract for associating related results produced by other workflows.

## Report structure

- The existing `Id`, `Total`, `Assessments`, `Counts`, and `Limitation` fields remain. Each assessment can expose its existing finding, execution and scenario IDs, actor and organization, resource and owner IDs, rule, policy context, verdict and available execution status. Missing values remain null.
- Lifecycle assessments carry a redacted projection of the execution's resource identities, relationships, ordered events, failure and cleanup status. The projection excludes raw observations and resource values. Existing Write and Delete assessments supply semantic state and before/after orders. The operation window and the cleanup history remain separate.
- Optional `Sections` can contain a validated OpenAPI workflow with mapping and plan, standalone verification occurrences, explicitly linked OpenAPI correspondence, replay comparisons, or a separate functional reduction result. `RunUnifiedDetectionAnalysis.Compose` snapshots existing assessments and checks supplied associations without dispatching requests, rerunning replay or invoking the reducer. A verified correspondence does not establish that the configured request originated from OpenAPI.

## Coverage

| Metric | Population and interpretation |
| --- | --- |
| Submitted assessments | Each supplied assessment occurrence. Multiple occurrences can reference one finding. |
| Executed assessments | Configured Read execution metadata or an observed operation in the authorized HTTP or in-memory lifecycle. Recorded and synthetic inputs contribute no executions. |
| Sufficient evidence | Prepared Read evidence with a verified baseline and a usable verdict, or a Write/Delete assessment with no evidence issue. Mutation evidence can be sufficient while a verdict remains limited. |
| Completed, incomplete and invalid | Completed means sufficient evidence and a non-limited verdict. Scope and ordering issues count as invalid. All other cases count as incomplete. Invalid associations between sections are rejected before report construction. |
| Verdict, operation and source counts | Existing `Counts` counts assessment occurrences grouped by all three dimensions. `ByAuthorizationContext` groups those same occurrences and retains an unknown bucket. |
| Unique findings | Distinct preserved finding UUIDs. Verdicts with unavailable finding IDs remain assessment occurrences only. Repeated references must agree on the original scope and verdict. |
| Verification cases | A separate population for supplied verification results. Runtime occurrences with execution identity count as executed. Unexecuted logical cases are counted separately. These entries add no findings to the assessment totals. |

Execution and evidence fractions divide their assessment count by submitted assessments. Empty populations yield null ratios. Replay and functional reduction contribute to neither assessment nor verification denominators. These metrics describe report coverage. They do not estimate security or detection accuracy.

## Validation and compatibility

Composition checks identity, provenance and scope when linking OpenAPI correspondence, checks policy case and mapping references, rejects claimed execution evidence on logical cases, and checks mutation event order and resource binding. Replay contexts must match the existing assessment and retain separate original and recalculated verdicts. When recorded history is supplied, its logical resources, relationships and event references must agree with the assessment lifecycle. Functional reduction is report-level and has no finding association. Its supplied structure and claims of successful functional equivalence are checked separately.

The default detector's JSON reader and writer and the version 1 replay artifact schema are unchanged. Unified JSON adds fields to its existing shape. Existing prepared Read results without newer trace metadata remain supported. The CLI uses the existing serializer and renders identical supplied synthetic report data deterministically. Authorized runs generate fresh resource identities. `Compose` supports empty assessment lists for optional-only reports. The existing evaluator still rejects an empty input batch and duplicate assessment IDs.

Future persistence can store the reporting contracts with their existing identifiers and separate provenance. Persisted format versioning, ingestion validation and database mapping belong to a later phase. This implementation adds no storage dependencies.

## CLI and tests

From the solution directory after the Release build, run the existing demo with synthetic inputs or the existing opt-in authorized in-memory lifecycle. Neither command requires a server or credentials.

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --unified-detection-analysis
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --unified-detection-analysis --authorized-lifecycle
```

These fixtures supply no associated OpenAPI, replay or reduction results. Those sections remain absent. Tests cover empty denominators, repeated finding references, unexecuted verification cases, replay scope conflicts, OpenAPI resource conflicts, optional reduction, deterministic output, and redacted lifecycle reporting.

The synthetic demo reported eight submitted assessments, six with sufficient evidence, and zero executions. The authorized lifecycle option reported ten submitted assessments, eight with sufficient evidence, and two executed assessments. Both reported two incomplete assessments and zero identified findings.

The standard Release build passed with zero warnings and errors. All 580 NUnit tests passed (358 unit, 186 integration, 36 end-to-end). Both demo modes, formatting verification and Git whitespace checks passed.

## Remaining thesis scope

Complete live OpenAPI-to-finding coverage, live unauthorized state-change evidence, independent vulnerability reproduction under T13, and vulnerability proof minimization under T14 remain open. The report preserves outcomes supplied by existing components and adds no testing capability.
