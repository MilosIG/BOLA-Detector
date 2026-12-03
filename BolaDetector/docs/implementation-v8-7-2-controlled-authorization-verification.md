# Phase 8.7.2 — Controlled authorization verification

The Application use case `VerifyControlledAuthorization` joins generated logical decisions with scoped observations. The existing oracle supplies expected decisions. The live path consumes the existing generated sequence, unified Read assessment and validated execution trace. The fixture path only consumes a pair of already collected observations. It has no transport or request builder. Infrastructure still owns JSON evidence preparation and the Domain `FindingAnalyzer` still owns verdicts.

The report retains the case, rule, operation, planned context, expected decision, actor and owner, resource, execution and occurrence when verified. It separately labels owner-runtime, controlled integration-test, synthetic and logical sources. Only runtime steps from the same generated definition and a consistent trace can be classified as observed in the CLI. Logical steps have no HTTP response or verdict. Owner Write and Delete results remain visible in the existing execution report.

## Fixture evidence

The existing CRUD integration regression supplies the responses from its already existing owner GET and same-organization denied GET. This reuses existing fixture traffic. The passive verifier checks the same execution and resource references, assigned owner, expected OpenAPI operation and the actor context against the immutable configuration. A denied response contributes enforcement evidence only with an independently verified owner baseline and a measured empty response. Successful responses require scoped identity and semantic field comparison. Malformed, incomplete or inconsistently scoped evidence stays limited. Source labels for the passive path are supplied by the fixture test harness and are not independent attestations.

Cross-organization disclosure is tested using synthetic response evidence. Its verdict applies to the synthetic input. Cross-organization and same-organization non-owner cases in the CLI remain unexecuted logical expectations. The CLI does not import external observations or generate additional non-owner requests. Existing lifecycle execution and bounded cleanup continue independently of report evaluation. Version 1 replay remains unchanged.

## Run locally

From the `BolaDetector` solution directory, build and start the project-owned API.

```powershell
dotnet build BolaDetector.sln -c Release -m:1
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

In a second terminal:

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --controlled-authorization-verification-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json
```

The CLI prints the generation and execution results, trace, verification records and verdict counts. Exit codes remain 0 for verified generated execution, 1 for invalid input, 2 for incomplete execution and 130 for cancellation.

## Tests and thesis scope

The new regressions cover synthetic disclosure, malformed evidence, resource and execution mismatch, unsupported scope and deterministic classification. The existing CRUD denial regression also checks controlled observed enforcement against an oracle decision, and the CLI regression checks source separation and resource absence after cleanup. This advances the evidence-based comparison of authorization expectations and observations within the project fixture. Integrated live verification of denied requests, unauthorized mutations, vulnerability reproduction and sequence minimization remain outstanding.

## Verification results

The standard Release build returned exit code 1 with zero warnings and errors printed. The build with `-m:1` passed with zero warnings and errors. The standard Release test command returned exit code 1 before test output. The single-node run passed all 479 tests, including 316 unit, 132 integration and 31 end-to-end tests, with none skipped. Formatting verification and `git diff --check` passed.

The demo ran against a fresh local API and returned exit code 0. OpenAPI was `Validated`, generation was `Generated` and runtime execution was `Verified`. It reported two complete owner-runtime results with verdict `NoViolationObserved`, two unexecuted logical contexts and resolved cleanup.
