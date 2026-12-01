# Phase 8.2 · Replay artifact persistence

This phase saves and loads the existing version 1 recorded evidence artifact. The original verdict, provenance, recorded scope, typed evidence and limitations survive persistence. Loading an artifact establishes content consistency for offline review. It does not reproduce a vulnerability.

## Architecture

Application owns the storage port and result contracts. `PersistRecordedEvidenceArtifact` invokes the existing validator before saving and after reconstruction on load. Infrastructure owns the local file adapter and version 1 JSON codec. The Demo composition uses the same use case as other callers. Domain, Engine and the original artifact identity algorithm are unchanged.

## Version 1 JSON

The file contains one UTF-8 JSON artifact with exact property names and string enums. The evidence object starts with a `Category` discriminator whose values are `Read`, `Write` and `Delete`. Those are the only polymorphic types composed by the codec. The serialized artifact includes each supported stored field, including explicit nulls. All stored fields are required on input. Missing, null, false, empty collections and non-null unavailable enum values are handled distinctly. Computed properties such as `HasSequence` are derived from the loaded model. Version 1 rejects unknown properties, duplicate property names including case variants, and unsupported evidence discriminators.

Output uses fixed indentation, string enum names, and deterministic model property order. Resource and relationship collections and step dependencies use the identity algorithm's canonical ordering. Recorded step order stays intact. Fingerprint hex casing uses the lowercase equivalent defined by the identity algorithm. Save, load and save again produce identical bytes for the canonical representation. The original verdict is carried through unchanged.

## Local file behavior

The caller supplies a local `.json` path in an existing directory. The adapter rejects URL, UNC and Windows mapped network paths, and checks file and directory entries for symbolic links and reparse points. It makes no network requests or external reference resolution. The caller should use a trusted local directory. Managed path checks are subject to concurrent changes in directory entries and cannot certify the backing filesystem of an operating-system mount.

Artifacts are limited to 1 MiB. Save bounds the encoded output before writing. Load uses a preliminary length check and a capped actual read of at most 1 MiB plus one byte. JSON depth is capped at 32. Save validates the artifact, writes a uniquely named same-directory temporary file using exclusive creation, flushes it, and publishes with a same-directory move that fails if the destination exists. No overwrite mode is exposed. This avoids partial final files on filesystems with atomic same-directory publication. Crash durability of directory metadata is outside the contract. Cleanup best-effort deletes only the temporary file owned by the current operation. Concurrent writers compete for one destination.

Load parses the bounded UTF-8 input, checks duplicate keys and the declared version, reconstructs the immutable model and validates it with its stored ID. Incomplete evidence passes when the existing validator accepts it. Cancellation propagates as `OperationCanceledException`. Cancellation is checked before access, around synchronous work, during asynchronous I/O, and before publication. After publication, save reports its completed outcome.

| Diagnostic | Meaning |
| --- | --- |
| `RA_VERSION` | Unsupported artifact schema version |
| `RA_JSON` | Malformed JSON, invalid UTF-8 or excessive nesting |
| `RA_STRUCTURE` | Invalid shape, missing field, unknown field or wrong field type |
| `RA_DUPLICATE_PROPERTY` | Ambiguous duplicated JSON property |
| `RA_EVIDENCE_CATEGORY` | Unsupported evidence representation or category mismatch |
| `RA_ID` | Stored identity differs from the original versioned content calculation |
| `RA_PATH` | Unsupported local path or filesystem link |
| `RA_NOT_FOUND` | Missing source |
| `RA_LIMIT` | Size exceeds 1 MiB |
| `RA_EXISTS` | Existing destination preserved |
| `RA_FILE` | File access or publication failed |

Other validation diagnostics from Phase 8.1 are preserved. File failures use fixed public messages without reporting local paths or exception details. The SHA-256 identity checks deterministic content consistency. Anyone able to edit both the content and its ID can create a replacement with a matching digest. Authenticity and trusted provenance require separate controls.

## CLI

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-artifact-persistence-demo
```

The Demo prepares six synthetic or recorded fixtures, including the synthetic confirmed verdict and a prepared lifecycle history. It round-trips each in an owned temporary directory, compares canonical bytes, tests rejection paths and removes the directory. The summary contains evidence categories, preservation flags and diagnostics. Correct expected rejections contribute to exit 0. The existing modeling command remains available.

The persistence demo exited 0. All six round trips preserved the artifact identity, verdict, expected decision, provenance and limitations, and all six reserialized to identical bytes. The prepared lifecycle retained its sequence, the missing-baseline case retained `LimitedVerification`, and the synthetic Read retained `ConfirmedViolation` with synthetic provenance. Rejection diagnostics were `RA_VERSION` for version 999, `RA_ID` for edited content, and `RA_JSON` for malformed JSON. The original modeling demo also exited 0.

## Source inventory

- Application port, results and use case. [IRecordedEvidenceArtifactStore.cs](../src/BolaDetector.Application/Abstractions/Reporting/IRecordedEvidenceArtifactStore.cs), [PersistRecordedEvidenceArtifact.cs](../src/BolaDetector.Application/UseCases/PersistRecordedEvidenceArtifact.cs)
- Infrastructure codec, filesystem adapter and DI. [RecordedEvidenceArtifactJson.cs](../src/BolaDetector.Infrastructure/Reporting/RecordedEvidenceArtifactJson.cs), [LocalRecordedEvidenceArtifactStore.cs](../src/BolaDetector.Infrastructure/Reporting/LocalRecordedEvidenceArtifactStore.cs), [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs)
- Demo and usage. [ReplayArtifactPersistenceDemo.cs](../src/BolaDetector.Demo/ReplayArtifactPersistenceDemo.cs), [ReplayArtifactDemo.cs](../src/BolaDetector.Demo/ReplayArtifactDemo.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [README](../README.md)
- Tests. [RecordedEvidenceArtifactPersistenceTests.cs](../tests/BolaDetector.IntegrationTests/Configuration/RecordedEvidenceArtifactPersistenceTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs)

## Verification

Integration tests cover typed Read reconstruction, canonical bytes, invalid save inputs, version and content identity checks, malformed and ambiguous JSON, unknown and missing fields, file paths, actual size limits, cancellation, concurrent publication and temporary-file cleanup. The process test verifies all six scenarios and three rejection paths.

| Suite | Historical Phase 8.1 baseline | Phase 8.2 passes |
| --- | ---: | ---: |
| Unit, including architecture | 266 | 266 |
| Integration | 50 | 63 |
| End-to-end | 19 | 20 |
| Total | 335 | 349 |

The full single-node suite passed with zero failures or skips. The standard test invocation produced no test output during verification. The standard Release build exited 1 without an actionable diagnostic. An initial single-node build exposed an incorrect named argument to `ReadAtLeastAsync`. After correction, both single-node build forms passed with zero warnings and errors. Formatting verification and `git diff --check` passed.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1
dotnet build BolaDetector.sln -c Release -m:1 --no-restore
dotnet test BolaDetector.sln -c Release --no-build
dotnet test BolaDetector.sln -c Release --no-build -m:1
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-artifact-persistence-demo
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --replay-artifact-demo
dotnet format BolaDetector.sln --verify-no-changes --no-restore
git diff --check
```

## Phase 8.3

Phase 8.3 can consume validated loaded artifacts through the Application use case. Available comparisons and lifecycle history are limited to what the version 1 artifact captured. Raw evidence, runtime execution and evidence comparison remain outside persistence.
