# Entity–relationship model

The two diagrams share the same `detection_runs` table. The [column and index catalog](database-design.md#logical-schema) defines exact MySQL types and non-key attributes. All parent-to-child relationships allow zero children.

```mermaid
erDiagram
    AspNetUsers ||..o{ projects : owns
    projects ||--o{ openapi_specification_versions : versions
    projects ||--o{ authorization_model_versions : versions
    projects ||--o{ detection_configuration_versions : versions
    openapi_specification_versions o|..o{ detection_configuration_versions : supplies
    authorization_model_versions ||..o{ detection_configuration_versions : supplies
    projects ||--o{ detection_runs : contains
    detection_configuration_versions o|..o{ detection_runs : configures

    AspNetUsers {
        string Id PK
    }
    projects {
        UUID project_id PK
        string owner_user_id FK
    }
    openapi_specification_versions {
        UUID project_id PK,FK
        int version_no PK
    }
    authorization_model_versions {
        UUID project_id PK,FK
        int version_no PK
    }
    detection_configuration_versions {
        UUID project_id PK,FK
        int version_no PK
        int openapi_version_no FK
        int authorization_version_no FK
    }
    detection_runs {
        UUID project_id PK,FK
        UUID run_id PK
        int configuration_version_no FK
    }
```

```mermaid
erDiagram
    detection_runs ||--o{ scenario_executions : scopes
    scenario_executions ||--o{ findings : produces
    detection_runs ||--o{ run_lifecycles : contains
    detection_runs ||--o{ detection_reports : contains
    detection_reports ||--o{ report_assessments : presents
    scenario_executions o|..o{ report_assessments : supports
    findings o|..o{ report_assessments : referenced_by
    run_lifecycles o|..o{ report_assessments : contextualizes
    projects ||--o{ replay_artifacts : owns
    detection_reports ||--o{ report_replay_results : presents
    replay_artifacts o|..o{ report_replay_results : supplies
    report_assessments o|..o{ report_replay_results : original

    projects {
        UUID project_id PK
        string owner_user_id FK
    }
    detection_runs {
        UUID project_id PK,FK
        UUID run_id PK
        int configuration_version_no FK
    }
    scenario_executions {
        UUID project_id PK,FK
        UUID run_id PK,FK
        UUID execution_id PK
        UUID scenario_id
    }
    findings {
        UUID project_id PK,FK
        UUID run_id PK,FK
        UUID execution_id PK,FK
        UUID finding_id PK
    }
    run_lifecycles {
        UUID project_id PK,FK
        UUID run_id PK,FK
        UUID lifecycle_id PK
    }
    detection_reports {
        UUID project_id PK,FK
        UUID run_id PK,FK
        UUID report_id PK
    }
    report_assessments {
        UUID project_id PK,FK
        UUID run_id PK,FK
        UUID report_id PK,FK
        string entry_kind PK
        int entry_no PK
        UUID execution_id FK
        UUID finding_id FK
        UUID lifecycle_id FK
    }
    replay_artifacts {
        UUID project_id PK,FK
        string artifact_id PK
    }
    report_replay_results {
        UUID project_id PK,FK
        UUID run_id PK,FK
        UUID report_id PK,FK
        int result_no PK
        string artifact_id FK
        string original_entry_kind FK
        int original_entry_no FK
    }
```

## Composite reference review

| Child reference | Parent key | Cardinality from child |
| --- | --- | --- |
| `projects(owner_user_id)` | `AspNetUsers(Id)` | Exactly one |
| `openapi_specification_versions(project_id)` | `projects(project_id)` | Exactly one |
| `authorization_model_versions(project_id)` | `projects(project_id)` | Exactly one |
| `detection_configuration_versions(project_id)` | `projects(project_id)` | Exactly one |
| `detection_configuration_versions(project_id,openapi_version_no)` | `openapi_specification_versions(project_id,version_no)` | Zero or one |
| `detection_configuration_versions(project_id,authorization_version_no)` | `authorization_model_versions(project_id,version_no)` | Exactly one |
| `detection_runs(project_id)` | `projects(project_id)` | Exactly one |
| `detection_runs(project_id,configuration_version_no)` | `detection_configuration_versions(project_id,version_no)` | Zero or one |
| `scenario_executions(project_id,run_id)` | `detection_runs(project_id,run_id)` | Exactly one |
| `findings(project_id,run_id,execution_id)` | `scenario_executions(project_id,run_id,execution_id)` | Exactly one |
| `run_lifecycles(project_id,run_id)` | `detection_runs(project_id,run_id)` | Exactly one |
| `detection_reports(project_id,run_id)` | `detection_runs(project_id,run_id)` | Exactly one |
| `report_assessments(project_id,run_id,report_id)` | `detection_reports(project_id,run_id,report_id)` | Exactly one |
| `report_assessments(project_id,run_id,execution_id)` | `scenario_executions(project_id,run_id,execution_id)` | Zero or one |
| `report_assessments(project_id,run_id,execution_id,finding_id)` | `findings(project_id,run_id,execution_id,finding_id)` | Zero or one |
| `report_assessments(project_id,run_id,lifecycle_id)` | `run_lifecycles(project_id,run_id,lifecycle_id)` | Zero or one |
| `replay_artifacts(project_id)` | `projects(project_id)` | Exactly one |
| `report_replay_results(project_id,run_id,report_id)` | `detection_reports(project_id,run_id,report_id)` | Exactly one |
| `report_replay_results(project_id,artifact_id)` | `replay_artifacts(project_id,artifact_id)` | Zero or one |
| `report_replay_results(project_id,run_id,report_id,original_entry_kind,original_entry_no)` | `report_assessments(project_id,run_id,report_id,entry_kind,entry_no)` | Zero or one |

Managed runs require a configuration. Historical and analysis runs can lack one. A linked finding requires its execution reference. Replay original-entry columns are both present or both absent. A valid replay comparison requires an artifact.

Each report has one run scope. An analysis report may contain mixed evidence but links only occurrences verified within that scope. Identifiers without a proven relationship remain references in the redacted payload. Lifecycle resources and parent-child relationships are ordered data inside the lifecycle document. Ingestion validates their references and acyclicity.
