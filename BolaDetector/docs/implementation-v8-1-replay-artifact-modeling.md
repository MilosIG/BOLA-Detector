# Phase 8.1 · Replay artifact modeling

The artifact captures sanitized evidence metadata from an existing assessment. Artifact construction is not vulnerability reproduction. Live replay remains outside this phase.

## Architecture and contract

Application owns `RecordedEvidenceArtifact`, construction from `UnifiedAssessment`, and standalone structural validation. The builder preserves the original verdict and expected decision. The existing oracle and classifier remain responsible for producing assessments. Infrastructure registers the artifact services. Demo composes the existing assessment services with the artifact builder and serializes the resulting evidence categories. The source model exposes no artifact ingress from OpenAPI logical plans. The old Domain `ReplayArtifact` record remains available for source compatibility.

An artifact contains its version, content ID, assessment reference, original verdict, evidence source, category, expected decision, rule and execution or scenario references where available. Mutation assessments carry safe before and after metadata and applicable rules in memory, while Read results can pass through the existing verifier's typed comparison. Existing report JSON contracts retain their prior shape. Resource labels and types refer to the logical model. Artifacts omit concrete object and actor identifiers, raw bodies, actual state values, payloads, route strings, credential references and unstructured errors or narratives.

| Evidence | Preserved metadata |
| --- | --- |
| Read | Existing response status and size, error presence, typed baseline and protected-data comparison when available, and a recognized SHA-256 evidence fingerprint when present |
| Write | Prepared comparison of before, intended and after state, before and after availability and order, isolation, response status, lifecycle outcome and attribution issue |
| Delete | Independent baseline verification, resulting state and comparison, before and after availability and order, isolation, response status, lifecycle outcome and attribution issue |

Write and Delete response acknowledgements stay separate from state evidence. Cleanup does not establish a verified Delete assessment. An original uncertainty can coexist with an observed state comparison. Missing fields and supported limitations are explicit. For older Read results, only a narrowly recognized legacy fingerprint is retained from evidence text. Missing baseline comparison flags remain unknown.

The existing provenance labels distinguish synthetic, recorded, Read execution, authorized in-memory lifecycle and authorized local HTTP lifecycle assessments. A synthetic verdict remains a label on synthetic evidence. Standalone results carry no sequence. A matching recorded lifecycle can contribute logical resources, parent and dependency relationships, strictly ordered history, safe categorical outcomes and linked observation summaries. The source lifecycle does not record dependencies between individual steps, so its projection leaves those arrays empty. The validator can check explicit dependencies when present. It does not infer steps from isolated before and after metadata.

## Identity, validation and immutability

Version 1 IDs use SHA-256 over a version-tagged, length-prefixed, invariant encoding of the assessment reference, operation, provenance, original verdict, opaque execution and scenario references, logical scope, policy rule and decision, cleanup state, safe evidence metadata, and any normalized lifecycle history. Resource and relationship ordering and step dependency ordering are canonicalized for identity. Observation order remains material. Rule type equals the separately encoded resource type. Sequence source and execution are required to match the artifact. Derived limitations omit redundant identity input. The digest is a content fingerprint and supplies no authentication.

Validation returns a structured result with either an immutable artifact or diagnostic codes carrying field locations. It checks supported version, reference labels, category and provenance, rule compatibility, observation metadata, content identity, sequence scope, resource relationships, step ordering and unique step IDs. Step dependencies must refer to earlier steps, which rejects missing, forward, self and cyclic references. Relationship endpoints and graph cycles are checked separately. Immutable arrays contain immutable records throughout the artifact. Callers should supply stable non-sensitive labels for assessment and logical references. Version 1 accepts letters, digits, underscores, hyphens and dots in those labels.

## CLI

Run from the solution directory.

```powershell
dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --replay-artifact-demo
```

The command prepares fixed fixtures with the existing assessment pipeline and prints four structured artifact results plus an unsupported-version example. There is no target dependency. The command exits 0 when valid examples are accepted and version 999 is rejected with `RA_VERSION`.

The demonstration exited 0 and accepted the following version 1 artifacts. Each example has standalone evidence and no sequence.

| Example | Provenance | Preserved verdict | Evidence note |
| --- | --- | --- | --- |
| Read | Synthetic | NoViolationObserved | Owner baseline and protected-data match retained |
| Write | Synthetic | NoViolationObserved | Intended change retained as a prepared comparison |
| Delete | Recorded fixture | NoViolationObserved | Independent baseline and verified absence retained |
| Delete with missing baseline | Synthetic | LimitedVerification | Incomplete observation window retained |

All four examples preserved the configured expected allowance. Version 999 returned `RA_VERSION` at `version` and no artifact.

## Source inventory

- Application model and use cases. [RecordedEvidenceArtifact.cs](../src/BolaDetector.Application/Models/Reporting/RecordedEvidenceArtifact.cs), [BuildRecordedEvidenceArtifact.cs](../src/BolaDetector.Application/UseCases/BuildRecordedEvidenceArtifact.cs), [ValidateRecordedEvidenceArtifact.cs](../src/BolaDetector.Application/UseCases/ValidateRecordedEvidenceArtifact.cs)
- Existing result and evaluator evidence handoffs. [ScenarioResult.cs](../src/BolaDetector.Application/Models/Reporting/ScenarioResult.cs), [DetectionEngine.cs](../src/BolaDetector.Engine/Execution/DetectionEngine.cs), [RecordedWriteAssessment.cs](../src/BolaDetector.Application/Models/Detection/RecordedWriteAssessment.cs), [RecordedDeleteAssessment.cs](../src/BolaDetector.Application/Models/Detection/RecordedDeleteAssessment.cs), [EvaluateRecordedWrite.cs](../src/BolaDetector.Application/UseCases/EvaluateRecordedWrite.cs), [EvaluateRecordedDelete.cs](../src/BolaDetector.Application/UseCases/EvaluateRecordedDelete.cs), [UnifiedDetectionReport.cs](../src/BolaDetector.Application/Models/Reporting/UnifiedDetectionReport.cs), [RunUnifiedDetectionAnalysis.cs](../src/BolaDetector.Application/UseCases/RunUnifiedDetectionAnalysis.cs)
- Demo and registrations. [ReplayArtifactDemo.cs](../src/BolaDetector.Demo/ReplayArtifactDemo.cs), [UnifiedDetectionDemo.cs](../src/BolaDetector.Demo/UnifiedDetectionDemo.cs), [Program.cs](../src/BolaDetector.Demo/Program.cs), [DetectionServiceCollectionExtensions.cs](../src/BolaDetector.Infrastructure/DependencyInjection/DetectionServiceCollectionExtensions.cs)
- Verification and repository documentation. [RecordedEvidenceArtifactTests.cs](../tests/BolaDetector.UnitTests/Findings/RecordedEvidenceArtifactTests.cs), [LocalRegressionTests.cs](../tests/BolaDetector.EndToEndTests/LocalRegressionTests.cs), [README](../README.md), [Domain glossary](domain-glossary.md)

## Verification

The full single-node regression run passed, including the architecture and existing Read and CRUD regressions.

| Suite | Historical Phase 7.5 baseline | Phase 8.1 passes |
| --- | ---: | ---: |
| Unit | 263 | 266 |
| Integration | 50 | 50 |
| End-to-end | 18 | 19 |
| Total | 331 | 335 |

The run had zero failures and skips. New tests verify evidence categories, decisions and verdict preservation, identity stability and tampering, invalid schema versions and category mismatches, lifecycle scope and provenance, immutable steps, ordering and dependency rejection, missing baseline handling, and CLI redaction. Both CLI invocations exited 0 and produced identical JSON.

The standard Release command exited 1 with zero reported warnings and errors and no actionable diagnostic. Both single-node build commands passed with zero warnings and errors. Formatting verification passed after correcting whitespace in the initial implementation. `git diff --check` passed.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1
dotnet build BolaDetector.sln -c Release -m:1 --no-restore
dotnet test BolaDetector.sln -c Release --no-build -m:1
dotnet format BolaDetector.sln --verify-no-changes --no-restore
dotnet src/BolaDetector.Demo/bin/Release/net8.0/BolaDetector.Demo.dll --replay-artifact-demo
```

## Limits and Phase 8.2

This contract supports passive evidence review at the level of retained comparisons. It cannot reconstruct original protected values or establish reproducibility from incomplete observations. Phase 8.2 can add persistence for this versioned sanitized shape and validate it on load. Storage contracts, evidence reanalysis and sequence minimization remain future work.
