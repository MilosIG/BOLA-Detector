# Phase 8.6.1 · OpenAPI to authorized Read

The Serbian thesis specification requires automated authorization testing to start from OpenAPI and an explicit access model. The repository audit found that logical planning and configured Read execution had separate entry points. This phase connects them for one permitted owner baseline on the controlled fixture.

## Execution and traceability

`ObserveOpenApiOwnerRead` consumes the existing OpenAPI validation workflow. An internal return value carries discovery and the immutable access-model snapshot used by mapping and coverage. The public validation result and earlier commands retain their contracts. The integration selects the requested permitted owner case, checks its GET operation, confirmed target parameter and declared JSON object response, and derives the runtime operation from the discovered route and ID and the fixed fixture mount `/secure`. It checks exact correspondence with the validated model and the secure fixture route. It uses the seeded owner/document pair and rechecks the concrete policy decision with the existing oracle.

The existing request executor receives the validated snapshot and performs one GET. The existing verifier takes that single response as the baseline and uses the same response in the comparison slot of its two-response contract. The report exposes baseline verification. It makes no claim of a second observation. The existing Read classifier supplies the authorized assessment. The verifier checks object identity and configured protected fields jointly. The report leaves the separate evidence flags unknown when this joint check fails. An HTTP success can still produce `EvidenceIncomplete`.

The result includes the original workflow and diagnostics, operation ID, method, declared route, identifier binding, logical case and rule, selected resource and owner, safe response metadata, and verdict. Raw response content and credentials stay out of the report. Application coordinates through existing ports. Infrastructure continues to parse and transport. Demo owns the local composition and fixed owner credential restriction.

## Fixture and failures

The earlier OpenAPI planning example describes a different route and model. The dedicated one-operation fixture documents the controlled GET relative to the `/secure` mount and references the existing detection model through its explicit mapping. The selected operation, resource and owner must match the seeded local case. The fixture model has no cross-organization identity, so the offline workflow reports an incomplete coverage plan. Its validated permitted owner case can still supply this observation. The CLI resolves only `ALICE_TEST_USER=alice` using the existing environment mechanism. The existing address policy and HTTP handler keep execution on the controlled loopback target. OpenAPI server declarations do not select the target.

Invalid specification, mapping, eligibility, policy context or fixture correspondence rejects the input before dispatch. Runtime transport failure and insufficient evidence have distinct outcomes. Exit codes are 0 for verified, 1 for rejected input, 2 for observation failure or incomplete evidence, and 130 for cancellation.

## CLI and verification

From the solution directory, start the controlled fixture in one terminal.

```powershell
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

Run the integration command in a second terminal.

```powershell
$env:ALICE_TEST_USER = 'alice'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --openapi-read-integration-demo configs/openapi-owner-read.yaml configs/openapi-owner-read-mapping.json
```

Integration tests cover exact request count, operation and policy provenance, invalid and unsupported inputs, denied context, mismatched correspondence, transport failure and HTTP success with incomplete evidence. The process test starts its own local fixture and verifies fresh baseline evidence and report redaction.

Phase 8.6.2 can improve evidence semantics at the existing verifier boundary. This increment covers one seeded owner observation. Lifecycle-created resources, multi-identity generated sequences, resource-ID variation, denied runtime detection, reproduction, and minimization remain separate thesis work.

## Observed verification results

| Suite | Passed | Added |
| --- | ---: | ---: |
| Unit including architecture | 282 | 2 |
| Integration | 74 | 8 |
| End-to-end | 24 | 1 |
| Total | 380 | 11 |

The standard Release build exited 1 with zero reported warnings or errors. The standard test invocation, tried with process-scoped `DOTNET_PROCESSOR_COUNT=4`, produced no test output during verification. The single-node Release build passed with zero warnings and errors. The complete single-node suite passed with zero failures and skips, including the existing Read and CRUD regressions. Formatting and the diff check passed.

The standalone CLI command exited 0 against a fresh controlled loopback fixture. It reported `Verified`, HTTP 200, `BaselineVerified=true`, and `NoViolationObserved`, with operation ID `secureRead` and its permitted owner case.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1 -nr:false
dotnet test BolaDetector.sln -c Release --no-build
dotnet test BolaDetector.sln -c Release --no-build -m:1 -nr:false
dotnet format BolaDetector.sln --verify-no-changes --no-restore
git diff --check
```
