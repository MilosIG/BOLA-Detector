# Phase 8.7.6 — Redacted capture provenance and integrity

Capture mode adds two options to the existing controlled authorization CLI. An export compares the raw observation pair in memory and retains a typed summary. Offline review checks SHA-256 integrity before using the existing workflow to correlate evidence and derive the verdict. The original three-argument owner workflow and four-argument raw capture import retain their behavior. No HTTP requests are sent by export or review.

## Format and limits

The version 1 redacted capture is separate from the existing replay artifact v1. Its payload includes version 1 of the redaction policy, producer-supplied source ID and producer/version labels, a locally assigned creation timestamp, the original claimed execution ID, case ID and logical resource, and the observation metadata. It retains HTTP status, byte count, method, exact local fixture route, OpenAPI operation, actors, owner, organizations and available observation order and timestamps.

Export constructs an allowlisted payload from a correlated capture. It excludes entire bodies, all headers, cookie and token fields, credential references, transport error text, and fingerprints of protected content. It retains four prepared comparison flags and a Boolean response error indicator. Fields outside the input schema are discarded during export. If a configured secret occurs in otherwise retained metadata, export fails. Metadata labels must be bounded identifiers and should contain no secrets. Export creates a new file and rejects an existing output path.

The SHA-256 digest covers the canonical typed JSON payload. Whitespace and property order are immaterial. Changed payload values, duplicate JSON properties, unsupported versions, missing provenance, duplicate observations and inconsistent execution or ordering are rejected. An unkeyed hash detects changes relative to the recorded digest. A party that can rewrite the artifact can recompute the digest. Producer labels and capture metadata are producer assertions. Review independently verifies integrity and checks correlation against the supplied local OpenAPI and authorization model. It cannot reparse the bodies or independently verify claims about the original HTTP exchange. The existing finding classifier uses the prepared flags for the fresh offline verdict.

## CLI

From the solution directory, supply a local raw capture and a local metadata file:

```json
{
  "producer": {
    "sourceId": "fixture-run",
    "producer": "local-capture-harness",
    "producerVersion": "1.0"
  },
  "secrets": []
}
```

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --controlled-authorization-verification-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json capture.json --redact-to capture.redacted.json producer.json
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --controlled-authorization-verification-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json capture.redacted.json --review-redacted
```

The CLI reports the captured verification separately from logical cases. Exit code 0 indicates complete correlated evidence, 1 indicates an invalid file, integrity check or invalid generation, and 2 indicates incomplete correlation or evidence. Cleanup remains unavailable in this offline capture format.

The end-to-end test exports and reviews a synthetic capture, verifies that secrets are absent from the artifact and output, then rejects a modified payload. Integration tests exercise missing producer metadata, unsupported version, duplicate observations, inconsistent execution and order, and configured secret rejection. Live HTTP authorization testing and sequence minimization are separate requirements.

## Verification

The single-node Release build passed with zero warnings and errors. The single-node suite passed all 504 tests, including 316 unit, 155 integration and 33 end-to-end tests. Formatting, unstaged diff and staged diff checks passed. Git reported line-ending normalization warnings.
