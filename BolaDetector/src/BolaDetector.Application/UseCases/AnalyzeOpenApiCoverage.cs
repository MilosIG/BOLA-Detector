using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public sealed class AnalyzeOpenApiCoverage(MapOpenApiAuthorization mapper, IAuthorizationOracle oracle)
{
    public OpenApiCoverageResult Execute(OpenApiDiscoveryResult? discovery, OpenApiMappingConfiguration? configuration,
        ValidatedDetectionConfiguration? model, CancellationToken cancellationToken = default)
    {
        // Validate and evaluate within one call so a mapping cannot be paired with a different snapshot.
        var mapping = mapper.Execute(discovery, configuration, model, cancellationToken);
        if (!mapping.Succeeded)
            return OpenApiCoverageResult.FromMappingFailure(mapping);

        return EvaluateValidatedMapping(mapping, model!, cancellationToken);
    }

    // The caller must have mapped and validated against this same snapshot.
    internal OpenApiCoverageResult EvaluateValidatedMapping(OpenApiMappingResult mapping,
        ValidatedDetectionConfiguration model, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resources = model.Resources.ToLookup(item => item.ResourceType, StringComparer.Ordinal);
        var operations = ImmutableArray.CreateBuilder<OpenApiOperationCoverage>();
        var exclusions = ImmutableArray.CreateBuilder<OpenApiCoverageExclusion>();
        foreach (var operation in mapping.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (operation.EligibleForScenarioGeneration)
            {
                var rule = operation.Rule!;
                operations.Add(Evaluate(operation.Mapping.OperationKey, rule, resources[rule.ResourceType], model, cancellationToken));
            }
            else
                exclusions.Add(new(operation.Mapping.OperationKey, operation.Mapping.ExclusionReason!));
        }

        return new(OpenApiCoverageResult.Identify(mapping.Specification), mapping.Outcome,
            operations.Count == 0 ? OpenApiCoverageOutcome.NoEligibleOperations : OpenApiCoverageOutcome.Analyzed,
            operations.ToImmutable(), exclusions.ToImmutable(), mapping.Diagnostics);
    }

    private OpenApiOperationCoverage Evaluate(string key, AccessRule rule, IEnumerable<TestResource> resources,
        ValidatedDetectionConfiguration model, CancellationToken cancellationToken)
    {
        var counts = new Dictionary<(AuthorizationContext Context, bool Allowed), long>();
        foreach (var resource in resources)
        {
            foreach (var configuredIdentity in model.Identities)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var identity = configuredIdentity.Identity;
                var context = Classify(identity, resource);
                var group = (context, oracle.IsAllowed(identity, resource, rule));
                counts[group] = counts.GetValueOrDefault(group) + 1;
            }
        }

        return new(key, rule,
            [.. counts.OrderBy(item => item.Key.Context).ThenByDescending(item => item.Key.Allowed)
                .Select(item => new AuthorizationCoverageCount(item.Key.Context, item.Key.Allowed, item.Value))],
            [.. Enum.GetValues<AuthorizationContext>().Except(counts.Keys.Select(item => item.Context))]);
    }

    internal static AuthorizationContext Classify(TestIdentity identity, TestResource resource) =>
        Classify(identity.Id, identity.OrganizationId, resource);

    internal static AuthorizationContext Classify(Guid actorId, Guid organizationId, TestResource resource)
    {
        if (actorId == resource.OwnerId)
            return AuthorizationContext.Owner;
        return organizationId == resource.OrganizationId
            ? AuthorizationContext.SameOrganizationNonOwner
            : AuthorizationContext.CrossOrganization;
    }
}
