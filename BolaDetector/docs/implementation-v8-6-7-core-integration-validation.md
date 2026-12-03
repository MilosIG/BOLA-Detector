# Phase 8.6.7 — Core integration validation

The reviewed baseline was commit `dc4a302`, which contains the traceability and authorized reproduction implementation. The worktree was clean at the start of the review. This phase extends the existing integrated demonstration and validates the contracts that connect its stages.

## Integrated path

`ValidateOpenApiWorkflow` records inspection, discovery, explicit mapping, policy coverage, verification planning and consistency. `RunMultiIdentityReadSequence` uses the immutable validated configuration and checks the declared sequence before the existing owner-scoped lifecycle executor opens sessions. Correlated creation and independent observations bind generated IDs to their logical resources, owners and parent relationships.

The runner uses the oracle for each decision. The local OpenAPI profile selects the document GET. Explicit attachment operation keys select controlled Write and Delete. Read uses the shared semantic JSON verifier. Write and Delete use the existing recorded evidence evaluators over typed observations taken around the actual operation. `RunUnifiedDetectionAnalysis` collects the assessments. `TraceFindingEvidence` checks the relationships between the result, the lifecycle history and those assessments. `ReproduceAuthorizedSequence` revalidates and reruns the prepared authorized sequence with fresh resources and compares semantically corresponding evidence.

The Engine applies the same reverse dependency cleanup and owner-scoped recovery to the original and fresh run. Policy-only steps preserve their modeled decisions without dispatch. Raw evidence and credential values remain outside the validation output.

## Defects corrected

| Observed gap | Correction |
|---|---|
| A trace could remain complete with an absent or inconsistent unified report. | Trace validation checks the execution ID and the exact ordered set of assessments included in the unified report. |
| A mutation trace could point at a different observation of the same resource. | Before and after orders must equal the evaluator's recorded window and surround the actual mutation. The existing operation checks continue to exclude fallback cleanup events from Delete evidence. |
| A completed step could retain a failed prerequisite in the trace, and a cleanup status alone did not prove ordering. | Verified steps require completed prerequisites. A verified run must record scoped absence events in reverse dependency order. |
| An OpenAPI trace could carry an unchecked plan case or a resource ID inconsistent with its binding. | The trace checks the planned case, actor context, expected decision, document identity and ownership. The unified Read projection must carry the same prepared evidence. |
| Diagnostic visibility was reduced when reproduction failed. | The original and fresh workflow reports remain visible. A failed reproduction can retain observations already collected before the failure, alongside its lifecycle result and diagnostics. |

## Validation entry point

The existing `--finding-reproduction-demo` runs the complete path and the unsupported policy-only reproduction case. The added `Outcome` and `Validation` fields summarize the same trace and reproduction results. The latter reports trace completeness, the disjoint execution and resource bindings, and evidence counts by status. Original and fresh workflow stages and cleanup remain available in their respective results. A second command would repeat the same execution.

From the `BolaDetector` solution directory, build and run the target in one terminal.

```powershell
dotnet build BolaDetector.sln -c Release -m:1
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

In a second terminal:

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --finding-reproduction-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/runtime-evidence-sequence.json
```

The success condition is `ReproducedAuthorizedBehavior`, complete traces, independent bindings, and resolved cleanup for both runs. Exit codes are 0 for success, 1 for invalid input, 2 for other unsuccessful outcomes and 130 for cancellation.

## Cross-stage and failure coverage

The process test exercises both executions on a new local API and independently checks that all six generated resources are absent. The new integration regression perturbs a real completed result to check missing unified analysis, a shifted mutation observation, an uncompleted prerequisite and reversed cleanup evidence. Existing OpenAPI, lifecycle, Read evidence, runtime mutation and replay suites cover malformed specifications or mappings, invalid definitions, incomplete evidence, scope and ID mismatches, cancellation, recovery and unresolved cleanup. The reproduction suite distinguishes semantic divergence, incomplete evidence and execution failure. Version 1 replay and offline reanalysis retain their existing paths and tests.

The verified Read profile requires an independently checked owner baseline and semantic protected-field comparison. Mutation evidence requires ordered, scoped observations before and after the operation. A later cleanup observation cannot establish a tested Delete. The same verdict or status is insufficient to establish semantic equivalence.

## Verification results

| Check | Observed result |
|---|---|
| `dotnet build BolaDetector.sln -c Release` | Exit code 1 with zero warnings and zero errors printed. The single-node build with `-m:1` passed with zero warnings and errors. |
| `dotnet test BolaDetector.sln -c Release --no-build` | Exit code 1 before test output. With `-m:1`, all 463 tests passed and none were skipped. |
| Test totals | 316 unit, 118 integration and 29 end-to-end. One targeted integration test was added and the reproduction process test was extended. |
| `dotnet format BolaDetector.sln --verify-no-changes --no-restore` | Passed. |
| `git diff --check` | Passed with Git line ending normalization warnings. |
| Validation demonstration | Exit code 0 and `ReproducedAuthorizedBehavior`. All six original OpenAPI stages completed. Both traces had four complete runtime assessments and two policy-only decisions. The unsupported case was rejected, bindings were independent, and separate owner observations returned HTTP 404 for all six generated resources. |

## Thesis requirement coverage

| Requirement | Coverage | Implementation and test evidence |
|---|---|---|
| Start from OpenAPI and test authorization automatically | Partially implemented | `ValidateOpenApiWorkflow.cs` plans from OpenAPI and the explicit model. `LocalOpenApiDocumentReadProfile.cs` executes the supported owner GET. `OpenApiOwnerReadIntegrationTests.cs` checks the mapping and dispatch. General executable OpenAPI-derived case generation remains outstanding. |
| Model users, organizations, ownership and permitted actions | Fully implemented within the supported scope | `ValidatedDetectionConfiguration.cs`, `AccessRule.cs` and the existing oracle supply the policy context. `MultiIdentityReadSequenceTests.cs` covers owner and organization attribution and policy-only decisions. |
| Create interrelated test entities | Fully implemented within the supported scope | `RelatedResourceSequenceExecutor.cs` and the local HTTP session manage correlated documents and attachments. `OpenApiLifecycleReadIntegrationTests.cs` verifies dynamic bindings and cleanup. |
| Generate sequences of requests for multiple identities | Partially implemented | `RunMultiIdentityReadSequence.cs` executes configured ordered steps for two live fixture owners and models other contexts. The integrated workflow consumes authored sequence definitions. Automatic multi-step generation from an OpenAPI verification plan remains outstanding. |
| Vary resource identifiers | Partially implemented | `LiveReadResourceBindings.cs` resolves fresh generated IDs, and `AuthorizedReproductionTests.cs` checks disjoint bindings. Systematic runtime variation for denied cases is outstanding in the integrated workflow. |
| Verify whether responses violate authorization rules | Partially implemented | `BolaScenarioGenerator.cs` and `DetectionEngine.cs` provide the separate configuration-driven Read path. The OpenAPI/lifecycle integration executes authorized owner Reads and reports denied expectations as logical decisions. Integrated runtime verification of those denied expectations remains outstanding. |
| Detect unauthorized state changes | Implemented but not integrated | The existing `EvaluateRecordedWrite.cs` and `EvaluateRecordedDelete.cs` classify attributable recorded evidence. `MultiIdentityRuntimeEvidenceTests.cs` covers authorized runtime Write/Delete. Integrated live verification of unauthorized state changes remains outstanding. |
| Track lifecycle and safely clean up resources | Fully implemented within the supported scope | `RelatedResourceRegistry.cs` and `RelatedResourceCleanup.cs` track identity, recovery and dependency-aware cleanup. The process regression checks actual absence after both executions. |
| Reproduce discovered authorization vulnerabilities | Not implemented | `ReproduceAuthorizedSequence.cs` repeats authorized behavior and rejects unsupported selections. `ReanalyzeRecordedEvidence.cs` evaluates stored comparisons offline. Actual reproduction of confirmed authorization vulnerabilities remains outstanding. |
| Minimize a sequence to a minimal proof | Not implemented | Reproduction definitions preserve step identity, dependencies, requirements and cleanup obligations. No minimization algorithm or minimality criterion is implemented. |
| Use evidence beyond HTTP status | Fully implemented within the supported scope | `JsonReadEvidenceVerifier.cs` and the Write/Delete evaluators compare semantic evidence. `ReadEvidenceDetailsTests.cs` and `MultiIdentityRuntimeEvidenceTests.cs` cover partial evidence, unchanged state and unavailable observations. |

## Phase 9 readiness

Candidate sequences must preserve stable step IDs, explicit dependencies, resource creation and parent links, actor and rule context, logical bindings, operation-specific evidence and observation order, and cleanup. The current definition and comparator support authorized reproduction of the same logical sequence. Phase 9 needs a criterion for comparing retained steps across different sequence graphs, dependency-aware candidate validation, and a supported source of fresh vulnerability evidence before evaluating vulnerability preservation. Durable executable definitions are also outstanding.
