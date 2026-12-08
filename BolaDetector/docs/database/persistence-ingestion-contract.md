# Persistence ingestion contract

This proposed Application contract accepts existing supported results. Its envelope version is independent of the version 1 replay artifact format.

## Envelope v1

| Field | Required | Meaning |
| --- | --- | --- |
| `schema_version` | Yes | Exactly 1 initially. Reject unknown versions before interpreting nested data. |
| `project_id` | Yes | Existing project resolved under the authenticated owner's scope. An owner claim in the payload carries no authority. |
| `ingestion_key` | Yes | Opaque case-sensitive key, at most 128 ASCII characters, reused for retries of the same submission. Unique per project. |
| Run reference | Yes | Existing platform `run_id` or explicit create-historical/create-analysis mode. A managed run is allocated and bound to a configuration before execution. |
| Configuration version | Managed runs | Resolve the project configuration and its exact specification and model versions. An older report may leave them unknown. A reference conflicting with the stored run is invalid. |
| Report | Yes | Redacted projection from `DetectionReport` or `UnifiedDetectionReport`, with producer format and version, status, provenance and limitations. Original report label and producer timestamp are optional. |
| Assessments and verification | Optional | Ordered collections. Preserve original assessment, case and occurrence references where available. The database assigns ordinals per report and entry kind. Empty reports are supported. |
| Execution, finding and lifecycle | Optional | Original IDs, actor/resource/rule trace, state observations and cleanup where established. Retain nulls for unavailable fields. |
| Replay and functional reduction | Optional | Existing artifact bytes, comparison results or an existing synthetic reduction result. These are separate report sections. |

Record the authenticated collector provenance separately from the source claim made in the report. Preserve whether evidence comes from a trusted managed run, independent submission, configured runtime, owner runtime, authorized HTTP or in-memory lifecycle, synthetic fixtures, or a policy-only plan. A historical import may link a verified existing runtime row. Its source label carries no authority to create a trusted execution or vulnerability finding.

## Scope and validation

1. Check ownership, input format, resource limits and redaction first. Reject credentials, credential references, access tokens, authentication headers, raw protected bodies and unstructured copies of transport messages. Preserve nullable HTTP metadata for non-HTTP evidence.
2. Resolve immutable versions. Reuse configuration, OpenAPI correspondence, lifecycle, unified section, replay artifact and functional validation where applicable. Validate submitted summaries against admitted occurrences and distinct finding IDs. Missing optional results do not trigger execution, replay or reduction.
3. Preserve original execution, scenario and finding UUIDs where present. A runtime row requires a verified occurrence identity. A finding row requires the original finding UUID, matching runtime execution and engine provenance, and the original confirmed or potential verdict. Validate actor, resource, ownership, rule and expected decision when available. Synthetic or recorded verdicts with no established finding ID remain assessment evidence. Logical cases carry expected policy without an observed verdict or execution.
4. Validate lifecycle scope, ordered events and resource/parent references. Bind a lifecycle to an assessment only when resource and observation window agree. Preserve operation acknowledgement, independent after observation and cleanup as separate outcomes. Cleanup never supplies a missing Delete after observation.
5. Preserve the original and calculated replay verdict separately. Establish a same-report original entry link only when assessment context and artifact identity match. Accept a legitimate standalone replay result without an original link, and reject an explicitly contradictory link. Preserve the established version 1 limitations.
6. Retain valid incomplete, unsupported and partial results with status and diagnostics. Reject malformed envelopes, unsupported versions and contradictory links. A rejected replay input can be recorded as a diagnostic result without an artifact or verdicts.

## Idempotency and transactions

- Compute SHA-256 over a version-defined canonical representation of the admitted input, including project, requested run or create mode, configuration reference, evidence and optional sections. Preserve array order. Exclude server-assigned IDs and receipt time. Verify equal content where available. Hashes check equality and integrity without establishing producer authenticity.
- Same project and key with the same content returns the committed receipt and original allocated IDs. Same key with different content or run scope returns conflict. Keys in other projects are independent. Return authorization failures without disclosing hidden identifiers.
- Distinct keys may attach separate reports to the same run. Reuse execution, finding, lifecycle and artifact identities only when scope and immutable contents agree. Repeated execution or finding IDs in a different run of the same project conflict. Imports with established shared occurrences use the original run. Imports without authoritative IDs need the original ingestion key for retry deduplication.
- Parse and validate content before the write transaction. Inside one InnoDB transaction, recheck ownership, archive state, configuration references and run state. Write or reuse scoped identities, persist the receipt and projections, and update the managed-run status where applicable. Resolve concurrent writes via unique keys and re-read committed rows after rollback. Conflicts or write failures roll back the batch. Publish success after commit. Network execution takes place outside database transactions.
- Validate replay bytes with the existing strict reader and version 1 semantic validator. Store canonical UTF-8 bytes and a byte digest independently of the existing artifact ID. A replay match indicates classification agreement on prepared evidence. It supplies no independent reproduction evidence.

Design decisions still required include report and collection limits, canonicalization test vectors, external collector identity and trust, retention of idempotency receipts after purges, and any sharing of evidence outside a project.
