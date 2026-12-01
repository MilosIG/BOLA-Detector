using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class ValidateOpenApiStageConsistency
{
    public OpenApiWorkflowConsistency Execute(OpenApiSpecification inspection, OpenApiDiscoveryResult discovery,
        OpenApiMappingResult mapping, OpenApiCoverageResult coverage, OpenApiVerificationPlan plan,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = ImmutableArray.CreateBuilder<OpenApiInspectionDiagnostic>();
        var contracts = ImmutableArray.CreateBuilder<OpenApiOperationParameterContract>();
        var identity = new OpenApiCoverageSpecification(inspection.OpenApiVersion, inspection.Title, inspection.ApiVersion);
        if (identity != OpenApiCoverageResult.Identify(discovery.Specification) ||
            identity != OpenApiCoverageResult.Identify(mapping.Specification) ||
            identity != coverage.Specification || identity != plan.Specification)
            Error("OW_SPECIFICATION", "$", "The stages must identify the same specification.");

        var inspected = inspection.Paths.SelectMany(path => path.Operations.Select(operation =>
            (Key: operation.Method + " " + path.Template, Metadata: operation))).ToLookup(item => item.Key, StringComparer.Ordinal);
        if (!Same(inspected.SelectMany(group => group.Select(item => item.Key)), discovery.Operations.Select(item => item.Key)) ||
            !Same(discovery.Operations.Select(item => item.Key), mapping.Operations.Select(item => item.Mapping.OperationKey)))
            Error("OW_OPERATION_KEYS", "operations", "Inspection, discovery and mapping must describe the same operation keys.");

        var discovered = discovery.Operations.ToLookup(item => item.Key, StringComparer.Ordinal);
        var eligible = mapping.Operations.Where(item => item.EligibleForScenarioGeneration).ToArray();
        if (!Same(eligible.Select(item => (item.Mapping.OperationKey, item.Rule)),
            coverage.Operations.Select(item => (item.OperationKey, Rule: (AccessRule?)item.Rule))))
            Error("OW_RULES", "operations", "Coverage must use the mapped eligible operations and their resolved rules.");

        var exclusions = mapping.Operations.Where(item => item.Excluded)
            .Select(item => new OpenApiCoverageExclusion(item.Mapping.OperationKey, item.Mapping.ExclusionReason!)).ToArray();
        if (!Same(exclusions, coverage.ExcludedOperations) || !Same(exclusions, plan.ExcludedOperations))
            Error("OW_EXCLUSIONS", "operations", "Coverage and planning must preserve explicit exclusions and reasons.");

        var gaps = coverage.Operations.Where(item => !item.MissingContexts.IsEmpty)
            .SelectMany(item => item.MissingContexts.Select(context => (item.OperationKey, context)));
        if (!Same(coverage.MissingContexts, plan.MissingContexts) || !Same(coverage.RepresentedContexts, plan.RepresentedContexts) ||
            !Same(gaps, plan.OperationGaps.SelectMany(item => item.MissingContexts.Select(context => (item.OperationKey, context)))))
            Error("OW_CONTEXTS", "operations", "The plan must preserve global and per-operation authorization contexts.");

        var expected = coverage.Operations.SelectMany(item => item.Counts.Select(count =>
            (item.OperationKey, item.Rule, count.Context, count.ExpectedAllowed, Count: count.LogicalCaseCount)));
        var actual = plan.Cases.Select(item => (item.OperationKey, item.Rule, item.Context, item.ExpectedAllowed,
            Count: item.RepresentedPolicyCaseCount));
        if (!Same(expected, actual))
            Error("OW_CASES", "cases", "Each plan case must match an eligible coverage row, rule, expected decision and represented count.");
        if (plan.Cases.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != plan.Cases.Length)
            Error("OW_CASE_IDS", "cases", "Logical verification case identifiers must be unique.");

        var noEligible = eligible.Length == 0;
        if (!discovery.Succeeded || !mapping.Succeeded || coverage.MappingOutcome != mapping.Outcome ||
            coverage.Outcome != (noEligible ? OpenApiCoverageOutcome.NoEligibleOperations : OpenApiCoverageOutcome.Analyzed) ||
            plan.MappingOutcome != mapping.Outcome || plan.CoverageOutcome != coverage.Outcome ||
            plan.Outcome != (noEligible ? OpenApiVerificationPlanOutcome.NoEligibleOperations : OpenApiVerificationPlanOutcome.Planned) ||
            plan.EligibleOperationCount != eligible.Length)
            Error("OW_OUTCOMES", "$", "Stage outcomes must agree with the eligible operations and successful prerequisites.");

        foreach (var operation in mapping.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = operation.Mapping.OperationKey;
            var source = discovered[key].Take(2).ToArray();
            var metadata = inspected[key].Take(2).ToArray();
            var parameters = operation.Discovery.Metadata.Parameters;
            var consistent = source.Length == 1 && metadata.Length == 1 && operation.Discovery.Key == key &&
                source[0].Path == operation.Discovery.Path && Same(metadata[0].Metadata.Parameters, source[0].Metadata.Parameters) &&
                Same(source[0].Metadata.Parameters, parameters);
            foreach (var binding in operation.Mapping.Identifiers)
            {
                consistent = consistent && source[0].IdentifierCandidates.Any(candidate => candidate.Role == binding.Role &&
                    candidate.ResourceKey == binding.ResourceKey && candidate.Parameter.Name == binding.ParameterName &&
                    candidate.Parameter.Location == binding.Location && parameters.Contains(candidate.Parameter));
            }

            if (!consistent)
                Error("OW_PARAMETER_CONTRACT", key, "Mapped identifiers and effective parameters must agree with inspection and discovery.");

            var projected = parameters.Select(parameter =>
            {
                var identifier = operation.Mapping.Identifiers.FirstOrDefault(item =>
                    item.ParameterName == parameter.Name && item.Location == parameter.Location);
                var support = identifier is not null ? OpenApiParameterSupport.ConfirmedIdentifier
                    : parameter.Required ? OpenApiParameterSupport.RequiredOutsideModel : OpenApiParameterSupport.OptionalOutsideModel;
                return new OpenApiParameterContract(parameter.Name, parameter.Location, parameter.Required, parameter.Origin,
                    parameter.Schema, parameter.Reference, identifier, support);
            }).ToImmutableArray();
            contracts.Add(new(key, operation.Discovery.Metadata.RequestBody?.Required == true, consistent, projected));
        }

        return new(contracts.ToImmutable(), diagnostics.ToImmutable());

        void Error(string code, string location, string message) =>
            diagnostics.Add(new(code, OpenApiDiagnosticSeverity.Error, location, message));
    }

    private static bool Same<T>(IEnumerable<T> left, IEnumerable<T> right) where T : notnull
    {
        var counts = left.GroupBy(item => item).ToDictionary(group => group.Key, group => group.Count());
        foreach (var item in right)
        {
            if (!counts.TryGetValue(item, out var count))
                return false;
            if (count == 1)
                counts.Remove(item);
            else
                counts[item] = count - 1;
        }
        return counts.Count == 0;
    }
}
