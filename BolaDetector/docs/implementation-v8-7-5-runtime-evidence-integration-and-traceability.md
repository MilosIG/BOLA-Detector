# Phase 8.7.5 — Runtime evidence integration and traceability

The controlled authorization CLI accepts an optional capture path after the existing three inputs. This mode validates the same OpenAPI workflow and fixture configuration. It compares a supplied pair using the existing oracle, semantic Read verifier and finding classifier. No target API process or synthetic credentials are needed.

```powershell
dotnet run --project src/BolaDetector.Demo -c Release --no-build -- --controlled-authorization-verification-demo configs/openapi-lifecycle-read.yaml configs/multi-identity-read-mapping.json configs/executable-sequence-lifecycle.json path/to/capture.json
```

The capture is transient JSON with `caseId` from the verification plan, `logicalResource`, `source` set to `ControlledIntegrationTest` or `Synthetic`, and two `observations` listed as baseline and test. Each item contains `method`, `operationKey`, `owner`, `organizationId`, `actorOrganizationId`, and `observation`. The nested observation gives `executionId`, `actor`, `resourceId` and `response`. The response contains `path`, `body`, and `observation` with `statusCode`, `bodyBytes` and `error`. Optional outer `order` and `timestamp` fields are preserved when present. The capture producer supplies request identity, ownership and source metadata. The verifier checks consistency with the model and can only attest to the supplied evidence.

The CLI rejects missing or duplicate pairs and checks method, operation, ownership, actor organization, execution ID, resource ID and path before evaluating semantic evidence. The report exposes metadata and typed comparisons without printing captured body text. Logical cases remain separate from observed results. Cleanup is unavailable in the supplied evidence. Runtime-ID freshness and cleanup behavior are unchanged for the existing three-argument CLI.

The capture is an input to verification and does not change the version 1 replay format. Live cross-account sequence dispatch, finding reproduction and minimization remain separate requirements.
