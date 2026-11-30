# Phase 5.4 · Related-resource HTTP integration

Phase 5.3 verified the related-resource lifecycle in an isolated in-memory session. Phase 5.4 runs the same authorized sequence against BolaTestApi over HTTP. It reuses the Engine's relationship validation, state comparison, registry and cleanup. The in-memory adapter and its CLI option remain available for offline runs and deterministic failure testing.

## Run the demonstrations

From the solution directory, use two terminals for the HTTP demonstration. The API must own the fixed loopback port 5081.

```powershell
dotnet run --project targets/BolaTestApi -c Release --no-launch-profile -- --urls http://127.0.0.1:5081
```

```powershell
dotnet run --project src/BolaDetector.Demo -c Release -- --related-resource-http-sequence
dotnet run --project src/BolaDetector.Demo -c Release -- --related-resource-sequence
```

The HTTP option uses the synthetic Alice identity in org-a. Both options produce the same structured lifecycle result on standard output. Exit codes are 0 for success, 1 for failure and 130 for cancellation.

## Architecture

The Demo composes either `AddLocalHttpRelatedResourceSequences` or `AddRelatedResourceSequences`. Both register the same Engine executor. The HTTP registration supplies a typed client with redirects, proxies, and cookies disabled. It uses the existing fixed loopback origin, a five-second request limit, cancellation propagation, and a shared 64 KiB JSON reader. Domain, Application, and Engine keep their dependency direction and contracts. The HTTP adapter is stateless apart from its client, and the existing Engine registry owns all execution bindings. The test API uses its own DTOs and store without detector references.

```mermaid
flowchart LR
    Demo -->|selects registration| Infrastructure
    Demo -->|calls executor port| Application
    Infrastructure -->|registers| Engine
    Engine -->|uses session port and evidence| Application
    Infrastructure -->|implements session port| Application
    Infrastructure -->|fixed loopback HTTP| BolaTestApi
    BolaTestApi -->|atomic mutations| Store[TestDocumentStore]
```

## HTTP contracts

All new routes share the existing document route group and its loopback synthetic-identity filter. The server derives owner and organization from the authenticated synthetic identity and the stored parent. Only created documents can be parents. The original Read fixtures remain separate.

| Request | Success | Other results |
| --- | --- | --- |
| `POST /documents/{parentId}/attachments` with `{ "value": 10 }` and `X-Creation-Key` | 201 with `{ key, attachment }` and a relative Location for the attachment | 400 invalid value/key, 404 missing parent, 403 forbidden, 409 conflicting intent, 410 equivalent replay after deletion |
| `GET /documents/attachments/creations/{key}` | 200 with `{ key, attachment }` for the caller's key | 204 no record, 410 with tombstone evidence |
| `GET /documents/attachments/{id}` | 200 with the current attachment | 404 missing, 403 forbidden |
| `PUT /documents/attachments/{id}` with `{ "value": 20 }` | 204 acknowledgement | 400 missing value, 404 missing, 403 forbidden |
| `DELETE /documents/attachments/{id}` | 204 acknowledgement | 404 missing, 403 forbidden |
| Existing `DELETE /documents/{id}` | Existing behavior for documents without attachments | 409 while an attachment is active |

The synthetic filter also returns 401 for an unrecognized identity and 403 for a non-loopback connection. The creation header accepts a nonempty GUID in N format. The attachment representation contains `id`, `parentId`, `owner`, `organization`, and an integer `value`. Creation and recovery return the original attachment representation, which preserves the creation intent across later updates. Attachment item routes use a globally identified attachment, allowing an independent GET to report the actual parent without deriving it from the request path. Document creation and observation use the existing correlated document wire contract with the synthetic integer encoded as an invariant decimal title.

## State and relationship evidence

Infrastructure parses bounded JSON and translates it into the existing typed evidence. It treats missing fields, malformed data and unsuccessful reads as unavailable, with 404 representing absence on the fixed item route. A successful mutation status supplies only an acknowledgement. Independent GETs supply the actual identity, owner, organization, parent and current state. The registry compares those fields against the execution's expectations and preserves the last confirmed observation across unavailable or mismatched evidence.

```mermaid
sequenceDiagram
    participant E as Engine
    participant H as HTTP adapter
    participant A as BolaTestApi
    E->>H: Create document with stable key
    H->>A: POST documents
    E->>H: Observe document
    H->>A: GET document
    E->>H: Create attachment with resolved parent and stable key
    H->>A: POST document attachments
    E->>H: Observe attachment and compare parent
    H->>A: GET attachment
    E->>H: Update attachment
    H->>A: PUT attachment
    A-->>H: 204 acknowledgement
    E->>H: Independently verify updated value
    H->>A: GET attachment
    E->>H: Delete attachment and separately verify absence
    H->>A: DELETE attachment then GET attachment
    E->>H: Delete document and separately verify absence
    H->>A: DELETE document then GET document
```

## Recovery and cleanup

Attachment creation and correlation are atomic under the same lock that protects parent deletion. The correlation endpoint looks up the executing synthetic owner, organization, key, and resource type. Equivalent requests use the original ID, mismatched parent or value yields a conflict, and deleting the resource retains its record. The adapter requires a valid GUID, matching key, ownership, organization, parent and original value. Document creation uses the existing title digest. Initial creation also requires a Location matching the response ID. The Engine independently checks the binding and rejects IDs already assigned to another logical resource.

An ambiguous creation remains the original failure. Recovery is a read-only operation. Valid evidence permits cleanup through the normal dependency policy. Between recovery, mutations and independent absence checks, cleanup shares the existing independent five-second budget. An unresolved attachment blocks parent deletion. The server separately rejects parent deletion while an attachment remains.

```mermaid
flowchart TD
    Commit[API atomically commits attachment and key] --> Lost[Create response lost or unusable]
    Lost --> Lookup[Owner-scoped GET by correlation key]
    Lookup --> Verify{Evidence matches original intent?}
    Verify -- yes --> Child[Delete attachment and independently observe absence]
    Verify -- no --> Block[Record unresolved attachment and block parent cleanup]
    Child --> Absent{Attachment absent?}
    Absent -- yes --> Parent[Delete document and independently observe absence]
    Absent -- no --> Block
```

## Test strategy and limits

Unit tests validate request routing, correlation headers, recovery evidence, bounded response parsing, cancellation and mutation acknowledgements. TestServer integration tests use the real API and HTTP adapter for concurrent lifecycles, conflicts, replay protection, and server-side dependency enforcement. A test handler discards the successful response after the API commits an attachment, with independent cases for successful and unresolved recovery. The process test starts its own loopback API, runs the HTTP CLI twice, and uses an independent client to verify absence.

Correlation records and tombstones live for the lifetime of the API process. A lookup can miss a creation that has yet to commit after a timeout or cancellation. That leaves a visible unresolved obligation. Full security regression is separate from this authorized verification. Before extending lifecycle evidence to additional operations, preserve the same independent observation, recovery and cleanup guarantees.

## Verification results

The project owner verified the historical Phase 5.3 baseline with 131 Unit, 33 Integration, and 6 End-to-End passes (170 total), including all seven architecture tests, a clean Release build, and a successful format check.

| Selected current suite | Passed | Failed | Skipped | New cases in selection |
| --- | ---: | ---: | ---: | ---: |
| Unit | 88 | 0 | 0 | 14 |
| Integration | 29 | 0 | 0 | 4 |
| End-to-End | 3 | 3 | 0 | 1 |
| Total | 120 | 3 | 0 | 19 |

Unit, Integration, and the separate architecture rerun exited 0. The architecture cases are included in the Unit count. End-to-End exited 1 because the new HTTP CLI, existing document CLI, and authorized Read CLI tests each failed port preflight on `127.0.0.1:5081`. The in-memory CLI, authorized CRUD on an ephemeral port, and invalid-config CLI tests passed. Existing document sequence behavior passed through the integration tests. The default Read Detection demonstration and the full security regression suite were outside the selected verification.

`dotnet build BolaDetector.sln -c Release` exited 1 with no diagnostic, including on the verbose retry. The single-node retry `dotnet build BolaDetector.sln -c Release -m:1` reported 10 copy retry warnings and errors MSB3027/MSB3021 for the locked `BolaTestApi.exe`. A retry with `--no-restore -p:UseAppHost=false` reported the same error codes for the locked DLL. PID 33364 held the standard output files and listened on port 5081. Building into an isolated output directory succeeded with zero warnings and errors. Formatting verification exited 0.

Commands for the completed verification, run from the solution directory:

```powershell
dotnet build BolaDetector.sln -c Release -m:1 --no-restore -p:BaseOutputPath=bin/Phase54/

dotnet test tests/BolaDetector.UnitTests -c Release --no-build -p:BaseOutputPath=bin/Phase54/ --filter 'FullyQualifiedName~DependencyRulesTests|FullyQualifiedName~ConfigurationValidatorTests|FullyQualifiedName~ValidatedDetectionConfigurationTests|FullyQualifiedName~DocumentSequenceTests|FullyQualifiedName~TestDocumentStoreTests|FullyQualifiedName~RelatedResourceSequenceTests|FullyQualifiedName~LocalHttpRelatedResourceSessionsTests'

dotnet test tests/BolaDetector.IntegrationTests -c Release --no-build -p:BaseOutputPath=bin/Phase54/ --filter 'FullyQualifiedName~ConfigurationFlowTests|FullyQualifiedName~CorrelatedCreate_WhenConcurrentOrRepeated|FullyQualifiedName~DocumentSequencesUseIsolatedResources|FullyQualifiedName~DocumentSequence_WhenCreateResponseIsLost|FullyQualifiedName~OwnerCanCreateReadUpdateAndDeleteDocument|FullyQualifiedName~RelatedResourceHarnessTests|FullyQualifiedName~RelatedResourceHttpTests'

dotnet test tests/BolaDetector.EndToEndTests -c Release --no-build -p:BaseOutputPath=bin/Phase54/ --filter 'FullyQualifiedName~Demo_WhenDocumentSequenceIsSelected|FullyQualifiedName~Documents_WhenOwnerUsesCrud|FullyQualifiedName~Demo_WhenOwnerReadsAuthorizedDocument|FullyQualifiedName~Demo_WhenIdentitiesAreNull|FullyQualifiedName~Demo_WhenRelatedResourceSequenceIsSelected|FullyQualifiedName~Demo_WhenRelatedResourceHttpSequenceIsSelected' --logger 'console;verbosity=detailed'

dotnet test tests/BolaDetector.UnitTests -c Release --no-build -p:BaseOutputPath=bin/Phase54/ --filter 'FullyQualifiedName~InnerAssemblies_CompiledReferences|FullyQualifiedName~ProductionProjectReferencesPointTowardTheCore'

dotnet format BolaDetector.sln --verify-no-changes --no-restore

dotnet src/BolaDetector.Demo/bin/Phase54/Release/net8.0/BolaDetector.Demo.dll --related-resource-sequence
```

The direct in-memory demonstration exited 0 and confirmed the relationship and modification with no unresolved cleanup. A separate smoke check launched `dotnet targets/BolaTestApi/bin/Phase54/Release/net8.0/BolaTestApi.dll --urls http://127.0.0.1:0 --Logging:LogLevel:Microsoft.Hosting.Lifetime Information`. The check used the API's announced port to issue authorized requests. It verified the observed parent, the attachment value changing from 10 to 20, HTTP 409 when deleting the parent early, and independent HTTP 404 responses after child-first deletion. The check exited 0 and terminated only the API process it started. Two TestServer executions independently verified distinct execution IDs, resource IDs, correlation keys, and successful cleanup. Running the HTTP CLI twice against its fixed origin remains pending until port 5081 is available.

## Source inventory

- HTTP adapter, shared bounded JSON reader, and transport registration. [LocalHttpRelatedResourceSessions.cs](../src/BolaDetector.Infrastructure/Http/LocalHttpRelatedResourceSessions.cs), [BoundedJsonResponse.cs](../src/BolaDetector.Infrastructure/Http/BoundedJsonResponse.cs), [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs)
- Existing document HTTP adapter updated to use the shared reader. [LocalOwnedDocumentClient.cs](../src/BolaDetector.Infrastructure/Http/LocalOwnedDocumentClient.cs), [LocalOwnedDocumentClient.Correlation.cs](../src/BolaDetector.Infrastructure/Http/LocalOwnedDocumentClient.Correlation.cs)
- Local API attachment routes, shared authorization, and atomic persistence in memory. [DocumentCrudEndpoints.Attachments.cs](../targets/BolaTestApi/Endpoints/DocumentCrudEndpoints.Attachments.cs), [DocumentCrudEndpoints.cs](../targets/BolaTestApi/Endpoints/DocumentCrudEndpoints.cs), [TestDocumentStore.Attachments.cs](../targets/BolaTestApi/Documents/TestDocumentStore.Attachments.cs), [TestDocumentStore.cs](../targets/BolaTestApi/Documents/TestDocumentStore.cs), [DocumentMutationResult.cs](../targets/BolaTestApi/Documents/DocumentMutationResult.cs)
- CLI composition and shared sequence. [Program.cs](../src/BolaDetector.Demo/Program.cs), [RelatedResourceDemo.cs](../src/BolaDetector.Demo/RelatedResourceDemo.cs)
- Test coverage and reusable test host. [LocalHttpRelatedResourceSessionsTests.cs](../tests/BolaDetector.UnitTests/Http/LocalHttpRelatedResourceSessionsTests.cs), [RelatedResourceHttpTests.cs](../tests/BolaDetector.IntegrationTests/Documents/RelatedResourceHttpTests.cs), [DocumentCrudTests.cs](../tests/BolaDetector.IntegrationTests/Documents/DocumentCrudTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs), [TestProcess.cs](../tests/BolaDetector.EndToEndTests/TestProcess.cs)
