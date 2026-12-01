namespace BolaDetector.Application;

public sealed class PersistRecordedEvidenceArtifact(IRecordedEvidenceArtifactStore store, ValidateRecordedEvidenceArtifact validator)
{
    public Task<ArtifactSaveResult> SaveAsync(RecordedEvidenceArtifact artifact, string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validation = validator.Execute(artifact);
        return validation.Artifact is { } validated
            ? store.SaveAsync(validated, path, cancellationToken)
            : Task.FromResult(new ArtifactSaveResult(validation.Diagnostics));
    }

    public async Task<RecordedEvidenceArtifactResult> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = await store.LoadAsync(path, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return result.Succeeded ? validator.Execute(result.Artifact!) : result;
    }
}
