# Phase 8.6.4 — Multi-identity sequence integration

One ordered sequence binds independently generated resources to their configured owners and collects evidence for authorized owner Reads before cleanup. The controlled API supports Alice and Bob in `org-a`. The demonstration includes Carol in a second modeled organization for policy-only evaluation. The target API and its synthetic identity contract remain as in Phase 8.6.3.

## Responsibilities and execution flow

- Application validates OpenAPI, the explicit mapping and the immutable authorization configuration. It then validates the ordered sequence, including unique logical IDs, earlier dependencies, mapped operations, known identities and same-owner attachment relationships.
- Engine reuses the lifecycle executor and registry. One registry owns the execution ID, creation keys, resource graph and ordered history. Each entry keeps the session opened for its assigned owner. The owner-scoped overload accepts Create and Observe lifecycle steps, then awaits Application's live observation callback.
- Infrastructure resolves the assigned fixture credential, confirms the selected owner and prepares bounded HTTP and JSON evidence. The JSON sequence loader handles the checked-in format. Demo supplies the composition and serializes the result.
- Application calls the existing oracle with the assigned actor, verified resource and mapped rule for each eligible step. It associates that decision with the logical plan case. A live Read additionally requires the acting owner and an allowed decision. A policy-only step records the decision without dispatch or fabricated evidence.

The owner-scoped ports extend the prior single-session contracts. Keeping owner routing at the registry entry prevents recovery and cleanup from inheriting the identity of the most recent Read. The existing executor and one bounded cleanup pass continue to enforce reverse graph ordering, including dependencies between different owners. A parent-child edge requires a common owner under the controlled attachment API. A dependency edge imposes ordering and carries no ownership semantics.

## Binding and evidence

Each live binding includes the execution ID, logical resource, generated identity, independently observed owner and organization, parent when applicable, correlation key and observation order. Binding checks cover the create and observe history and reject missing bindings, duplicate generated IDs and inconsistent state. Step results include their sequence order, actor ID and organization, selected operation, expected decision, HTTP metadata when available, semantic evidence and existing verdict. Titles, response bodies, credential values and evidence fingerprints are excluded from serialized results.

The fixture creates Alice's document and attachment, followed by Bob's document with an ordering dependency on Alice's document. Alice and Bob perform the permitted Reads. The final two steps evaluate same-organization and cross-organization policy cases. Both are logical observations with null HTTP and evidence fields.

## Failure and cleanup

Invalid input and ambiguous assignments stop before opening lifecycle sessions. The engine resolves each required owner session before it issues any Create. Failed step prerequisites block dependents, while independent remaining steps can proceed. Missing bindings block dispatch, and cancellation leaves outstanding steps visible. Once execution begins, the existing bounded cleanup runs independently of the caller's cancellation token. A lost Create acknowledgment uses the original owner's correlation scope. A failed dependent cleanup protects its prerequisite from deletion and makes the sequence incomplete.

## Run locally

Run these commands from the `BolaDetector` solution directory. In the first terminal, build and start a fresh local API.

```powershell
dotnet build BolaDetector.sln -c Release -m:1
dotnet run --project targets/BolaTestApi -c Release --no-build --no-launch-profile -- --urls http://127.0.0.1:5081
```

In the second terminal, set the existing synthetic owner credentials and provide the three fixture paths.

```powershell
$env:ALICE_TEST_USER = 'alice'
$env:BOB_TEST_USER = 'bob'
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --multi-identity-sequence-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/multi-identity-read-sequence.json
```

Exit codes are 0 for verified owner observations and cleanup, 1 for invalid input, 2 for incomplete execution and 130 for cancellation. Carol's model credential reference is symbolic and its environment variable is unnecessary.

## Coverage and limits

Unit tests verify that misassigned sessions and cross-owner parent relationships cause no mutations. HTTP integration tests exercise ordering, oracle reuse, attribution, bad credentials, forged bindings, invalid dependencies, cancellation, correlation recovery and owner-specific cleanup. The process regression starts the API and CLI and confirms that all generated resources are absent afterward.

The runtime profile is loopback document GET for the two supported fixture owners, with attachments tracked in lifecycle evidence. Cross-organization cases are logical expectations. The report establishes authorized baselines and ordered attribution. Phase 8.6.5 can build on these contracts while keeping logical expectations, prepared evidence and live owner observations explicitly attributed.
