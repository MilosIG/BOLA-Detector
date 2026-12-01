using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace BolaDetector.Application;

public sealed class PlanOpenApiVerification
{
    private static readonly ImmutableArray<ReadEvidenceRequirement> EvidenceRequirements =
        [.. Enum.GetValues<ReadEvidenceRequirement>()];

    public OpenApiVerificationPlan Execute(OpenApiCoverageResult coverage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        cancellationToken.ThrowIfCancellationRequested();
        if (!coverage.Succeeded)
            return Failure(coverage, coverage.Diagnostics);

        if (coverage.Specification is not { } specification || coverage.MappingOutcome != OpenApiMappingOutcome.Valid)
            return InvalidCoverage(coverage, "Successful coverage must identify a specification and a valid mapping.");

        var cases = ImmutableArray.CreateBuilder<LogicalReadVerificationCase>();
        var gaps = ImmutableArray.CreateBuilder<OpenApiVerificationGap>();
        var operationKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in coverage.Operations.OrderBy(item => item.OperationKey, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!operationKeys.Add(operation.OperationKey))
                return InvalidCoverage(coverage, "An operation has more than one coverage summary.");

            if (!operation.MissingContexts.IsEmpty)
                gaps.Add(new(operation.OperationKey, [.. operation.MissingContexts.Order()]));

            var groups = new HashSet<(AuthorizationContext, bool)>();
            foreach (var count in operation.Counts.OrderBy(item => item.Context).ThenByDescending(item => item.ExpectedAllowed))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!groups.Add((count.Context, count.ExpectedAllowed)))
                    return InvalidCoverage(coverage, "An operation has duplicate coverage for the same context and decision.");

                cases.Add(new(Identify(specification, operation, count), operation.OperationKey, operation.Rule,
                    count.Context, count.ExpectedAllowed, count.LogicalCaseCount,
                    count.ExpectedAllowed ? ReadVerificationObjective.VerifyLegitimateRead
                        : ReadVerificationObjective.VerifyProtectedInformationIsNotDisclosed,
                    EvidenceRequirements));
            }
        }

        return new(specification, coverage.MappingOutcome, coverage.Outcome,
            coverage.Outcome == OpenApiCoverageOutcome.NoEligibleOperations
                ? OpenApiVerificationPlanOutcome.NoEligibleOperations : OpenApiVerificationPlanOutcome.Planned,
            cases.ToImmutable(), coverage.EligibleOperationCount,
            [.. coverage.ExcludedOperations.OrderBy(item => item.OperationKey, StringComparer.Ordinal)],
            gaps.ToImmutable(), coverage.RepresentedContexts, coverage.MissingContexts, coverage.Diagnostics);
    }

    private static OpenApiVerificationPlan InvalidCoverage(OpenApiCoverageResult coverage, string message) =>
        Failure(coverage, [.. coverage.Diagnostics, new("OP_COVERAGE", OpenApiDiagnosticSeverity.Error, "operations", message)]);

    private static OpenApiVerificationPlan Failure(OpenApiCoverageResult coverage, ImmutableArray<OpenApiInspectionDiagnostic> diagnostics) =>
        new(coverage.Specification, coverage.MappingOutcome, coverage.Outcome, OpenApiVerificationPlanOutcome.Failed,
            [], 0, [], [], [], [], diagnostics);

    private static string Identify(OpenApiCoverageSpecification specification, OpenApiOperationCoverage operation, AuthorizationCoverageCount count)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        writer.Write("openapi-read-plan-v1");
        writer.Write(specification.OpenApiVersion);
        writer.Write(specification.Title);
        writer.Write(specification.ApiVersion);
        writer.Write(operation.OperationKey);
        writer.Write(operation.ResourceType);
        writer.Write(operation.Action);
        writer.Write(count.Context.ToString());
        writer.Write(count.ExpectedAllowed);
        writer.Flush();
        return "read-v1-" + Convert.ToHexString(SHA256.HashData(buffer.ToArray())).ToLowerInvariant();
    }
}
