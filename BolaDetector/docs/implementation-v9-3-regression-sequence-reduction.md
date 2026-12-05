# Phase 9.3 — Authorized functional regression sequence reduction

This implementation reduces authorized functional regression sequences. It does not implement vulnerability reproduction or vulnerability-specific sequence minimization.

The Application use case accepts an immutable, synthetic, single-document fixture. Its operations describe document creation, verification of the created state, update, verification of the updated state, deletion, verification of absence, and optional read-only observations. The model carries logical IDs and prerequisites. It has no identity, endpoint, credentials, finding, or replay inputs. The demo constructs the fixture directly and runs without HTTP, adapters, or DI registration.

The use case validates the original fixture before searching. It builds the existing `SequenceDependencyGraph` from declared prerequisites and checks that its topological order matches the supplied order. The fixed lifecycle requires the six core operations in order and permits observations only while the document exists. This preserves the required assertion steps and cleanup even when the fixture omits explicit links between those operations. Every candidate retains the original identifiers, step order, and prerequisite declarations. A candidate with a missing prerequisite is rejected even when the removed step is an optional observation.

The search splits the remaining observations into up to two contiguous partitions in fixture order and tries dropping each partition from left to right. After a successful drop it restarts at two partitions. When no partition can be removed, it doubles the number of partitions up to singleton removals. The evaluation cache keys candidates by their retained original step positions. The positive evaluation budget defaults to 100 unique candidates, including rejected ones. Baseline validation does not consume budget.

The result includes original and remaining counts, removed IDs, retained assertion IDs, dependency validation, and the number of candidate evaluations. A completed search reports `Reduced` or `Irreducible`. An invalid baseline reports `InvalidOriginal` without evaluating candidates. If an unevaluated candidate remains when the budget runs out, the result reports `EvaluationBudgetExhausted` and retains the most recent validated candidate. The partition search gives reproducible results for the same fixture and budget and makes no global minimality claim.

Run the demonstration from the solution directory.

```sh
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --regression-sequence-reduction-demo
```

The demo reduces eight steps to six in two evaluations by removing `observe-created` and `observe-updated`. It retains `verify-created`, `verify-updated`, and `verify-absent` in the required lifecycle order.

For a candidate with n steps and e dependency edges, graph construction and topological ordering take O(e + n log n) time. The search evaluates at most the configured number of unique candidates and stores a key of up to n positions for each. Offline validation checks fixture structure and which assertion steps remain. Actual document state and assertion outcomes require executing a functional test separately.
