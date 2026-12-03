# Phase 8.8 — Offline finding evidence comparison

The existing controlled authorization command can compare two supplied raw capture pairs. The application uses the existing OpenAPI plan, authorization oracle, semantic Read evaluator and correlation checks for each capture. The finding reference supplied by the caller must identify the original execution and a confirmed violation. The protected comparison on each capture is recalculated from its own owner baseline and observed response.

An eligible comparison requires separate execution and resource IDs in the same logical resource, operation, actor, owner and denied authorization context. The comparator compares field presence and semantic comparison results, evidence completeness and the calculated verdict. It reports consistent evidence, different evidence, incomplete evidence or an invalid reference. Synthetic captures remain labeled synthetic. The report contains response metadata and prepared comparisons. Transport error text is omitted.

From the solution directory:

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --controlled-authorization-verification-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json original.json --compare-captures comparison.json FINDING_GUID ORIGINAL_EXECUTION_GUID
```

Exit code 0 indicates consistent supplied evidence, 1 invalid input or references, and 2 different or inconclusive evidence. The command dispatches no HTTP requests. It has no independent evidence of resource freshness beyond the supplied identifiers and cannot establish cleanup completion. The authorized reproduction command retains its existing scope.

Version 1 replay and redacted capture review retain their existing commands. The redacted format preserves prepared flags and integrity metadata. This field-level comparison requires both original raw pairs. An integrity-checked redacted artifact can be reviewed separately and supplies no absent body or semantic detail. Offline consistency is distinct from proof of a newly reproduced vulnerability. Live finding reproduction and sequence minimization remain outside this implementation.

The offline CLI check returned exit code 0 and `ConsistentEvidence` for two synthetic pairs. Both verdicts were independently calculated as `ConfirmedViolation` for the supplied synthetic data. The report omitted raw body text. The Release build and all 511 tests passed with `-m:1` (316 unit, 162 integration and 33 end-to-end). Formatting and staged and unstaged Git diff checks passed.
