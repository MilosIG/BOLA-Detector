# Phase 10.1 — Database design and ER modeling

Reviewed clean baseline `de50af9`, accepted for the supported core in Phase 9.6.6. This phase proposes the database design without deploying a schema.

EF Core, Pomelo, Identity and MySQL Compose configuration already exist. `BolaDbContext` exposes the project set and Identity storage. The repository has no checked-in migration or model snapshot. The authenticated project listing currently reads the full project set. Owner-scoped access is a prerequisite for introducing multi-user persistence.

The proposal uses 12 application tables anchored to the existing Identity user store. Scoped keys preserve original execution and finding identities. Immutable configuration versions, redacted evidence, lifecycle documents, and canonical replay bytes have distinct compatibility boundaries. Assessment occurrences, verified executions, and unique findings have distinct query semantics.

- [Database design and logical schema](database/database-design.md)
- [ER diagrams and foreign key matrix](database/entity-relationship-model.md)
- [Versioned ingestion contract](database/persistence-ingestion-contract.md)

## Recommended Phase 10.2 order

1. Confirm Identity key mapping, ownership, retention and provenance rules. Settle how any existing ownerless projects will be assigned or quarantined.
2. Establish the local Database First SQL baseline before reverse-engineering application persistence entities. Keep schema and verification scripts under the Git-ignored local `database/scripts/` directory. Verify the Identity owner FK type and collation, then implement owner-scoped project and immutable version storage. [Phase 10.2.2](implementation-v10-2-2-identity-database-schema.md)
3. Implement ingestion receipts and run, execution, finding, lifecycle and report projections. Test retries, concurrency, rollback, redaction and cross-owner access before exposing endpoints.
4. Add replay artifact storage and read models after the ingestion contract is verified. Check canonical version 1 bytes and artifact identities against existing fixtures.

Complete live OpenAPI-to-finding coverage, live unauthorized state-change evidence, T13 reproduction and T14 proof minimization remain open.

## Verification

Reviewed all 12 proposed application tables and their 20 foreign key references against the ER diagrams and cardinality matrix. Checked that historical run configuration references stay project-scoped, original execution and finding IDs are distinct, and the deletion rules protect historical evidence. The four new documents were also checked for trailing whitespace.

`git status --short` showed only the four new documentation files, and `git diff --check` passed. No build, test suite, migration or MySQL provisioning was run for this documentation-only change. Physical schema verification against MySQL remains a Phase 10.2 task.
