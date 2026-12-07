using BolaDetector.Domain;

namespace BolaDetector.Application;

public record ScenarioResult(string ScenarioName, string TestUser, string ResourceId,
    string Method, string Path, bool ExpectedAllowed, ResponseObservation Response,
    FindingVerdict Verdict, string Explanation, string Evidence)
{
    internal ReadEvidence? PreparedEvidence { get; init; }

    public ReadEvidenceDetails? ReadEvidence => PreparedEvidence?.Details;

    public DetectionExecutionTrace? ExecutionTrace { get; init; }

    public ScenarioResult WithReadEvidence(ReadEvidence evidence) => this with { PreparedEvidence = evidence };
}
