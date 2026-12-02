using System.Collections.Immutable;
using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum OpenApiOwnerReadOutcome { Rejected, ObservationFailed, EvidenceIncomplete, Verified }

public sealed record OpenApiOwnerReadTrace(string OperationId, string Method, string DeclaredPath, string RuntimePathTemplate,
    LogicalReadVerificationCase PolicyCase, OpenApiIdentifierBinding Identifier, string ResourceId, string Owner);

public sealed record OpenApiOwnerReadResult(OpenApiOwnerReadOutcome Outcome, OpenApiWorkflowResult Workflow,
    OpenApiOwnerReadTrace? Trace, ResponseObservation? Observation, bool? BaselineVerified, FindingVerdict? Verdict,
    ImmutableArray<OpenApiInspectionDiagnostic> Diagnostics)
{
    public bool HttpSucceeded => Observation is { Error: null, StatusCode: >= 200 and < 300 };
    public ReadEvidenceDetails? ReadEvidence { get; init; }
    public bool? ResourceIdentityVerified => ReadEvidence?.Actual.ResourceIdentityVerified;
    public bool? ProtectedEvidenceAvailable => ReadEvidence?.Actual.ProtectedFields switch
    {
        ReadEvidenceCompleteness.Complete or ReadEvidenceCompleteness.Partial => true,
        ReadEvidenceCompleteness.Absent => false,
        _ => null
    };
    public string Scope => "One authorized owner-baseline Read against the controlled local fixture.";
    public string Limitation => "Field availability and comparisons describe the configured projection. This observation covers only the selected owner case.";
}
