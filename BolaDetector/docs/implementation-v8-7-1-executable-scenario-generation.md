# Phase 8.7.1 — Executable scenario generation

`GenerateExecutableSequence` converts the supported owner cases in the existing OpenAPI workflow into an executable multi-identity sequence. The generation result distinguishes the supplied lifecycle configuration, generated steps, retained logical cases and runtime execution.

## Input and validation

The checked-in example uses `openapi-lifecycle-read.yaml`, `multi-identity-read-mapping.json` with its referenced authorization model, and `executable-sequence-lifecycle.json`. The lifecycle definition supplies:

- `resources` with explicit logical ID, type, local synthetic owner and initial synthetic value.
- `relationships` with explicit logical source, prerequisite target and relationship kind. Resources are declared prerequisite-first, according to the existing validator. Attachments require a document parent with the same owner.
- Optional `attachmentMutations` with one intent per attachment. An entry supplies a changed `writeValue`, `delete: true`, or both. Explicit deletion requires an attachment without dependents.

The Infrastructure JSON loader rejects unknown fields, including authored `steps`, and omitted required resource fields. Application first validates the OpenAPI workflow and explicit mapping, then validates resource ownership, relationships and intents. The shared runtime sequence validator checks the complete generated definition before it can execute. The owner identity and organization come from the validated authorization snapshot. Ownership and relationships are supplied explicitly.

`Invalid` covers malformed or inconsistent input. `Incomplete` covers valid input with unsupported operations, policy coverage gaps or no eligible mapped owner Read. Unsupported operations have diagnostics and the unselected plan cases remain visible. At least one supported owner Read is required for an executable generated definition. A supported subset can execute with an incomplete generation result. `Cancelled` reports cancellation during generation.

## Generation and runtime handoff

The generator walks discovered operation keys in ordinal order and selects only operations accepted by the existing local document Read profile. For each compatible explicitly owned document, it consults the existing oracle on the logical resource and emits a step for that owner. The step's provenance includes the original OpenAPI operation, owner case, rule and existing Read evidence requirements. Unselected authorization cases remain logical and produce no HTTP requests.

The generator orders resource creation by prerequisite depth and logical ID. It preserves resource dependency and parent edges, then uses the existing lifecycle prelude to create and independently observe each resource. Generated step IDs encode the logical resource and operation. Ordinal ordering and stable IDs make equivalent validated definitions deterministic without execution identifiers, live resource identifiers or timestamps.

Controlled attachment mutations use the existing lifecycle profile and its owner rules. The generator connects deletion to the prior Write on that attachment when both were requested. Unrelated Read and mutation steps have no artificial step dependencies. The mutation evidence windows remain Observe–Update–Observe and Observe–Delete–VerifyAbsent. Engine cleanup remains independently bounded and follows the reverse dependency order.

For the example input, the generated sequence reads Alice's document and Bob's document, updates Alice's attachment, and deletes that attachment after the update. The Read steps come from OpenAPI. The Write and Delete steps come from the explicit attachment intent. All use the existing runner, lifecycle binding, oracle, semantic evaluators and traceability projection. The runtime receives the same immutable authorization snapshot produced during generation and performs its own decisions on the verified live bindings.

## Run locally

From the `BolaDetector` solution directory, build and start the controlled API in the first terminal.

```powershell
dotnet build BolaDetector.sln -c Release -m:1
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

Run the generator and execute the resulting sequence in a second terminal.

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --generate-executable-sequence-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json
```

The report includes generation outcome, validation and explicit lifecycle prerequisites, generated step provenance, logical-only cases, runtime evidence and cleanup. Exit code 0 means complete generation and verified runtime trace, 1 marks invalid input, 2 marks incomplete generation or execution and 130 marks cancellation.

## Tests and thesis scope

Integration tests cover deterministic output, stable IDs, multi-owner attribution, retained logical cases, mutation intent, invalid resources and ordering, unsupported Read profiles and a two-run execution from the same validated snapshot. The process test exercises the real CLI and API without an authored step list, then independently checks that all generated resources are absent.

The phase advances executable OpenAPI-derived owner Read generation and automatic multi-identity sequence construction from explicit resource definitions. General OpenAPI mutation generation, live verification of denied cases, integrated detection of unauthorized state changes, confirmed vulnerability reproduction and sequence minimization remain outstanding. Existing offline replay and authored sequence workflows retain their contracts.

## Verification results

| Check | Observed result |
|---|---|
| `dotnet build BolaDetector.sln -c Release` | Exit code 1 with zero warnings and errors printed. The final build with `-m:1` passed with zero warnings and errors. |
| `dotnet test BolaDetector.sln -c Release --no-build` | Exit code 1 before test output. The full suite with `-m:1` passed all 474 tests, with none skipped. |
| Tests by project | 316 unit, 128 integration and 30 end-to-end. Eleven new tests over the 463-test baseline. |
| `dotnet format BolaDetector.sln --verify-no-changes --no-restore` | Passed. |
| `git diff --check` | Passed with Git line-ending normalization warnings. |
| Fresh local demo | Exit code 0, `Generated` and `Verified`, with two OpenAPI owner Reads and two explicit-intent attachment mutations. Four complete runtime assessments, two logical-only contexts and complete cleanup. Independent owner observations returned HTTP 404 for all three generated resources. |
