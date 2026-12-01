using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum OpenApiCoverageOutcome { Failed, NoEligibleOperations, Analyzed }
public enum AuthorizationContext { Owner, SameOrganizationNonOwner, CrossOrganization }

public sealed record OpenApiCoverageSpecification(string OpenApiVersion, string Title, string ApiVersion);
public sealed record OpenApiCoverageExclusion(string OperationKey, string Reason);
public sealed record AuthorizationCoverageCount(AuthorizationContext Context, bool ExpectedAllowed, long LogicalCaseCount);

public sealed record OpenApiOperationCoverage(string OperationKey, AccessRule Rule,
    ImmutableArray<AuthorizationCoverageCount> Counts, ImmutableArray<AuthorizationContext> MissingContexts)
{
    public string ResourceType => Rule.ResourceType;
    public string Action => Rule.Action;
    public ImmutableArray<AuthorizationContext> RepresentedContexts => [.. Counts.Select(item => item.Context).Distinct()];
}

public sealed record OpenApiCoverageResult(OpenApiCoverageSpecification? Specification, OpenApiMappingOutcome MappingOutcome,
    OpenApiCoverageOutcome Outcome, ImmutableArray<OpenApiOperationCoverage> Operations,
    ImmutableArray<OpenApiCoverageExclusion> ExcludedOperations, ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics)
{
    public bool Succeeded => Outcome != OpenApiCoverageOutcome.Failed;
    public int EligibleOperationCount => Operations.Length;
    public int ExcludedOperationCount => ExcludedOperations.Length;
    public long ExpectedAllowedCaseCount => Operations.SelectMany(item => item.Counts).Where(item => item.ExpectedAllowed).Sum(item => item.LogicalCaseCount);
    public long ExpectedDeniedCaseCount => Operations.SelectMany(item => item.Counts).Where(item => !item.ExpectedAllowed).Sum(item => item.LogicalCaseCount);
    public ImmutableArray<AuthorizationContext> RepresentedContexts =>
        [.. Operations.SelectMany(item => item.RepresentedContexts).Distinct().Order()];
    public ImmutableArray<AuthorizationContext> MissingContexts => Succeeded
        ? [.. Enum.GetValues<AuthorizationContext>().Except(RepresentedContexts)]
        : [];

    public static OpenApiCoverageResult FromMappingFailure(OpenApiMappingResult mapping)
    {
        if (mapping.Succeeded)
            throw new ArgumentException("A non-successful mapping is required.", nameof(mapping));
        return new(Identify(mapping.Specification), mapping.Outcome, OpenApiCoverageOutcome.Failed, [], [], mapping.Diagnostics);
    }

    internal static OpenApiCoverageSpecification? Identify(OpenApiDiscoveryContext? specification) => specification is null
        ? null
        : new(specification.OpenApiVersion, specification.Title, specification.ApiVersion);
}
