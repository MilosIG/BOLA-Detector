# Phase 9.1 — Sequence dependency modeling

The executable sequence generator exposes an immutable `DependencyGraph`. The application builds it from the authored `IdentityReadStep.DependsOn` and `ResourceRelationship` collections in the same planning path used before execution. Original logical identifiers are preserved. The node kind distinguishes a logical step from its authorization and evidence stages, or a resource from its creation, availability and cleanup stages.

| Dependency | Example |
| --- | --- |
| Resource creation | Create the document before creating its attachment. |
| Resource availability | Observe the created document before using its binding. |
| Read after creation | Resolve an observed document before evaluating access for its Read. |
| Step completion | Complete an authored predecessor before running its dependent step. |
| Write before Delete | Complete the declared attachment Write before the Delete of that attachment. |
| Authorization context | Evaluate the actor and resource context before the logical step. |
| Evidence | Assess available runtime observations after the corresponding logical step. Policy-only steps carry no runtime evidence stage. |
| Cleanup | Creation establishes a resource cleanup obligation. Cleanup follows attempted sequence work, and dependent resources precede their prerequisites during cleanup. |

The graph builder rejects unknown endpoints, duplicate typed node IDs, duplicate endpoint pairs, self-dependencies, cycles and cleanup edges with incompatible endpoints. The sequence projection derives creation and reverse cleanup edges from every declared resource relationship. Existing resource validation requires valid endpoints, earlier prerequisites and an eligible parent for each attachment. It also keeps existing actor, operation and mutation constraints. A graph can produce a valid topological order for an unordered definition, but an executable sequence with a forward reference is rejected instead of being rearranged.

Consumers can inspect direct predecessors and dependents, transitive prerequisites, nodes without incoming edges, and logical steps without an authored step prerequisite. Topological order breaks ties by node input order. Transitive dependencies are returned in that same topological order.

The lifecycle executor and registry continue to own runtime bindings and cleanup, including recovery after failed work. Graph edges describe structural relationships and do not gate cleanup on successful evidence collection. The graph does not model the executor's full scheduling barriers, retries or conditional recovery and cannot be used as an execution schedule. Replay artifact v1 still reads and writes its existing step dependencies. This phase adds no minimization.
