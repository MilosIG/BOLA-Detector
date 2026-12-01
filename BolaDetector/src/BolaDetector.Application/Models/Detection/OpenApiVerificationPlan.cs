using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum OpenApiVerificationPlanOutcome { Failed, NoEligibleOperations, Planned }
public enum ReadVerificationObjective { VerifyLegitimateRead, VerifyProtectedInformationIsNotDisclosed }
public enum ReadEvidenceRequirement
{
    ValidOwnerBaseline,
    ReliableResourceIdentity,
    ProtectedInformationAssessment,
    ResponseInterpretation,
    EvidenceCompletenessAndLimitations
}

public sealed record LogicalReadVerificationCase(string Id, string OperationKey, AccessRule Rule,
    AuthorizationContext Context, bool ExpectedAllowed, long RepresentedPolicyCaseCount,
    ReadVerificationObjective Objective, ImmutableArray<ReadEvidenceRequirement> EvidenceRequirements)
{
    public string ResourceType => Rule.ResourceType;
    public string Action => Rule.Action;
}

public sealed record OpenApiVerificationGap(string OperationKey, ImmutableArray<AuthorizationContext> MissingContexts);

public sealed record OpenApiVerificationPlan(OpenApiCoverageSpecification? Specification, OpenApiMappingOutcome MappingOutcome,
    OpenApiCoverageOutcome CoverageOutcome, OpenApiVerificationPlanOutcome Outcome,
    ImmutableArray<LogicalReadVerificationCase> Cases, int EligibleOperationCount,
    ImmutableArray<OpenApiCoverageExclusion> ExcludedOperations, ImmutableArray<OpenApiVerificationGap> OperationGaps,
    ImmutableArray<AuthorizationContext> RepresentedContexts, ImmutableArray<AuthorizationContext> MissingContexts,
    ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics)
{
    public bool Succeeded => Outcome != OpenApiVerificationPlanOutcome.Failed;
    public int ExcludedOperationCount => ExcludedOperations.Length;
    public int LogicalVerificationCaseCount => Cases.Length;
    public long RepresentedPolicyCaseCount => ExpectedAllowedRepresentedCaseCount + ExpectedDeniedRepresentedCaseCount;
    public long ExpectedAllowedRepresentedCaseCount => Cases.Where(item => item.ExpectedAllowed).Sum(item => item.RepresentedPolicyCaseCount);
    public long ExpectedDeniedRepresentedCaseCount => Cases.Where(item => !item.ExpectedAllowed).Sum(item => item.RepresentedPolicyCaseCount);
}
