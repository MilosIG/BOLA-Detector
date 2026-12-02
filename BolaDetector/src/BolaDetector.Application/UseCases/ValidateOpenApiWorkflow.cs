using System.Collections.Immutable;

namespace BolaDetector.Application;

public sealed class ValidateOpenApiWorkflow(IOpenApiInspector inspector, DiscoverOpenApi discover,
    IOpenApiMappingLoader loader, MapOpenApiAuthorization mapper, AnalyzeOpenApiCoverage analyzer,
    PlanOpenApiVerification planner, ValidateOpenApiStageConsistency validator)
{
    public async Task<OpenApiWorkflowResult> ExecuteAsync(string specificationPath, string mappingPath,
        CancellationToken cancellationToken = default) =>
        (await ExecuteWithContextAsync(specificationPath, mappingPath, cancellationToken)).Report;

    internal async Task<(OpenApiWorkflowResult Report, OpenApiDiscoveryResult? Discovery, ValidatedDetectionConfiguration? Model)>
        ExecuteWithContextAsync(string specificationPath, string mappingPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stages = new List<OpenApiWorkflowStageResult>();
        var diagnostics = new List<OpenApiInspectionDiagnostic>();
        OpenApiCoverageSpecification? specification = null;
        OpenApiWorkflowDiscovery? discoveryReport = null;
        OpenApiWorkflowMapping? mappingReport = null;
        OpenApiCoverageResult? coverage = null;
        OpenApiVerificationPlan? plan = null;
        OpenApiWorkflowConsistency? consistency = null;

        var inspection = await inspector.InspectFileAsync(specificationPath, cancellationToken);
        Record(OpenApiWorkflowStage.Inspection, inspection.Succeeded, inspection.Succeeded ? "Inspected" : "Failed", inspection.Diagnostics);
        if (!inspection.Succeeded)
            return (Finish(OpenApiWorkflowOutcome.Failed), null, null);
        var metadata = inspection.Specification!;
        specification = new(metadata.OpenApiVersion, metadata.Title, metadata.ApiVersion);

        var discovery = discover.Execute(inspection, cancellationToken);
        Record(OpenApiWorkflowStage.Discovery, discovery.Succeeded, discovery.Outcome.ToString(), discovery.Diagnostics);
        discoveryReport = new(discovery.Outcome, [.. discovery.Operations.Select(item => item.Key)], discovery.Resources, discovery.Relationships);
        if (!discovery.Succeeded)
            return (Finish(OpenApiWorkflowOutcome.Failed), null, null);

        var (mapping, model) = await MapFileAsync(discovery, mappingPath, cancellationToken);
        Record(OpenApiWorkflowStage.Mapping, mapping.Succeeded, mapping.Outcome.ToString(), mapping.Diagnostics);
        var resourceTypes = mapping.Resources.ToDictionary(item => item.ResourceKey, item => item.ResourceType, StringComparer.Ordinal);
        mappingReport = new(mapping.MappingVersion, mapping.Outcome, mapping.Resources, mapping.Relationships,
            [.. mapping.Operations.Select(item => new OpenApiWorkflowOperationMapping(item.Mapping.OperationKey, item.Mapping.Meaning,
                item.Mapping.TargetResourceKey, item.Mapping.TargetResourceKey is { } key ? resourceTypes.GetValueOrDefault(key) : null,
                item.Mapping.AuthorizationResourceKey, item.Rule, item.Mapping.ExclusionReason))], mapping.UnresolvedOperations);
        if (!mapping.Succeeded)
            return (Finish(OpenApiWorkflowOutcome.Failed), null, null);

        coverage = analyzer.EvaluateValidatedMapping(mapping, model!, cancellationToken);
        Record(OpenApiWorkflowStage.Coverage, coverage.Succeeded, coverage.Outcome.ToString(), coverage.Diagnostics);
        if (!coverage.Succeeded)
            return (Finish(OpenApiWorkflowOutcome.Failed), null, null);

        plan = planner.Execute(coverage, cancellationToken);
        Record(OpenApiWorkflowStage.Planning, plan.Succeeded, plan.Outcome.ToString(), plan.Diagnostics);
        if (!plan.Succeeded)
            return (Finish(OpenApiWorkflowOutcome.Failed), null, null);

        consistency = validator.Execute(metadata, discovery, mapping, coverage, plan, cancellationToken);
        Record(OpenApiWorkflowStage.Consistency, consistency.Succeeded, consistency.Succeeded ? "Consistent" : "Inconsistent", consistency.Diagnostics);
        if (!consistency.Succeeded)
            return (Finish(OpenApiWorkflowOutcome.Failed), null, null);

        var incomplete = plan.Outcome == OpenApiVerificationPlanOutcome.NoEligibleOperations || !plan.OperationGaps.IsEmpty;
        return (Finish(incomplete ? OpenApiWorkflowOutcome.Incomplete : OpenApiWorkflowOutcome.Validated), discovery, model);

        void Record(OpenApiWorkflowStage stage, bool succeeded, string outcome, ImmutableArray<OpenApiInspectionDiagnostic> stageDiagnostics)
        {
            stages.Add(new(stage, succeeded ? OpenApiStageStatus.Completed : OpenApiStageStatus.Failed, outcome));
            if (!stageDiagnostics.IsDefault)
                diagnostics.AddRange(stageDiagnostics);
        }

        OpenApiWorkflowResult Finish(OpenApiWorkflowOutcome outcome)
        {
            foreach (var stage in Enum.GetValues<OpenApiWorkflowStage>().Skip(stages.Count))
                stages.Add(new(stage, OpenApiStageStatus.NotExecuted, null));
            return new(specification, outcome, [.. stages], discoveryReport, mappingReport,
                coverage is null ? null : coverage with { Diagnostics = [] },
                outcome == OpenApiWorkflowOutcome.Failed ? null : plan! with { Diagnostics = [] },
                consistency, [.. diagnostics.Distinct()]);
        }
    }

    public async Task<OpenApiMappingResult> ExecuteMappingAsync(OpenApiDiscoveryResult discovery, string path,
        CancellationToken cancellationToken = default)
    {
        var (mapping, _) = await MapFileAsync(discovery, path, cancellationToken);
        return mapping;
    }

    public async Task<OpenApiCoverageResult> ExecuteCoverageAsync(OpenApiDiscoveryResult discovery, string path,
        CancellationToken cancellationToken = default)
    {
        var (mapping, model) = await MapFileAsync(discovery, path, cancellationToken);
        return mapping.Succeeded ? analyzer.EvaluateValidatedMapping(mapping, model!, cancellationToken)
            : OpenApiCoverageResult.FromMappingFailure(mapping);
    }

    private async Task<(OpenApiMappingResult Mapping, ValidatedDetectionConfiguration? Model)> MapFileAsync(
        OpenApiDiscoveryResult discovery, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!discovery.Succeeded)
            return (mapper.Execute(discovery, null, null, cancellationToken), null);

        try
        {
            var (configuration, model) = await loader.LoadAsync(path, cancellationToken);
            return (mapper.Execute(discovery, configuration, model, cancellationToken), model);
        }
        catch (ConfigurationValidationException exception)
        {
            return (new(null, discovery.Specification, OpenApiMappingOutcome.Failed, [], [], [],
                [.. discovery.Operations.Select(item => item.Key)],
                [.. exception.Errors.Select(item => new OpenApiInspectionDiagnostic(item.Code, OpenApiDiagnosticSeverity.Error, item.Path, item.Message))]), null);
        }
    }
}
