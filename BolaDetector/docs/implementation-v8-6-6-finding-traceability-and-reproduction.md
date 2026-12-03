# Phase 8.6.6 — Finding traceability and reproduction

The controlled workflow now traces individual runtime assessments and reruns the authorized operations of a verified sequence against fresh resources. Existing offline replay continues to reanalyze prepared evidence under the version 1 artifact contract.

## Identity and traceability

Application projects the existing multi-identity result into immutable trace records. The caller supplies a logical sequence identifier. A stable logical correlation ID combines this identifier with the step, operation, logical resource and actor ID. A runtime assessment occurrence combines that logical ID with the execution ID. Consequently, fresh resource and execution IDs distinguish occurrences while allowing comparison of the corresponding logical steps.

A verdict remains the evaluator's verdict. Confirmed and potential violations retain their distinction from limited verification and no observed violation. Authorized baselines can have assessment occurrences. Policy-only steps retain logical decisions and carry no runtime occurrence, evidence or finding verdict.

Existing historical findings retain their actual finding ID only when the execution and verdict agree. Historical version 1 artifacts retain their assessment and artifact references, recorded provenance and limitations. Historical projections explicitly identify unavailable lifecycle or runnable sequence data. They do not synthesize owner bindings or accept offline artifacts as executable definitions.

The runtime projection validates sequence ordering, dependencies, execution scope, actor and organization, the generated resource and parent, operation source, recorded mutation window and cleanup. Diagnostics flag unavailable historical data and inconsistent runtime references.

## Preparation and fresh execution

A reproduction definition is prepared from a verified live run and an eligible assessment ID. Its public contract records logical resources, required actors, relationships, ordered steps, rules, expected decisions, evidence requirements and cleanup obligations. The trusted in-process definition retains the original immutable sequence and validation snapshot privately. This preserves configured synthetic inputs for repetition without serializing them, credential references or the historical runtime IDs as dispatch inputs. The original trace stays available separately for comparison. A distinct in-process contract keeps version 1 offline artifacts compatible and avoids implying they contain sufficient executable information.

The existing multi-identity runner validates the definition against OpenAPI and the current authorization configuration before creating resources. Relevant actors, protected fields and mapped Read operations must correspond to the prepared context. The existing registry creates fresh resources, the oracle re-evaluates authorization, and existing runtime evaluators calculate new evidence and verdicts. Owner-only operation restrictions, lookup boundaries, cancellation, timeouts, recovery and independent cleanup are inherited from the same runtime workflow. Policy-only decisions never dispatch.

## Comparison

Fresh IDs are mandatory and must not overlap the original execution or resource IDs. The comparator then uses logical step identity and dependencies, operation, relationship, actor and owner contexts, applicable rule, decision, source, evidence completeness, verdict and cleanup. Read comparison includes identity, field availability and per-field semantic comparison. Write uses before and after availability and the intended-state comparison. Delete uses baseline presence and resulting absence. Absolute observation numbers can differ across executions. Each individual mutation window must validate against its own lifecycle.

Outcomes distinguish reproduced authorized behavior, a meaningful difference in comparable evidence, incomplete evidence or cleanup, unsupported requests, invalid input and execution failure. A downstream step may be blocked after a definite earlier difference. That difference is reported when the compared evidence is usable and cleanup completes. Neither HTTP status equality nor verdict equality alone establishes a match.

## Run locally

From the `BolaDetector` solution directory, build and launch a fresh controlled API.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

From the same directory in a second terminal, run the demonstration.

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --finding-reproduction-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/runtime-evidence-sequence.json
```

The JSON includes the original trace and cleanup, the prepared definition, a policy-only request rejected as `Unsupported`, and the fresh trace and comparison. Exit code 0 requires reproduced authorized behavior and the expected negative case. Exit code 1 indicates invalid input, 2 indicates a demonstration that did not meet the success criteria, and 130 indicates cancellation.

## Coverage and remaining requirements

- Fully supported within the fixture profile are runtime assessment traceability, fresh authorized operation reproduction, semantic comparison, logical policy decisions and independently checked cleanup.
- Historical traceability is partial when older evidence omits execution context or ownership and binding information. The offline replay regressions continue to verify version 1 compatibility.
- Tests cover historical identity, invalid and incomplete traces, fresh bindings, semantic difference, unavailable evidence, execution failure and process-level cleanup for both runs.
- Actual authorization-vulnerability reproduction, portable persisted reproduction definitions and sequence minimization remain outstanding. Phase 8.6.7 and Phase 9 can use the logical steps, dependencies, resource requirements, authorization context, evidence requirements and cleanup obligations as explicit inputs.
