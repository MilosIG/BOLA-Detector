# Phase 9.6.1 — OpenAPI-to-finding correspondence

The configured Read workflow keeps its existing classification and JSON report fields. `RunDetection` now additionally attaches an immutable `DetectionExecutionTrace` to each scenario result. This preserves the engine's original finding and execution IDs, scenario ID, execution status, configured operation, resource and ownership, actor and owner organization, rule, and prepared Read evidence. The trace excludes credential references and response bodies. Older reports can omit it. Replay artifact contracts are separate and unchanged.

`AssessOpenApiFinding` compares existing evidence to a validated OpenAPI workflow. For configured results it checks the result against the execution trace, including the concrete path, resource and owner, actor name, and finding execution ID and verdict. The method and route template must have exactly one mapping. A different placeholder name can match through a validated target-identifier contract. Resource type and authorization rule must agree, and the plan must identify a unique case for the verified authorization context and expected decision. A mapped case denotes policy correspondence. The configured execution keeps its original provenance.

For generated verification outcomes, the assessment uses `VerifyControlledAuthorization` for runtime and capture validation. It preserves source, occurrence, scoped observations, and verified lifecycle and cleanup metadata when available. A redacted controlled capture is reported as recorded evidence, while a synthetic capture remains synthetic. A logical case has no execution ID, observed evidence, or verdict. Historical reports describe supplied evidence. Neither correspondence checks nor capture digests authenticate a report producer.

| Outcome | Meaning |
| --- | --- |
| Verified | One consistent mapping and policy case, with complete observed evidence. |
| Missing | Required trace, mapping, or case is unavailable. |
| Inconsistent | Available metadata disagrees or admits multiple associations. |
| IncompleteEvidence | Correspondence can be established but evidence is insufficient to verify the outcome. |
| Unexecuted | A verified logical case has no qualifying execution. |
| Unsupported | The case falls outside the supported Read profile. |

## CLI

Run from the solution directory after building Release.

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --openapi-finding-integration-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json
```

The demonstration uses the supported local owner Read fixture and deterministic synthetic observations. It reports verified evidence, a mismatched operation, incomplete evidence, and unexecuted logical cases. Append the path to an existing redacted capture to assess it alongside the fixture. Use `--openapi-finding-integration-demo --configured-report <specification> <mapping> <report>` to assess an existing configured detection report as supplied historical evidence. A report generated against a different route profile will have missing correspondence.

## Tests and limitations

Integration tests assert preservation of existing finding IDs and redaction in the controlled detector, comparison against validated OpenAPI metadata, mismatch rejection, deterministic assessments, and provenance across recorded and logical cases. Process tests cover the new offline demonstration and review of a legacy report.

This phase strengthens traceability for T01, T09, T10 and T15 by connecting existing mapping and evidence contracts. T07 gains no new executable coverage. The official requirement for a complete live OpenAPI-to-finding workflow remains incomplete. The new CLI performs offline review and creates no HTTP requests.

## Verification

- Release build passed with zero warnings and errors.
- All 572 NUnit tests passed, including 353 unit, 183 integration, and 36 end-to-end tests.
- The CLI reported `Verified` for synthetic owner evidence, `Inconsistent` for a mismatched operation, `IncompleteEvidence` for a missing response body, and `Unexecuted` for two logical cases.
- Formatting and Git whitespace checks passed.
