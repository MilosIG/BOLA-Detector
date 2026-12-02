using System.Collections.Immutable;

namespace BolaDetector.Application;

public sealed class RunReplayWorkflow(ValidateRecordedEvidenceArtifact validator,
    PersistRecordedEvidenceArtifact persistence, CompareReplayResults comparison,
    ValidateReplayWorkflowConsistency consistency)
{
    public Task<ReplayWorkflowResult> ExecuteAsync(ReplayWorkflowInput input, CancellationToken cancellationToken = default) =>
        ExecuteBatchAsync([input], cancellationToken);

    public async Task<ReplayWorkflowResult> ExecuteBatchAsync(IEnumerable<ReplayWorkflowInput> inputs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        cancellationToken.ThrowIfCancellationRequested();
        var submitted = inputs.ToImmutableArray();
        var processed = ImmutableArray.CreateBuilder<ProcessedEntry>();
        foreach (var input in submitted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed.Add(await ProcessAsync(input, cancellationToken));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var batch = comparison.CompareBatch(processed.Select(entry => entry.ComparisonInput));
        var entries = processed.Select((entry, index) =>
        {
            var compared = batch.Entries[index];
            var diagnostics = consistency.ValidateEntry(entry.Initial, entry.Final, entry.ComparisonInput, compared);
            entry.Set(ReplayWorkflowStage.Comparison, entry.Final is null ? ReplayStageStatus.NotExecuted : ReplayStageStatus.Completed);
            entry.Set(ReplayWorkflowStage.Consistency, diagnostics.IsEmpty ? ReplayStageStatus.Completed : ReplayStageStatus.Failed, diagnostics);
            return new ReplayWorkflowEntryResult(entry.Mode, [.. entry.Stages], compared);
        }).ToImmutableArray();

        var aggregateDiagnostics = consistency.ValidateReport(batch);
        var diagnostics = entries.SelectMany(entry => entry.Stages[(int)ReplayWorkflowStage.Consistency].Diagnostics)
            .Concat(aggregateDiagnostics).ToImmutableArray();
        var repeated = entries.Select((entry, index) => (entry.Comparison.Artifact?.Id, Index: index))
            .Where(item => item.Id is not null)
            .GroupBy(item => item.Id!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => new ReplayRepeatedIdentity(group.Key, [.. group.Select(item => item.Index)]))
            .ToImmutableArray();
        var outcome = !diagnostics.IsEmpty ? ReplayWorkflowOutcome.Inconsistent :
            batch.Summary.InvalidInputCount + batch.Summary.UnavailableCount > 0 ? ReplayWorkflowOutcome.Incomplete :
            ReplayWorkflowOutcome.Completed;
        return new(outcome, entries, batch, repeated, diagnostics);
    }

    private async Task<ProcessedEntry> ProcessAsync(ReplayWorkflowInput input, CancellationToken token)
    {
        var (mode, path) = input switch
        {
            ReplayWorkflowInput.InMemory memory => (ReplayWorkflowMode.InMemory, memory.RoundTripPath),
            ReplayWorkflowInput.PreparedEvidence prepared => (ReplayWorkflowMode.PreparedEvidence, prepared.RoundTripPath),
            ReplayWorkflowInput.Persisted persisted => (ReplayWorkflowMode.Persisted, persisted.Path),
            _ => throw new ArgumentException("A supported replay input is required.", nameof(input))
        };

        var entry = new ProcessedEntry(mode);
        if (mode != ReplayWorkflowMode.PreparedEvidence)
            entry.Set(ReplayWorkflowStage.Construction, ReplayStageStatus.NotApplicable);
        if (mode == ReplayWorkflowMode.Persisted || path is null)
        {
            entry.Set(ReplayWorkflowStage.Persistence, ReplayStageStatus.NotApplicable);
            entry.Set(ReplayWorkflowStage.RoundTripValidation, ReplayStageStatus.NotApplicable);
        }
        if (mode != ReplayWorkflowMode.Persisted && path is null)
            entry.Set(ReplayWorkflowStage.Loading, ReplayStageStatus.NotApplicable);

        RecordedEvidenceArtifactResult validation;
        switch (input)
        {
            case ReplayWorkflowInput.PreparedEvidence prepared:
                validation = BuildRecordedEvidenceArtifact.Construct(prepared.Assessment, prepared.Lifecycle, prepared.Version);
                entry.Record(ReplayWorkflowStage.Construction, validation.Succeeded, validation.Diagnostics);
                if (validation.Succeeded)
                {
                    validation = validator.Execute(validation.Artifact!);
                    entry.Record(ReplayWorkflowStage.Validation, validation.Succeeded, validation.Diagnostics);
                }
                break;
            case ReplayWorkflowInput.InMemory memory:
                validation = validator.Execute(memory.Artifact);
                entry.Record(ReplayWorkflowStage.Validation, validation.Succeeded, validation.Diagnostics);
                break;
            default:
                validation = await LoadAsync(path!, ReplayWorkflowStage.Validation);
                break;
        }

        if (!validation.Succeeded)
            return entry.Reject(validation.Diagnostics);

        entry.Initial = validation.Artifact;
        if (mode != ReplayWorkflowMode.Persisted && path is not null)
        {
            var saved = await persistence.SaveValidatedAsync(validation.Artifact!, path, token);
            entry.Record(ReplayWorkflowStage.Persistence, saved.Succeeded, saved.Diagnostics);
            if (!saved.Succeeded)
                return entry.Reject(saved.Diagnostics);

            validation = await LoadAsync(path, ReplayWorkflowStage.RoundTripValidation);
            if (!validation.Succeeded)
                return entry.Reject(validation.Diagnostics);
        }

        entry.Final = validation.Artifact;
        entry.ComparisonInput = ReanalyzeRecordedEvidence.AnalyzeValidated(validation, token);
        entry.Record(ReplayWorkflowStage.Reanalysis, entry.ComparisonInput.Outcome != ReanalysisOutcome.InvalidInput,
            entry.ComparisonInput.Diagnostics);
        return entry;

        async Task<RecordedEvidenceArtifactResult> LoadAsync(string location, ReplayWorkflowStage validationStage)
        {
            var (loaded, validated) = await persistence.LoadWithValidationAsync(location, token);
            entry.Record(ReplayWorkflowStage.Loading, loaded.Succeeded, loaded.Diagnostics);
            if (loaded.Succeeded)
                entry.Record(validationStage, validated.Succeeded, validated.Diagnostics);
            return validated;
        }
    }

    private sealed class ProcessedEntry(ReplayWorkflowMode mode)
    {
        public ReplayWorkflowMode Mode { get; } = mode;
        public RecordedEvidenceArtifact? Initial { get; set; }
        public RecordedEvidenceArtifact? Final { get; set; }
        public RecordedEvidenceReanalysis ComparisonInput { get; set; } = null!;
        public ReplayWorkflowStageResult[] Stages { get; } =
            [.. Enum.GetValues<ReplayWorkflowStage>().Select(stage => new ReplayWorkflowStageResult(stage, ReplayStageStatus.NotExecuted, []))];

        public void Set(ReplayWorkflowStage stage, ReplayStageStatus status, ImmutableArray<ArtifactDiagnostic> diagnostics = default) =>
            Stages[(int)stage] = new(stage, status, diagnostics.IsDefault ? [] : diagnostics);

        public void Record(ReplayWorkflowStage stage, bool succeeded, ImmutableArray<ArtifactDiagnostic> diagnostics) =>
            Set(stage, succeeded ? ReplayStageStatus.Completed : ReplayStageStatus.Failed, diagnostics);

        public ProcessedEntry Reject(ImmutableArray<ArtifactDiagnostic> diagnostics)
        {
            // Supply an invalid-input row for the submitted-entry denominator.
            ComparisonInput = new(ReanalysisOutcome.InvalidInput, null, null, [], diagnostics);
            return this;
        }
    }
}
