namespace BolaDetector.Application;

public sealed class PersistRecordedEvidenceArtifact(IRecordedEvidenceArtifactStore store, ValidateRecordedEvidenceArtifact validator)
{
    public Task<ArtifactSaveResult> SaveAsync(RecordedEvidenceArtifact artifact, string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validation = validator.Execute(artifact);
        return validation.Artifact is { } validated
            ? SaveValidatedAsync(validated, path, cancellationToken)
            : Task.FromResult(new ArtifactSaveResult(validation.Diagnostics));
    }

    internal Task<ArtifactSaveResult> SaveValidatedAsync(RecordedEvidenceArtifact artifact, string path, CancellationToken cancellationToken) =>
        store.SaveAsync(artifact, path, cancellationToken);

    public async Task<RecordedEvidenceArtifactResult> LoadAsync(string path, CancellationToken cancellationToken = default) =>
        (await LoadWithValidationAsync(path, cancellationToken)).Validated;

    internal async Task<(RecordedEvidenceArtifactResult Loaded, RecordedEvidenceArtifactResult Validated)> LoadWithValidationAsync(
        string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = await store.LoadAsync(path, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return (result, result.Succeeded ? validator.Execute(result.Artifact!) : result);
    }
}
