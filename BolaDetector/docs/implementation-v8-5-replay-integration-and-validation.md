# Phase 8.5 · Integrated offline replay

`RunReplayWorkflow` coordinates the existing artifact builder, validator, persistence use case, reanalysis and comparison. Application owns the immutable input and reporting models and the cross-stage checks. Infrastructure composes the workflow with the existing bounded local JSON store. The workflow uses the same version 1 artifacts, classifiers, comparison rules and public entry points as earlier phases. Internal construction, load and reanalysis handoffs let the coordinator report the stages that ran and use validated evidence directly. Public callers still receive the original validation behavior.

## Entry modes and stage semantics

| Mode | Input | Stages before reanalysis |
| --- | --- | --- |
| `InMemory` | Immutable recorded artifact | Validate, then optionally save, load and validate the loaded artifact |
| `PreparedEvidence` | Unified assessment, optional matching lifecycle and supported version | Construct using the existing builder, validate, then optionally save, load and validate the loaded artifact |
| `Persisted` | Local artifact path accepted by the existing store | Load and decode versioned JSON, then validate the reconstructed artifact |

Stages are reported in a fixed order. `Completed` means the operation succeeded. It includes a reanalysis that found insufficient inputs and a comparison that found disagreement. `Failed` carries the existing diagnostic for the operation that rejected the input. `NotExecuted` means a prerequisite failed. `NotApplicable` means the mode or options omit the operation. A schema version rejected by the JSON codec fails loading. An identity rejected after decoding fails validation. A round trip records validation of the original and loaded artifacts separately.

The single-entry method uses the batch path. Each submission occupies one row in input order. Rejected submissions contribute an invalid row and retain the stage diagnostics, with null artifact context and calculated verdict. This row is an input to aggregate counting even when the individual reanalysis and comparison stages were skipped. `Unavailable` preserves the validated artifact context, original verdict and missing-input diagnostics. `LimitedVerification` is a comparable calculated verdict with its limitations intact. File and input failures are isolated to their entries. Cancellation ends the run. Duplicate validated artifact identities list their zero-based submission indexes and still count once per submission. These counts describe comparison rows.

A report is `Completed` when every entry is comparable and consistency checks pass, including batches with mismatches. `Incomplete` means there are invalid or unavailable entries and the report reconciles. `Inconsistent` means an internal cross-stage check failed. An empty batch is completed, with zero counts and null rates where denominators are zero.

## Validation and persistence

Component validation checks the artifact format, content, provenance and identity. Cross-stage validation checks that the loaded versioned identity matches the validated source, that reanalysis carries the original verdict and expected decision along with assessment, execution, scenario, source, operation, cleanup, sequence and limitation metadata, and that comparison carries the correct outcome and calculated verdict. It checks diagnostic and limitation propagation and reconciles totals, matrix counts and both grouping dimensions, including the unclassified entries. Aggregate rates, transitions and grouping remain owned by `CompareReplayResults`. The versioned identity binds the artifact's canonical content. Origin authentication requires an independent mechanism.

Round trips require an explicit path, use the existing no-overwrite rule and apply existing bounds, version checks and validation on load. A failed save prevents loading and reanalysis. No paths appear in semantic workflow results. Entry and stage order, diagnostics and aggregate output are deterministic for equivalent input and storage state. Repeating a write to the same destination can yield `RA_EXISTS`. Persistence equivalence compares semantic comparison results independently of stage mode and status.

## Historical sequence metadata

Reports carry the immutable sequence already present in the validated artifact, including execution identity, provenance, logical resources and types, relationships, ordered categories and outcomes, dependencies when recorded, observations, parent verification and unresolved cleanup. A standalone artifact has a false sequence flag. A rejected artifact has a null flag. Evidence limitations remain visible independently of the flag. Version 1 can canonicalize resource, relationship and dependency ordering during storage while retaining recorded step order.

Phase 9 can reuse `RecordedEvidenceArtifact`, `ArtifactSequence`, `ReanalysisArtifactContext` and the comparison report as read-only inputs. A future minimization contract would require verified step dependency and evidence sufficiency semantics. The existing lifecycle projection can omit step dependencies where the source lacked them.

## Demonstration and metrics

Run from the solution directory.

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-workflow-demo
```

The original nine-entry comparison fixture supplies six matches across Read, Write and Delete, including calculated ConfirmedViolation and LimitedVerification, one intentional synthetic mismatch, one legacy Read unavailable with `RE_INPUT_MISSING`, and one invalid identity with `RA_ID`. Agreement is 6/7 (85.7143%), disagreement is 1/7 (14.2857%), reanalysis coverage is 7/8 (87.5%), overall comparable coverage is 7/9 (77.7778%) and overall matching proportion is 6/9 (66.6667%). Separate checks cover malformed JSON, an unsupported stored version, an existing destination and the continuation of a valid entry. The round-trip and persisted comparisons reproduce the in-memory lifecycle comparison, including three recorded steps. The demo uses an owned temporary directory and compares independent executions of the primary batch.

Reanalysis uses prepared evidence. Agreement measures classification consistency. Independent evidence is required to establish classification correctness. Sequences are historical metadata. The workflow collects zero fresh authorization observations. Executable replay, live vulnerability reproduction and sequence minimization are deferred.

## Phase 8 completion matrix

| Phase | Implemented capability | Verification | Limitation or deferred capability |
| --- | --- | --- | --- |
| 8.1 | Immutable versioned artifact and validated identity | Artifact unit and CLI regressions | Only supported prepared evidence is projected |
| 8.2 | Bounded local version 1 JSON storage | Persistence integration and CLI regressions | Local files only |
| 8.3 | Offline reanalysis with original verdict and limitations | Reanalysis unit, integration and CLI regressions | Missing classifier inputs can make reanalysis unavailable |
| 8.4 | Individual and batch verdict comparison | Comparison unit, integration and CLI regressions | Agreement describes consistency |
| 8.5 | Integrated workflow, stage reporting and cross-stage validation | Workflow consistency unit tests, real-store integration test and CLI process test | Live replay and sequence minimization deferred |

## Verification


| Suite | Phase 8.4 baseline | Phase 8.5 passes | New tests |
| --- | ---: | ---: | ---: |
| Unit, including architecture | 278 | 280 | 2 |
| Integration | 65 | 66 | 1 |
| End-to-end | 22 | 23 | 1 |
| Total | 365 | 369 | 4 |

The single-node suite passed with zero failures and skips, including the existing Read and CRUD regressions. Unit tests inject inconsistent entry and aggregate results. The real-store test checks ordering, repeated identities, isolation after a failed save, unsupported input, equivalence and the empty batch. The process test verifies the integrated CLI's stage statuses and expected outcomes.

The standard Release build exited 1 with zero warnings and zero errors and no actionable diagnostic. The standard test invocation produced no test output during verification. The single-node Release build passed with zero warnings and errors. The single-node test run, both CLI commands, formatting verification and the diff check passed. The workflow demo returned true for expected failures, repeat-run determinism and persistence equivalence.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1
dotnet build BolaDetector.sln -c Release -m:1 --no-restore -nr:false
dotnet test BolaDetector.sln -c Release --no-build
dotnet test BolaDetector.sln -c Release --no-build -m:1 -nr:false
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-workflow-demo
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-comparison-demo
dotnet format BolaDetector.sln --verify-no-changes --no-restore
git diff --check
```
