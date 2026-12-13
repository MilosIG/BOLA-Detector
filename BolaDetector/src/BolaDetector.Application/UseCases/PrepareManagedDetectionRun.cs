using BolaDetector.Domain;

namespace BolaDetector.Application;

public enum PreparationStatus { Planned, Missing, NotSubmitted, DependencyMissing, Invalid, Unavailable }
public enum ManagedExecutionStatus { NotClaimed, ClaimRejected, CompletionDeferred, ClaimUncertain }
public sealed record OfflineRunPlan(uint ConfigurationVersion, uint AuthorizationModelVersion,
    uint? OpenApiSpecificationVersion, int CaseCount);
public sealed record ManagedPreparation(PreparationStatus Status, OfflineRunPlan? Plan = null,
    ManagedExecutionStatus Execution = ManagedExecutionStatus.NotClaimed, RunLifecycleOutcome? Claim = null);

public sealed class PrepareManagedDetectionRun(ReadDetectionRuns runs, IDetectionConfigurationStore configurations,
    ManageDetectionConfigurations validation, IScenarioGenerator generator, ManageDetectionRunLifecycle lifecycle)
{
    internal ManageDetectionRunLifecycle Lifecycle { get; } = lifecycle;

    public async Task<ManagedPreparation> PlanAsync(string owner, Guid project, Guid run, CancellationToken token)
    {
        ProjectScope.Validate(owner, project, token);
        if (run == Guid.Empty)
            throw new ArgumentException("A run identifier is required.", nameof(run));

        try
        {
            var row = await runs.DetailsAsync(owner, project, run, token);
            if (row is null || row.ProjectId != project || row.RunId != run || row.Kind != "managed")
                return new(PreparationStatus.Missing);
            if (row.Status != "submitted")
                return new(PreparationStatus.NotSubmitted);
            if (row.ConfigurationVersion == 0)
                return new(PreparationStatus.Invalid);

            var stored = await configurations.ReadAsync(owner, project, row.ConfigurationVersion, token);
            if (stored is null)
                return new(PreparationStatus.DependencyMissing);
            var version = stored.Version;
            if (version.ProjectId != project || version.Version != row.ConfigurationVersion ||
                version.AuthorizationModelVersion != row.AuthorizationModelVersion ||
                version.OpenApiSpecificationVersion != row.OpenApiSpecificationVersion)
                return new(PreparationStatus.Invalid);

            var input = new ConfigurationInput(version.SchemaVersion, version.AuthorizationModelVersion,
                version.OpenApiSpecificationVersion, stored.Json);
            var verified = await validation.ValidateAsync(owner, project, input, token);
            if (verified.Model is null)
                return new(verified.Result.Status == ConfigurationWriteStatus.DependencyMissing
                    ? PreparationStatus.DependencyMissing : PreparationStatus.Invalid);

            token.ThrowIfCancellationRequested();
            // The synchronous generator materializes every actor/resource/operation combination.
            if (verified.MappingCases is null && ExceedsPlanningLimit(verified.Model))
                return new(PreparationStatus.Invalid);
            int count;
            try
            {
                count = verified.MappingCases ?? generator.Generate(verified.Model).Count;
            }
            catch (ArgumentException)
            {
                return new(PreparationStatus.Invalid);
            }
            token.ThrowIfCancellationRequested();
            return new(PreparationStatus.Planned, new(version.Version, version.AuthorizationModelVersion,
                version.OpenApiSpecificationVersion, count));
        }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            return new(PreparationStatus.Unavailable);
        }
    }

    private static bool ExceedsPlanningLimit(ValidatedDetectionConfiguration model)
    {
        var resources = model.Resources.GroupBy(item => item.ResourceType)
            .ToDictionary(group => group.Key, group => group.Count());
        return model.Operations.Sum(operation =>
            (long)resources.GetValueOrDefault(operation.ResourceType) * model.Identities.Count) > 1_000_000;
    }

    // Trusted orchestration only. A plan is never a reusable claim ticket.
    public Task<ManagedPreparation> PrepareAndClaimAsync(string owner, Guid project, Guid run, CancellationToken token) =>
        PrepareAndClaimAsync(owner, project, run, static () => true, token);

    internal async Task<ManagedPreparation> PrepareAndClaimAsync(string owner, Guid project, Guid run,
        Func<bool> ready, CancellationToken token)
    {
        var prepared = await PlanAsync(owner, project, run, token);
        if (prepared.Plan is null || !ready())
            return prepared;

        try
        {
            var claim = await Lifecycle.ClaimAsync(project, run, token);
            var execution = claim.Outcome != RunLifecycleOutcome.Transitioned
                ? ManagedExecutionStatus.ClaimRejected
                : claim.State is { Kind: "managed", Status: "running" } &&
                  claim.ConfigurationVersion == prepared.Plan.ConfigurationVersion
                    ? ManagedExecutionStatus.CompletionDeferred
                    : ManagedExecutionStatus.ClaimUncertain;
            return prepared with { Execution = execution, Claim = claim.Outcome };
        }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            return prepared with { Execution = ManagedExecutionStatus.ClaimUncertain };
        }
    }
}
