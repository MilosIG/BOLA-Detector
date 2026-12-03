# Phase 9.2 — Evidence preservation criteria

`AssessEvidencePreservation.Prepare` binds a confirmed finding reference to a validated Phase 9.1 generation and to a supplied fixture capture that supports the finding. The immutable specification retains the finding and execution IDs, the correlated verification (operation, actor, owner, organization, authorization rule and decision), protected-field comparison details, required owner baseline steps and their graph prerequisites. It retains resource creation and cleanup obligations through typed graph edges. Raw bodies are available only during evaluation by the existing verifier. The specification stores no raw responses.

`Execute` takes the original finding ID, a candidate sequence definition and an optional capture. It checks that required logical steps remain, retained steps and resources keep their original definitions, predecessor edges remain and resource prerequisites still imply reverse cleanup. The candidate then passes the existing executable sequence validator. Required edges are checked against the resulting graph. A candidate can omit independent work outside the required dependency closure, provided it preserves the obligations of any work it retains.

Semantic assessment reuses `VerifyControlledAuthorization` to correlate observed evidence with the validated OpenAPI case and compare it with the oracle. It compares operation and authorization context, the logical target, capture provenance and the existing protected-field comparison semantics from `CompareFindingCaptures`. Policy-only outcomes are not observations. `ReviewRedacted` reports incomplete semantic evidence even when callers have already verified artifact integrity. Existing fixture correlation supplies the trace evidence status and actor references. Diagnostics provide criterion, step, logical resource, evidence reference or dependency where applicable. Validation uses original or candidate declaration order for diagnostics.

| Status | Meaning |
| --- | --- |
| Preserved | Required structure and supplied semantic evidence agree. A successful preparation uses this status for the established original specification. |
| NotPreserved | An explicit preservation obligation is missing or the evaluated evidence differs. |
| IncompleteEvidence | Required correlated semantic evidence is unavailable, insufficient or redacted. |
| InvalidCandidate | The original finding reference is invalid or the sequence is structurally invalid. |
| Inconclusive | The original finding cannot be established or the provenance cannot support the comparison. |

This phase covers the existing controlled fixture Read capture profile. It neither verifies actual cleanup for a hypothetical candidate nor proves candidate execution. Cleanup assessment checks obligations, not outcomes. Equal comparison results describe evidence semantics and do not demonstrate equal raw field values across captures. Replay artifact v1, CLI commands and finding verdicts retain their existing contracts. No HTTP requests or candidate generation occur during assessment.

Phase 9.3 can consume the specification and diagnostics as preconditions for candidate generation. Any later execution or reproduction claim needs separate evidence.
