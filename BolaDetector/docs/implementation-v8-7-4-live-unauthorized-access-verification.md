# Phase 8.7.4 — Passive evidence validation

The integrated demonstration continues to execute owner operations on the local fixture. The non-owner cases remain logical in that demonstration. This change tightens the existing passive fixture verifier, which accepts observations already collected by the test harness.

The existing authorization oracle supplies the expected decision and the semantic Read verifier checks the scoped owner baseline. For the fixture's explicit denial contract, only a measured empty HTTP 403 with a verified baseline can establish enforcement. An HTTP 401 leaves authentication unverified. An HTTP 404 leaves the reason for absence undetermined. HTTP 500 and a missing baseline also give limited verification. The Domain classifier and replay format retain their existing contracts.

The regression cases use synthetic observations for these four failure modes. The existing integration test continues to exercise enforcement using its previously collected HTTP 403 response. The current owner-only CLI and its existing working directory, inputs and credentials are documented in the phase 8.7.3 report.
