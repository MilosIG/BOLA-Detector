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
    public bool? ResourceIdentityVerified => BaselineVerified == true ? true : null;
    public bool? ProtectedEvidenceAvailable => BaselineVerified == true ? true : null;
    public string Scope => "One authorized owner-baseline Read against the controlled local fixture.";
    public string Limitation => "The verifier establishes resource identity and protected evidence together. " +
        "An incomplete baseline leaves their individual outcomes unknown. This observation covers only the selected owner case.";
}
