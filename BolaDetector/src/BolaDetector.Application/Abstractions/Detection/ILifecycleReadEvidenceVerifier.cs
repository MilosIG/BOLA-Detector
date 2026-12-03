namespace BolaDetector.Application;

public interface ILifecycleReadEvidenceVerifier
{
    ReadEvidence VerifyDocument(ResourceState baseline, ObservedResponse actual, ValidatedDetectionConfiguration configuration);
}
