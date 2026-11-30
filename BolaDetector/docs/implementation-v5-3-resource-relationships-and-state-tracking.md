# Phase 5.3 · Resource relationships and state tracking

The related-resource sequence exercises an authorized document and attachment lifecycle. It verifies state with independent reads and keeps cleanup within the current execution. Run it from the solution directory with `dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --related-resource-sequence`. The command writes JSON to standard output and uses an in-memory session with the synthetic Alice identity in org-a.

## Architecture and contracts

Before this phase, Phase 5.2 already bound document IDs using creation correlation evidence, recorded lifecycle history, and verified cleanup over the local HTTP adapter. The new sequence uses a separate Application port and result contract because the document contracts carry document-specific operations and evidence. The Engine owns validation, dependency ordering, registry state and cleanup. Infrastructure supplies a private in-memory store per execution. The Demo selects the adapter through DI. Domain, the production detector, and the independent local HTTP API keep their existing contracts.

The authorized harness has no network address or caller-supplied identity. Its session boundary is also its ownership boundary. This validates the lifecycle and evidence policies without introducing attachment HTTP routes, serialization, or attachment authorization rules on the test API. Migrating the harness to an HTTP service would require an explicit resource ownership contract and independently parsed transport evidence.

```mermaid
flowchart LR
    Demo --> Executor[Engine sequence executor]
    Executor --> Plan[Dependency validation and ordering]
    Executor --> Registry[Per-execution registry]
    Executor --> Port[Application session port]
    Executor --> Cleanup[Cleanup policy]
    Cleanup --> Registry
    Cleanup --> Port
    Port --> Harness[Infrastructure in-memory session]
```

## Relationships and validation

Edges use logical IDs. The source depends on the target. A `ParentChild` edge additionally requires the source to be an attachment whose stored parent is the target document. An explicit `Dependency` edge adds ordering without imposing a stored parent relationship. Ownership and organization are verified separately for every resource.

```mermaid
flowchart LR
    Attachment -- "ParentChild · requires and stores parent ID" --> Document
```

Validation runs before the session opens. It checks unique resource IDs, supported types and operations, known endpoints, unique edges, absence of self-edges, exactly one structural document parent per attachment, and acyclicity. It walks the authored steps in order and rejects actions on inactive resources and parent deletion before dependent absence is verified. It never reorders authored actions. For fallback cleanup, a FIFO topological traversal seeds roots in resource declaration order and enqueues newly available dependents in relationship declaration order. Cleanup reverses that traversal.

Runtime GUIDs are unique across types within an execution. The typed identity also carries the resource type, and all adapter access is scoped to a session. Correlation keys and registry bindings are local to the execution.

## Creation and independent state evidence

The registry assigns a stable key before creation. The session atomically stores the resource and its creation evidence under that key. Equivalent active intents return the original creation evidence, conflicting intents are rejected, and deletion leaves a correlation tombstone. Binding requires matching intent, type, ownership, organization, parent ID, initial value and a unique runtime ID. Ambiguous creation leaves an obligation and permits one recovery lookup by key during cleanup. Recovery does not convert the original failure into success.

```mermaid
sequenceDiagram
    participant E as Engine
    participant S as In-memory session
    participant R as Registry
    E->>S: Create document with correlation key
    S-->>E: Creation evidence
    E->>R: Bind confirmed document ID
    E->>S: Observe document
    E->>S: Create attachment with resolved document ID
    S-->>E: Creation evidence
    E->>R: Bind confirmed attachment ID
    E->>S: Observe attachment
    E->>R: Record independently observed parent and initial value
    E->>S: Update attachment
    S-->>E: Acknowledgement
    E->>S: Observe attachment again
    E->>R: Compare current value with expected and preceding confirmed values
```

Immutable snapshots contain the ordered observation, expected identity and parent, expected synthetic integer value, and the typed observed state. The first matching observation establishes a baseline. Subsequent observations can confirm unchanged state or the expected modification. A present observation can also report an unexpected value, identity mismatch or relationship mismatch. Unavailable evidence or a mismatch preserves the last confirmed observation. An update attempt changes the expected value while leaving prior observations intact. The result separately records whether the adapter acknowledged the update. Only a separate observation can confirm absence. Reports contain synthetic values and typed evidence.

```mermaid
stateDiagram-v2
    [*] --> Pending
    Pending --> UnresolvedCreation: Create initiated
    UnresolvedCreation --> Bound: Confirmed creation or recovery
    UnresolvedCreation --> Rejected: Definitive create rejection
    Bound --> Observed: Independent read
    Observed --> UpdateAcknowledged: Update succeeds
    UpdateAcknowledged --> Observed: Independent comparison
    Bound --> DeleteAcknowledged: Delete succeeds
    Observed --> DeleteAcknowledged: Delete succeeds
    DeleteAcknowledged --> AbsenceVerified: Independent absence read
    Bound --> AbsenceVerified: Absence observed after unconfirmed delete
```

## Cleanup and failure handling

The first failed or cancelled step stops the authored sequence. The Engine then uses one independent five-second budget for recovery, cleanup and absence checks. Cleanup accepts only a bound identity. If recovery or absence verification remains unresolved, cleanup records the dependent failure and blocks deletion of its prerequisites. It continues with independent resources within the remaining budget. The original failure and cleanup history are reported separately. Each execution owns its registry, dependency plan, session store and history. The adapter also rejects deletion of a document with a remaining attachment.

```mermaid
flowchart TD
    Next[Next resource in reverse dependency order] --> Recovery{Unconfirmed creation?}
    Recovery -- yes --> Lookup[Recover once by correlation key]
    Recovery -- no --> Bound{Bound and cleanup required?}
    Lookup --> Bound
    Bound -- no --> Continue[Continue with next resource]
    Bound -- yes --> Safe{All dependents have no outstanding obligations?}
    Safe -- no --> Block[Record blocked cleanup]
    Block --> Continue
    Safe -- yes --> Delete[Delete unless already acknowledged]
    Delete --> Read[Independently observe absence]
    Read --> Result[Record completion or unresolved obligation]
    Result --> Continue
```

## Testing and remaining verification

Unit tests cover invalid graphs and step order, independent state comparisons, duplicate IDs, recovery evidence, cancellation and cleanup ordering. Integration tests cover the actual in-memory adapter, including parent existence, session isolation, correlation replay and tombstones, independent absence reads, and simulated lost creation replies with and without recovery. The process test runs the CLI twice and checks IDs, keys, parent verification, state comparison and deletion order. Fault injection is covered in Unit and Integration tests.

The phase establishes typed state evidence and resource dependencies for future authorization analysis. The harness has no persistence, HTTP attachment endpoints, or production authorization verdicts. Full security regression remains an independent verification requirement.

## Verification results

The owner's historical baseline was 108 Unit, 29 Integration and 5 End-to-End passes (142 total), including 7 architecture cases, with a clean Release build and format check. Before edits, the filtered baseline run here passed 51 Unit, 21 Integration and 4 End-to-End cases. The same final filters with the new test selectors removed reproduce the baseline selection.

| Final selected suite | Passed | Failed | Skipped | New cases |
| --- | ---: | ---: | ---: | ---: |
| Unit | 74 | 0 | 0 | 23 |
| Integration | 25 | 0 | 0 | 4 |
| End-to-End | 5 | 0 | 0 | 1 |
| Total | 104 | 0 | 0 | 28 |

All seven architecture cases also passed when rerun separately. They are included in the Unit count. Tests excluded by the filters did not run. This includes the default Read Detection CLI regression and the unfiltered security suite. The authorized document CLI regression independently verified eight successful steps, ownership, organization, correlation, ordered history, and HTTP absence.

The standard `dotnet build BolaDetector.sln -c Release` exited 1 both before and after implementation with zero reported warnings, zero reported errors, and no actionable diagnostic. The single-node build using cached restore assets passed before and after implementation with zero warnings and errors. Formatting verification exited 0.

Commands run from the solution directory:

```powershell
dotnet build BolaDetector.sln -c Release -m:1 --no-restore

dotnet test tests/BolaDetector.UnitTests -c Release --no-build --filter 'FullyQualifiedName~DependencyRulesTests|FullyQualifiedName~ConfigurationValidatorTests|FullyQualifiedName~ValidatedDetectionConfigurationTests|FullyQualifiedName~DocumentSequenceTests|FullyQualifiedName~TestDocumentStoreTests|FullyQualifiedName~RelatedResourceSequenceTests'

dotnet test tests/BolaDetector.IntegrationTests -c Release --no-build --filter 'FullyQualifiedName~ConfigurationFlowTests|FullyQualifiedName~CorrelatedCreate_WhenConcurrentOrRepeated|FullyQualifiedName~DocumentSequencesUseIsolatedResources|FullyQualifiedName~DocumentSequence_WhenCreateResponseIsLost|FullyQualifiedName~OwnerCanCreateReadUpdateAndDeleteDocument|FullyQualifiedName~RelatedResourceHarnessTests'

dotnet test tests/BolaDetector.EndToEndTests -c Release --no-build --filter 'FullyQualifiedName~Demo_WhenDocumentSequenceIsSelected|FullyQualifiedName~Documents_WhenOwnerUsesCrud|FullyQualifiedName~Demo_WhenOwnerReadsAuthorizedDocument|FullyQualifiedName~Demo_WhenIdentitiesAreNull|FullyQualifiedName~Demo_WhenRelatedResourceSequenceIsSelected' --logger 'console;verbosity=detailed'

dotnet test tests/BolaDetector.UnitTests -c Release --no-build --filter 'FullyQualifiedName~InnerAssemblies_CompiledReferences|FullyQualifiedName~ProductionProjectReferencesPointTowardTheCore' --logger 'console;verbosity=detailed'

dotnet format BolaDetector.sln --verify-no-changes --no-restore

dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --related-resource-sequence
```

Two direct runs and the process test verified separate execution IDs, resource IDs, and correlation keys, a verified parent relationship, a confirmed modification, attachment-first deletion, and independently observed absence of both resources. Integration tests additionally read from the same harness session after cleanup and verified that absence follows successful recovery, while unresolved recovery preserves the dependent and parent.

## Source inventory

| Change | Files |
| --- | --- |
| Added application contracts | [RelatedResourceSequence.cs](../src/BolaDetector.Application/Sequences/RelatedResourceSequence.cs) |
| Added Engine policies | [RelatedResourcePlan.cs](../src/BolaDetector.Engine/Execution/RelatedResourcePlan.cs), [RelatedResourceRegistry.cs](../src/BolaDetector.Engine/Execution/RelatedResourceRegistry.cs), [RelatedResourceSequenceExecutor.cs](../src/BolaDetector.Engine/Execution/RelatedResourceSequenceExecutor.cs), [RelatedResourceCleanup.cs](../src/BolaDetector.Engine/Execution/RelatedResourceCleanup.cs) |
| Added adapter and CLI | [InMemoryRelatedResourceSessions.cs](../src/BolaDetector.Infrastructure/Sequences/InMemoryRelatedResourceSessions.cs), [RelatedResourceDemo.cs](../src/BolaDetector.Demo/RelatedResourceDemo.cs) |
| Updated composition | [Program.cs](../src/BolaDetector.Demo/Program.cs), [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs) |
| Added tests | [RelatedResourceSequenceTests.cs](../tests/BolaDetector.UnitTests/Execution/RelatedResourceSequenceTests.cs), [RelatedResourceHarnessTests.cs](../tests/BolaDetector.IntegrationTests/Documents/RelatedResourceHarnessTests.cs) |
| Extended process tests | [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs) |
| Updated documentation | [README](../README.md), [architecture rules](architecture-rules.md), [domain glossary](domain-glossary.md) |
