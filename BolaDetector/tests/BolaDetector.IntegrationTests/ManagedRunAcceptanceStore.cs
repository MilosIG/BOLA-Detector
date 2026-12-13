using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BolaDetector.IntegrationTests;

public sealed partial class DetectionConfigurationApiTests
{
    // Serial acceptance workflows share one set of committed rows across two DI containers.
    // Database concurrency and rollback use independent MySQL connections in the live suite.
    private sealed partial class Store : IDetectionRunReader, IDetectionRunSubmissionStore, IProjectLifecyclePersistence,
        ISubmittedRunDiscovery, IDetectionRunLifecycleStore, IOwnedRunCancellationStore, IInterruptedRunStore
    {
        private readonly Dictionary<Guid, SubmittedDetectionRun> runs = [];
        internal bool RejectTerminalWrite { get; set; }
        internal int Claims { get; private set; }
        internal int Discoveries { get; private set; }

        public async Task<DetectionRunSubmissionResult> SubmitAsync(string owner, Guid project, uint version,
            Guid id, DateTime created, CancellationToken token)
        {
            var config = await ReadAsync(owner, project, version, token);
            if (config is null)
                return new(DetectionRunSubmissionStatus.ConfigurationMissing);
            if (Archived)
                return new(DetectionRunSubmissionStatus.ProjectArchived);
            var row = new SubmittedDetectionRun(project, id, "managed", "submitted", version,
                config.Version.AuthorizationModelVersion, config.Version.OpenApiSpecificationVersion, created, null, null);
            runs.Add(id, row);
            return new(DetectionRunSubmissionStatus.Created, row);
        }

        public Task<SubmittedDetectionRun?> FindAsync(string owner, Guid project, Guid run, CancellationToken token) =>
            Task.FromResult(owner == Owner && project == Project ? runs.GetValueOrDefault(run) : null);

        public Task<IReadOnlyList<SubmittedDetectionRun>> ListAsync(string owner, Guid project,
            DetectionRunQuery query, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<SubmittedDetectionRun>>(runs.Values
                .Where(row => owner == Owner && row.ProjectId == project &&
                    (query.Status == null || query.Status == row.Status) &&
                    (query.ConfigurationVersion == null || query.ConfigurationVersion == row.ConfigurationVersion))
                .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.RunId).Take(query.Limit + 1).ToArray());

        public Task<IReadOnlyList<SubmittedRunCandidate>> DiscoverAsync(int take, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Discoveries++;
            var project = new ProjectEntity { OwnerUserId = Owner, ArchivedAt = Archived ? Timestamp : null };
            var rows = runs.Values.Select(row => new DetectionRunEntity
            {
                Project = project,
                ProjectId = row.ProjectId.ToByteArray(true),
                RunId = row.RunId.ToByteArray(true),
                Status = row.Status,
                RunKind = row.Kind,
                CreatedAt = row.CreatedAt,
                ConfigurationVersionNo = row.ConfigurationVersion,
                StartedAt = row.StartedAt,
                FinishedAt = row.FinishedAt
            });
            var candidates = EfSubmittedRunDiscovery.Candidates(rows.AsQueryable(), take).ToArray();
            return Task.FromResult<IReadOnlyList<SubmittedRunCandidate>>(candidates.Select(row =>
                new SubmittedRunCandidate(row.Owner, new Guid(row.Project, true), new Guid(row.Run, true))).ToArray());
        }

        public Task<ProjectChangeResult> RenameAsync(string owner, Guid project, string name, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<ProjectChangeResult> ArchiveAsync(string owner, Guid project, CancellationToken token) =>
            ChangeArchiveAsync(owner, project, true, token);

        public Task<ProjectChangeResult> RestoreAsync(string owner, Guid project, CancellationToken token) =>
            ChangeArchiveAsync(owner, project, false, token);

        private async Task<ProjectChangeResult> ChangeArchiveAsync(string owner, Guid project, bool archived, CancellationToken token)
        {
            if (owner != Owner || project != Project)
                return new(ProjectChangeStatus.Missing);
            Archived = archived;
            return new(ProjectChangeStatus.Updated, await FindDetailsAsync(owner, project, token));
        }

        public Task<RunLifecycleResult> CancelAsync(string owner, Guid project, Guid run, CancellationToken token) =>
            owner == Owner ? ApplyAsync(project, run, ManagedRunDecision.CancelSubmitted, token)
                : Task.FromResult(new RunLifecycleResult(RunLifecycleOutcome.Missing));

        public Task<RunLifecycleResult> MarkIncompleteAsync(Guid project, Guid run, DateTime start, CancellationToken token) =>
            ChangeAsync(project, run, ManagedRunDecision.Incomplete, start, token);

        public Task<RunLifecycleResult> ApplyAsync(Guid project, Guid run, ManagedRunDecision decision, CancellationToken token) =>
            ChangeAsync(project, run, decision, null, token);

        private Task<RunLifecycleResult> ChangeAsync(Guid project, Guid run, ManagedRunDecision decision,
            DateTime? start, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!runs.TryGetValue(run, out var row) || row.ProjectId != project)
                return Task.FromResult(new RunLifecycleResult(RunLifecycleOutcome.Missing));
            var state = new ManagedRunState(row.Kind, row.Status, row.CreatedAt, row.StartedAt, row.FinishedAt);
            var now = new DateTimeOffset(row.CreatedAt).AddSeconds(row.StartedAt.HasValue ? 2 : 1);
            var transition = start.HasValue
                ? ManagedRunLifecycle.ReconcileInterrupted(state, start.Value, now)
                : ManagedRunLifecycle.Decide(state, decision, Archived, now);
            var next = transition.State;
            if (transition.Outcome == RunLifecycleOutcome.Transitioned)
            {
                if (decision == ManagedRunDecision.Claim)
                    Claims++;
                else if (RejectTerminalWrite)
                    throw new DbUpdateException("fixture-sensitive");
                runs[run] = row with { Status = next.Status, StartedAt = next.StartedAt, FinishedAt = next.FinishedAt };
            }
            return Task.FromResult(new RunLifecycleResult(transition.Outcome, next, row.ConfigurationVersion));
        }
    }
}
