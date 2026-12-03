# Phase 8.6.5 — Runtime evidence integration

The multi-identity workflow now evaluates authorized document Reads, attachment Writes and attachment Deletes during one live execution. The existing Read-only fixture and command still run through the same workflow. The target API and replay artifact format retain their existing contracts.

## Execution and responsibilities

1. Application validates OpenAPI, the explicit Read mapping, the immutable authorization model and the ordered sequence. It checks operation provenance, identity assignment, dependencies, resource type, required intended values and use after deletion before resource creation.
2. Engine uses the existing shared registry and owner-specific sessions to create and verify documents and attachments. The application binds the live resources to their logical definitions and records the verified ownership and parent relationship.
3. The application runs the declared steps in order. The existing oracle evaluates the selected actor, bound resource and applicable rule. The controlled attachment rules require ownership and common organization. A permitted live step also requires the assigned owner. Policy-only steps record their decision without HTTP, evidence or a finding verdict.
4. The existing Engine observation boundary accepts a narrowly scoped attachment operation while the registry is live. It checks the binding, observes the resource, runs the owner session's existing PUT or DELETE, and observes again. The registry assigns observation orders and records the operation acknowledgment. Infrastructure uses the existing bounded HTTP and typed lifecycle response parsing.
5. Application checks execution, owner, resource, parent, correlation key and the ordered event window before handing typed observations to the existing lifecycle evidence evaluators. Unified detection analysis retains the existing assessment and count models. The report preserves the step actor, rule, operation provenance, resource binding and ordered window.
6. The engine runs its independent cleanup deadline using the original owner sessions. Dependency order is preserved, including when a step fails or cancellation interrupts a mutation.

The Engine extension reuses its existing operation and observation code to keep correlation, scope checks and cleanup in one registry. The application passes the same validated snapshot to request and session ports. The runtime window is transient and excluded from reports. Only typed comparisons, available HTTP information and redacted provenance reach the result.

## Evidence and limits

| Operation | Evidence and interpretation |
|---|---|
| Read | OpenAPI maps the local document GET. The semantic JSON verifier uses the independently confirmed lifecycle state as the owner baseline. The result retains identity, field availability, field-level comparison, completeness and HTTP metadata. |
| Write | The controlled attachment profile requires a fresh, owner-verified before state and an independent after state. The existing lifecycle evaluator compares the observed states against the intended change. An acknowledged Write whose value stayed unchanged is incomplete. The protected value and the requested intended value stay out of the report. |
| Delete | The controlled attachment profile requires an independently verified present baseline, operation acknowledgment and subsequent scoped absence. A resource that remains present yields limited verification even if cleanup later removes it. An explicitly verified absent resource requires no cleanup Delete. |
| Policy-only | Same-organization and cross-organization non-owner cases remain logical expectations. Their results carry no HTTP observations, prepared evidence or vulnerability verdict. |

The mutation adapter exposes acknowledgment and typed observations. Exact HTTP status and body-size metadata are available for Read and remain unset for mutation assessments. The mutation ordering is the actual registry order of before observation, operation and after observation. The sequence order establishes where each Read or policy-only decision occurred.

Attribution relies on dynamically allocated, correlated fixture resources, independent owner and parent checks, and serial dispatch through one live registry. The profile assumes the fresh controlled API has no competing actor mutating the same resource. Loss of acknowledgment leaves a usable state comparison with uncertain attribution. The workflow requires both attribution and the expected semantic result to mark an operation verified. If the post-Delete observation verifies continued presence, the independent cleanup can retry removal without changing the recorded Delete assessment.

The lifecycle overload permits only controlled attachment mutations. Arbitrary OpenAPI Write and Delete operations, runtime non-owner execution and external targets remain outside the profile. Authorization and semantic results describe owner baselines in the controlled fixture.

## Run locally

From the `BolaDetector` solution directory, build and launch a fresh local API.

```powershell
dotnet build BolaDetector.sln -c Release -m:1
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

In a second terminal from the same directory, set the two existing fixture credentials and pass the three checked-in inputs.

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --runtime-evidence-integration-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/runtime-evidence-sequence.json
```

The successful run reports two verified owner Reads, one `IntendedChange` Write, one `VerifiedAbsent` Delete and two policy-only decisions. Cleanup deletes the two documents in reverse dependency order. Exit code 0 means verified runtime steps and complete cleanup. Exit code 1 marks invalid input, 2 marks incomplete execution and 130 marks cancellation. Carol's logical step needs no credential value.

## Verification coverage and Phase 8.6.6

HTTP integration tests exercise valid and invalid plans, independently observed state, acknowledgment without state change, unavailable observations, inconsistent attribution and observation ordering, cancellation, cleanup failure, and exclusion of cleanup from the tested Delete. The process regression starts the actual API and CLI and checks that both documents and the attachment are absent afterward. Existing replay and single-identity tests continue to run.

Phase 8.6.6 can consume the execution ID, logical step ID, binding and operation provenance for finding traceability. This phase establishes authorized runtime evidence and keeps existing offline replay formats stable. Finding-linked live reproduction and broader runtime mutation profiles remain outside its scope.
