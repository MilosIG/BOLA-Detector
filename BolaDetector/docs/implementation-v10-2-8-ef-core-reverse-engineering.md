# Phase 10.2.8 — EF Core reverse engineering

The physical `bola` schema is the source of truth. Pomelo reverse-engineered the twelve application tables from the local MySQL 8.4.13 instance. The starting worktree was clean at `043102d`. Phase 10.2.7 recorded 152 PASS results before scaffolding.

The solution uses .NET SDK 8.0.133, Pomelo 8.0.3, EF Core runtime 8.0.13 and EF Core Design 8.0.11. The local manifest pins `dotnet-ef` 8.0.13. The existing runtime dependencies and target frameworks remain in place.

## Integrated model

Internal persistence classes and separate `IEntityTypeConfiguration` implementations live in Infrastructure. `BolaDbContext` calls the Identity base model first and then adds the application mappings. Identity remains on the existing CLR types and retains its indexes and cascade relationships. Explicit 255-character key lengths align Identity's keys and references with the physical schema. Application-only scaffolding omitted the FK to `AspNetUsers`. The project mapping restores that FK with `owner_user_id` and restrictive delete behavior.

| Physical table | CLR entity |
| --- | --- |
| `projects` | `ProjectEntity` |
| `openapi_specification_versions` | `OpenapiSpecificationVersionEntity` |
| `authorization_model_versions` | `AuthorizationModelVersionEntity` |
| `detection_configuration_versions` | `DetectionConfigurationVersionEntity` |
| `detection_runs` | `DetectionRunEntity` |
| `scenario_executions` | `ScenarioExecutionEntity` |
| `findings` | `FindingEntity` |
| `run_lifecycles` | `RunLifecycleEntity` |
| `detection_reports` | `DetectionReportEntity` |
| `report_assessments` | `ReportAssessmentEntity` |
| `replay_artifacts` | `ReplayArtifactEntity` |
| `report_replay_results` | `ReportReplayResultEntity` |
| `AspNetUsers` | `IdentityUser` |
| `AspNetRoles` | `IdentityRole` |
| `AspNetUserClaims` | `IdentityUserClaim<string>` |
| `AspNetRoleClaims` | `IdentityRoleClaim<string>` |
| `AspNetUserLogins` | `IdentityUserLogin<string>` |
| `AspNetUserRoles` | `IdentityUserRole<string>` |
| `AspNetUserTokens` | `IdentityUserToken<string>` |

The old context mapped the domain `ApiProject` by convention, including `BaseUrl` and `OpenApiDocument` fields absent from physical `projects`. The existing reader queries `project_id` and `name` and returns the same domain contract. Legacy fields with no source column retain their empty defaults. Selecting a specification version or resolving a base URL is outside this mapping phase.

`BINARY(16)` keys and `BINARY(32)` digests map to raw byte arrays. MySqlConnector uses `GuidFormat=None` so it leaves binary values intact. The project reader decodes RFC 4122 bytes via the big-endian constructor. The known vector `00112233445566778899AABBCCDDEEFF` decodes to `00112233-4455-6677-8899-aabbccddeeff`. Application timestamps map to `DateTime` with six fractional digits. UTC remains a caller responsibility because MySQL DATETIME carries no time zone.

Unsigned integers map to `uint`, `ushort` and `byte` with matching nullable types. Nullable flag fields preserve the stored numeric values. JSON maps to strings explicitly typed as MySQL JSON, and canonical replay bytes and specification content remain MEDIUMBLOB. Column-specific ASCII and UTF-8 collations are explicit. The model also carries ordered primary keys, unique indexes and nullable composite FKs. Optional associations remain optional when any nullable FK component is absent.

Pomelo scaffolded scoped key order, indices and column collations. Integration explicitly pins store types and datetime precision, maps restrictive actions, and adds CHECK metadata from the local schema definitions. The database enforces CHECKs and referential update rules. EF metadata does not run those CHECK expressions or encode an independent ON UPDATE action.

## Repeat the scaffold safely

Run from `BolaDetector/`. Restore the local tool with `dotnet tool restore`. Prepare a new disposable .NET 8 Web SDK project under the ignored `database/` directory, outside all production projects. Give it Pomelo 8.0.3 and EF Core Design 8.0.11 references and a minimal startup entry point consisting of `WebApplication.CreateBuilder(args).Build().Run()`. Set `ConnectionStrings__Scaffold` in that shell via local secret configuration for the existing database. Set `GuidFormat=None` in the secret configuration and keep its value out of console output.

The command used the following arguments. Here `$scratch` is the disposable project directory. No overwrite flag is needed with a fresh directory. [EF Core reverse engineering](https://learn.microsoft.com/en-us/ef/core/managing-schemas/scaffolding)

```powershell
dotnet ef dbcontext scaffold 'Name=ConnectionStrings:Scaffold' Pomelo.EntityFrameworkCore.MySql `
    --project $scratch --startup-project $scratch --context ScaffoldContext `
    --context-dir Generated --output-dir Generated/Entities --namespace BolaDetector.Scaffold --no-onconfiguring `
    --table projects --table openapi_specification_versions --table authorization_model_versions `
    --table detection_configuration_versions --table detection_runs --table scenario_executions --table findings `
    --table run_lifecycles --table detection_reports --table report_assessments --table replay_artifacts `
    --table report_replay_results
```

Review the generated files in isolation, compare them to the live metadata and approved definitions, and port only intentional changes into Infrastructure. Generated temporary contexts, credentials, SQL scripts, dumps and database files stay local and excluded from Git.

## Verification and next phase

Run `dotnet build BolaDetector.sln -c Release`, `dotnet test BolaDetector.sln -c Release --no-build`, `dotnet format BolaDetector.sln --verify-no-changes --no-restore`, and `git diff --check`. Supply the read-only local connection as `BOLA_SCHEMA_READ_CONNECTION` to enable the live NUnit metadata comparison and project query. The test reads only local schema metadata and the existing project projection. The regular suite constructs the model and checks key facets without a database connection.

The Release build finished with zero warnings or errors. All 583 NUnit tests passed, including the architecture rules, live MySQL comparison and UUID vector. MySQL 8.4.13 matched the model across 19 tables for column types, nullability, character sets, collations, ordered keys, indexes and FK delete rules. All named CHECKs were present and enforced. The live project projection executed and returned zero rows, so materialization of non-empty records remains unverified. Formatting and whitespace checks passed. All eleven local SQL SHA-256 hashes matched their starting values, and Git tracked no SQL files.

Phase 10.2.9 can proceed with the integrated mappings. Backend persistence services, transactional ingestion, write/read round-trip verification and project authorization remain for later phases.
