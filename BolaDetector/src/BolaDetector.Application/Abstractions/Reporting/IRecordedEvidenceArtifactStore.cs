using System.Collections.Immutable;

namespace BolaDetector.Application;

public sealed record ArtifactSaveResult(ImmutableArray<ArtifactDiagnostic> Diagnostics)
{
    public bool Succeeded => Diagnostics.IsEmpty;
}

public interface IRecordedEvidenceArtifactStore
{
    Task<ArtifactSaveResult> SaveAsync(RecordedEvidenceArtifact artifact, string path, CancellationToken cancellationToken);
    Task<RecordedEvidenceArtifactResult> LoadAsync(string path, CancellationToken cancellationToken);
}
