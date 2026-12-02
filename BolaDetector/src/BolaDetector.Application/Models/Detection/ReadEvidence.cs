using System.Collections.Immutable;

namespace BolaDetector.Application;

public enum ReadEvidenceCompleteness { Unavailable, Absent, Partial, Complete }
public enum ReadFieldPresence { Unavailable, Missing, Null, EmptyString, Present }
public enum ReadFieldComparison { Unavailable, Equal, Different }
public enum ReadEvidenceIssue { None, ObservationUnavailable, InvalidJson, NonObject }

public sealed record ReadResponseEvidence(bool? ResourceIdentityVerified, ReadEvidenceCompleteness ProtectedFields,
    ReadEvidenceIssue Issue);

public sealed record ReadProtectedFieldEvidence(string Name, ReadFieldPresence Baseline, ReadFieldPresence Actual,
    ReadFieldComparison Comparison);

public sealed record ReadEvidenceDetails(ReadResponseEvidence Baseline, ReadResponseEvidence Actual,
    ImmutableArray<ReadProtectedFieldEvidence> Fields, ReadEvidenceCompleteness ComparisonCompleteness);

public record ReadEvidence(bool BaselineVerified, bool ProtectedDataMatched, string? Fingerprint)
{
    public ReadEvidenceDetails? Details { get; init; }
}
