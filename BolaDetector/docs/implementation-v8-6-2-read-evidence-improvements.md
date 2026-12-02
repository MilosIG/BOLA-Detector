# Phase 8.6.2 · Read evidence improvements

The Read verifier formerly compared serialized protected values and used an all-or-nothing projection that combined identity with field availability. The Write evidence preparer already used `JsonNode.DeepEquals` and recursively validated duplicate property names during parsing. Read now shares that parsing and structural comparison approach. Infrastructure owns the JSON logic, Application owns immutable typed evidence, and the existing Domain classifier remains authoritative.

## Comparison rules

Objects are compared by case-sensitive property name and recursively by value. Property ordering and formatting whitespace are insignificant. Arrays compare in order. Strings compare as decoded values, booleans compare by value, and null remains distinct from any non-null value. JSON types remain distinct. A missing property is separate from explicit null both in objects and in the field report. Malformed JSON and duplicate property names anywhere in a document render the observation unavailable. A non-object JSON root also cannot supply a Read evidence projection.

Read numbers compare by exact decimal value. The verifier normalizes the coefficient and decimal exponent without floating-point conversion, rounding, tolerance, or expansion of the exponent. Thus 1 and 1.0 compare equal, as do 100 and 1e2 and both signs of zero. Different large integer values remain distinct. Write retains its prior numeric comparison behavior. Existing HTTP size and parser depth limits remain in effect.

## Evidence and classification

Each response reports independently assessed identity, field availability and any parsing or observation issue. An exact string ID match verifies identity, a different string rejects it, and missing, non-string, or unreliable identity remains unknown. An object can provide fields without a verified identity. Field summaries distinguish complete, partial, absent and unavailable evidence. At the field level, present values, missing properties, explicit nulls, empty strings, and unavailable observations retain separate states.

Comparisons require a usable owner baseline response and verified identities for both responses. A structurally comparable value can be equal or different. If a value is missing or a prerequisite fails, the field comparison is unavailable. Top-level null and empty string can be compared structurally and still supply no usable protected value. Matching remains conservative. Every configured field must have usable matching evidence for the full match flag. Partial matches describe the configured projection and provide no conclusion about other fields or locations. Existing status, baseline and match inputs continue to govern the same classifier.

## Runtime and replay

`ScenarioResult` exposes an optional typed evidence section from the existing verifier. The authorized OpenAPI command exposes the same detail and retains its operation, rule, owner context, and case provenance. Its single runtime response supplies the owner baseline. The existing execution boundaries and credential mechanism remain in effect. Reports carry field names and categorical outcomes, with raw values confined to Infrastructure during assessment.

Version 1 replay artifacts still carry the aggregate flags and historical fingerprint shape. Stored identities and historical classifications are preserved. New Read fingerprints use the existing raw baseline projection for compatibility. The fingerprint is therefore a representation-specific reference to the baseline, while equality is semantic. Per-field evidence remains an in-memory and report contract and is outside the version 1 artifact. Phase 8.6.3 can reuse the typed evidence and continue to distinguish observation quality from workflow execution.

## Demonstration and tests

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --read-evidence-improvements-demo
```

The command runs the registered production verifier on deterministic synthetic JSON without starting an API. Unit cases exercise semantic equivalence and differences, numeric boundaries, ordering, presence states, identity independence, malformed and duplicate JSON, and immutability. Integration cases cover complete and incomplete owner evidence. Process tests exercise the offline command and the existing authorized loopback OpenAPI command. The offline fixtures do not represent observations from a target.

## Verification results

| Suite | Passed | Added |
| --- | ---: | ---: |
| Unit, including architecture | 299 | 17 |
| Integration | 75 | 1 |
| End-to-end | 25 | 1 |
| Total | 399 | 19 |

The standard Release build exited 1 and reported zero warnings and errors. The standard test invocation produced no test output during verification. The single-node build passed with zero warnings and errors. The full single-node test run passed with zero failures or skips. The single-node build and standard test attempt used a process-scoped `DOTNET_PROCESSOR_COUNT=4`. Formatting and the diff check passed.

The offline CLI exited 0 with all nine fixture checks passing. The existing OpenAPI-to-Read CLI also exited 0 against a fresh loopback fixture. It returned HTTP 200, `Verified`, `BaselineVerified=true`, and `NoViolationObserved` for the existing `secureRead` owner case. The full suite also exercised replay, evaluation, Write and CRUD regressions.

```powershell
dotnet build BolaDetector.sln -c Release
dotnet build BolaDetector.sln -c Release -m:1 -nr:false
dotnet test BolaDetector.sln -c Release --no-build
dotnet test BolaDetector.sln -c Release --no-build -m:1 -nr:false
dotnet format BolaDetector.sln --verify-no-changes --no-restore
git diff --check
```

See [Phase 8.6.1](implementation-v8-6-1-openapi-to-read-integration.md) for the controlled fixture startup command and the authorized OpenAPI command.
