# Phase 8.6.3 — Lifecycle and detection integration

The OpenAPI owner Read previously targeted a seeded document on the secure fixture route. The related-resource executor independently created, observed and cleaned up documents and attachments. Its returned history described an execution whose resources had already been cleaned up.

## Authorized runtime flow

1. `ValidateOpenApiWorkflow` inspects local OpenAPI and validates the mapping, immutable authorization model, logical plan and parameter contracts.
2. `ObserveOpenApiLifecycleRead` selects the permitted document owner case and checks the declared server, operation, credential scheme, identifier and configured route before opening a lifecycle session.
3. The existing HTTP lifecycle adapter and registry create a correlated document and attachment, then confirm each resource's identity, owner, organization, state and parent.
4. The engine awaits the application observation at the live resource boundary. The application binds the selected case to the verified document, calls the authorization oracle, executes the owner Read and evaluates semantic evidence.
5. The engine runs bounded cleanup in its existing `finally` block. The attachment is deleted and its absence verified before document deletion.

## Runtime binding and evidence

The binding carries the execution ID, logical resource key, typed generated identity, observed owner and organization, parent, creation correlation key and observation order. The document binding also includes the OpenAPI operation key through its logical case, operation ID, declared path, runtime route template and domain resource. Each owner and organization is independently confirmed by the registry. The application maps the controlled fixture owner and organization to their configured domain identifiers.

The original authorization snapshot supplies the policy, identity, transport and protected-field settings throughout the execution. The observed resource is passed separately to the existing oracle and request executor. Seeded resources in the configuration support logical policy coverage. Runtime dispatch requires live bindings.

Infrastructure projects the independently observed document state into the controlled CRUD title representation and applies the shared semantic JSON comparator to the selected HTTP response. The result retains identity verification, field availability, per-field comparison, comparison completeness, evidence sufficiency, response metadata and the existing finding verdict. It omits response bodies, protected values, credentials and the internal evidence fingerprint.

## Supported profile and failure behavior

The OpenAPI fixture declares `GET /documents/{documentId}` and the local fixture header scheme. The runtime route is `GET /documents/{id}` at `http://127.0.0.1:5081`. The attachment is lifecycle-managed and carries explicit parent provenance. The planned Read targets the document and compares the protected title. The observation establishes an authorized owner baseline.

The offline plan can report incomplete policy coverage while the selected owner case verifies successfully. The report preserves both outcomes. A request for an unsupported operation is invalid for this runtime profile even when OpenAPI inspection and mapping succeed.

Invalid input prevents lifecycle execution. Missing or inconsistent live evidence suppresses Read dispatch, as does an oracle decision that denies the bound Read. HTTP errors, identity mismatches and incomplete evidence remain visible in stage results. The engine retains correlated recovery and bounded independent cleanup on failure or cancellation. Unresolved resources remain visible in the redacted lifecycle history and prevent a verified outcome.

The live observation port extends the existing sequence contract. Existing callers continue using the original method. The engine owns registry state and cleanup, Application owns selection and coordination, Infrastructure owns HTTP and JSON, and Demo registers and presents the workflow. Awaiting the callback within the lifecycle scope prevents cleanup from racing the Read. The live callback uses the caller's cancellation token and the bounded Read executor. Cleanup uses its own deadline.

## CLI

From the `BolaDetector` solution directory, build and start a fresh API instance in one terminal.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

Run the workflow from the same directory in another terminal.

```powershell
$env:ALICE_TEST_USER = 'alice'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --openapi-lifecycle-read-demo configs/openapi-lifecycle-read.yaml configs/openapi-lifecycle-read-mapping.json
```

Exit codes are 0 for verified evidence and complete cleanup, 1 for invalid input, 2 for incomplete execution, and 130 for cancellation.

## Automated coverage and remaining work

Unit coverage checks unsupported routes and required parameters, ambiguous identities, missing provenance, inconsistent parent and organization evidence, and cancellation at the live observer boundary. HTTP integration coverage checks dynamic dispatch, oracle reuse, distinct execution bindings, semantic title and identity checks, missing bindings, Read failure, cancellation and unresolved cleanup. The process regression starts the API and CLI and checks that both generated resources are absent afterward.

Phase 8.6.4 requires a separate sequence design for multiple identities, with explicit attribution and per-step evidence. This milestone exercises a single owner identity. Live Write and Delete verification, finding reproduction and sequence minimization remain outside this profile.
