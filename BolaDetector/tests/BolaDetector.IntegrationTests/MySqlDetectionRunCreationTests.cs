using System.Text;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public sealed partial class MySqlPersistenceTests
{
    [TestCase("submit", "archive", "Created", "Updated", 1)]
    [TestCase("archive", "submit", "Updated", "ProjectArchived", 0)]
    [TestCase("submit", "submit", "Created", "Created", 2)]
    [TestCase("submit", "cancel", "Created", "cancelled", 1)]
    [TestCase("configuration", "new-version", "appended", "Created", 1)]
    public async Task ManagedRunSubmissionSharesProjectLockAndCommitsOnlyTheRun(string firstOperation, string secondOperation,
        string firstExpected, string secondExpected, int count)
    {
        var supplied = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied))
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION for managed run submission verification.");

        var settings = new MySqlConnectionStringBuilder(supplied) { GuidFormat = MySqlGuidFormat.None };
        Assert.That((settings.Server, (int)settings.Port, settings.Database, settings.UserID),
            Is.EqualTo(("127.0.0.1", 3310, "bola", "bola")));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = timeout.Token;
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        var baseline = await SnapshotDatabaseAsync(connection, token);
        IDbContextFactory<BolaDbContext> factory = new CoordinationContexts(settings.ConnectionString);
        var owner = "submission-" + Guid.NewGuid().ToString("N");
        var otherOwner = "submission-" + Guid.NewGuid().ToString("N");
        var project = Guid.NewGuid();
        var otherProject = Guid.NewGuid();
        var key = project.ToByteArray(bigEndian: true);
        var otherKey = otherProject.ToByteArray(bigEndian: true);
        await using (var fixture = await factory.CreateDbContextAsync(token))
        {
            Assert.That(await fixture.Users.AnyAsync(row => row.Id == owner || row.Id == otherOwner, token), Is.False);
            fixture.Users.AddRange(new IdentityUser(owner) { Id = owner, NormalizedUserName = owner.ToUpperInvariant() },
                new IdentityUser(otherOwner) { Id = otherOwner, NormalizedUserName = otherOwner.ToUpperInvariant() });
            await fixture.SaveChangesAsync(token);
        }

        try
        {
            var projects = new EfProjectPersistence(factory);
            await projects.CreateAsync(owner, project, "Submission fixture", Timestamp, token);
            await projects.CreateAsync(otherOwner, otherProject, "Isolated fixture", Timestamp, token);
            await projects.AppendVersionsAsync(owner, project, Bundle(1), token);
            await projects.AppendVersionsAsync(otherOwner, otherProject, Bundle(4), token);
            var reportStore = new EfPreparedReportPersistence(factory, new ValidateRecordedEvidenceArtifact());
            var historical = EmptyReport("legacy-submission") with { ConfigurationVersion = 1 };
            var analysis = EmptyReport("analysis-submission") with { RunKind = "analysis" };
            Assert.That((await reportStore.AppendAsync(owner, project, historical, token)).Status, Is.EqualTo(ReportReceiptStatus.Created));
            Assert.That((await reportStore.AppendAsync(owner, project, analysis, token)).Status, Is.EqualTo(ReportReceiptStatus.Created));

            var direct = new EfDetectionRunSubmissionStore(factory);
            var submit = new SubmitDetectionRun(direct, new CoordinationClock(Timestamp));
            Assert.That((await submit.ExecuteAsync(otherOwner, project, 1, token)).Status, Is.EqualTo(DetectionRunSubmissionStatus.ProjectMissing));
            Assert.That((await submit.ExecuteAsync(owner, project, 4, token)).Status, Is.EqualTo(DetectionRunSubmissionStatus.ConfigurationMissing));
            var initial = (await submit.ExecuteAsync(owner, project, 1, token)).Run!;
            Assert.That(initial.OpenApiSpecificationVersion, Is.Null);
            Assert.That(initial.AuthorizationModelVersion, Is.EqualTo(1));
            Assert.That(initial.CreatedAt.Kind, Is.EqualTo(DateTimeKind.Utc));
            var duplicateKey = Assert.ThrowsAsync<DbUpdateException>(() => direct.SubmitAsync(owner, project, 1, initial.RunId, Timestamp, token));
            Assert.That(duplicateKey!.InnerException, Is.TypeOf<MySqlException>());
            Assert.That(((MySqlException)duplicateKey.InnerException!).Number, Is.EqualTo(1062));

            var firstGate = new ProjectLockGate(pauseAfterLock: true);
            var secondGate = new ProjectLockGate(pauseAfterLock: false);
            using var contender = CancellationTokenSource.CreateLinkedTokenSource(token);
            var first = WriteAsync(firstOperation, new CoordinationContexts(settings.ConnectionString, firstGate), token);
            Task<string>? second = null;
            try
            {
                await firstGate.Locked.Task.WaitAsync(token);
                await AssertProjectRowLockedAsync(connection, key, token);
                second = WriteAsync(secondOperation, new CoordinationContexts(settings.ConnectionString, secondGate), contender.Token);
                Assert.That(await secondGate.Started.Task.WaitAsync(token), Is.Not.SameAs(await firstGate.Started.Task.WaitAsync(token)));
                Assert.That(secondGate.Locked.Task.IsCompleted, Is.False);
                if (secondOperation == "cancel")
                {
                    await contender.CancelAsync();
                    Assert.That(await second.WaitAsync(token), Is.EqualTo(secondExpected));
                }
                firstGate.Release.TrySetResult();
                Assert.That(await first.WaitAsync(token), Is.EqualTo(firstExpected));
                Assert.That(await second.WaitAsync(token), Is.EqualTo(secondExpected));
            }
            finally
            {
                firstGate.Release.TrySetResult();
                await Task.WhenAll(ObserveAsync(first), ObserveAsync(second));
            }

            if (firstOperation == "archive" || secondOperation == "archive")
            {
                await using var archived = await factory.CreateDbContextAsync(token);
                var archivedReader = new EfDetectionRunReader(archived);
                Assert.That(await archivedReader.FindAsync(owner, project, initial.RunId, token), Is.EqualTo(initial));
                Assert.That(await archivedReader.ListAsync(owner, project, new(100), token), Has.Count.EqualTo(count + 1));
                var lifecycle = new EfProjectLifecyclePersistence(factory, new CoordinationClock(Timestamp));
                Assert.That((await lifecycle.RestoreAsync(owner, project, token)).Status, Is.EqualTo(ProjectChangeStatus.Updated));
                Assert.That((await submit.ExecuteAsync(owner, project, 1, token)).Status, Is.EqualTo(DetectionRunSubmissionStatus.Created));
                count++;
            }

            await using var fresh = await factory.CreateDbContextAsync(token);
            var rows = await fresh.Set<DetectionRunEntity>().AsNoTracking().Where(row => row.ProjectId == key).ToListAsync(token);
            var managed = rows.Where(row => row.RunKind == "managed").ToArray();
            Assert.That(managed, Has.Length.EqualTo(count + 1));
            Assert.That(managed.Select(row => Convert.ToHexString(row.RunId)), Is.Unique);
            Assert.That(managed.Single(row => row.RunId.SequenceEqual(initial.RunId.ToByteArray(bigEndian: true))).ConfigurationVersionNo, Is.EqualTo(1));
            Assert.That(managed.Count(row => row.ConfigurationVersionNo == 2), Is.EqualTo(firstOperation == "configuration" ? 1 : 0));
            Assert.That(managed.Select(row => row.Status), Is.All.EqualTo("submitted"));
            Assert.That(managed.Select(row => row.CreatedAt), Is.All.EqualTo(Timestamp));
            Assert.That(managed.Select(row => row.StartedAt), Is.All.Null);
            Assert.That(managed.Select(row => row.FinishedAt), Is.All.Null);
            Assert.That(rows.Where(row => row.RunKind != "managed").Select(row => row.RunKind), Is.EquivalentTo(new[] { "historical", "analysis" }));
            Assert.That(await fresh.Set<DetectionReportEntity>().CountAsync(row => row.ProjectId == key, token), Is.EqualTo(2));
            Assert.That(await fresh.Set<ScenarioExecutionEntity>().AnyAsync(row => row.ProjectId == key, token), Is.False);
            Assert.That(await fresh.Set<FindingEntity>().AnyAsync(row => row.ProjectId == key, token), Is.False);
            Assert.That(await fresh.Set<RunLifecycleEntity>().AnyAsync(row => row.ProjectId == key, token), Is.False);
            Assert.That(await fresh.Set<ReportAssessmentEntity>().AnyAsync(row => row.ProjectId == key, token), Is.False);
            Assert.That(await fresh.Set<ReplayArtifactEntity>().AnyAsync(row => row.ProjectId == key, token), Is.False);
            await VerifyRunReadsAsync(factory, fresh, owner, otherOwner, project, otherProject, initial, historical.RunId, analysis.RunId, managed, token);

            async Task<string> WriteAsync(string operation, CoordinationContexts contexts, CancellationToken cancellation)
            {
                try
                {
                    if (operation == "archive")
                        return (await new EfProjectLifecyclePersistence(contexts, new CoordinationClock(Timestamp))
                            .ArchiveAsync(owner, project, cancellation)).Status.ToString();
                    if (operation == "configuration")
                    {
                        await new EfProjectPersistence(contexts).AppendVersionsAsync(owner, project, Bundle(2), cancellation);
                        return "appended";
                    }
                    var writer = new SubmitDetectionRun(new EfDetectionRunSubmissionStore(contexts), new CoordinationClock(Timestamp));
                    var version = operation == "new-version" ? 2u : 1u;
                    return (await writer.ExecuteAsync(owner, project, version, cancellation)).Status.ToString();
                }
                catch (OperationCanceledException) when (operation == "cancel" && cancellation.IsCancellationRequested)
                {
                    return "cancelled";
                }
            }
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await RemoveFixtureAsync(factory, key, owner, cleanup.Token);
            }
            finally
            {
                await RemoveFixtureAsync(factory, otherKey, otherOwner, cleanup.Token);
            }
            Assert.That(await SnapshotDatabaseAsync(connection, cleanup.Token), Is.EqualTo(baseline));
        }

        static PreparedProjectVersions Bundle(uint version) => version == 2
            ? new(2, "json", [.. Encoding.UTF8.GetBytes(OpenApiSpecificationTests.Json)], 1, "{\"fixtureModel\":false}", 1,
                "{\"fixtureVersion\":2}", Timestamp)
            : new(version, null, [], 1, "{\"fixtureModel\":true}", 1, $$"""{"fixtureVersion":{{version}}}""", Timestamp);
    }

    private static async Task VerifyRunReadsAsync(IDbContextFactory<BolaDbContext> factory, BolaDbContext fresh, string owner, string otherOwner, Guid project,
        Guid otherProject, SubmittedDetectionRun initial, Guid historical, Guid analysis, DetectionRunEntity[] managed, CancellationToken token)
    {
        var reader = new ReadDetectionRuns(new EfDetectionRunReader(fresh));
        var expected = managed.OrderByDescending(row => Convert.ToHexString(row.RunId), StringComparer.Ordinal)
            .Select(row => new Guid(row.RunId, bigEndian: true)).ToArray();
        var first = await reader.ListAsync(owner, project, new(1, "submitted"), token);
        Assert.That(first.Items[0].RunId, Is.EqualTo(expected[0]));
        if (expected.Length > 1)
        {
            Assert.That(first.Next, Is.Not.Null);
            var continuation = await reader.ListAsync(owner, project, new(100, "submitted", after: first.Next), token);
            Assert.That(continuation.Items.Select(run => run.RunId), Is.EqualTo(expected[1..]));
        }
        var filtered = await reader.ListAsync(owner, project, new(100, configurationVersion: 1), token);
        Assert.That(filtered.Items, Has.Count.EqualTo(managed.Count(run => run.ConfigurationVersionNo == 1)));
        if (managed.SingleOrDefault(run => run.ConfigurationVersionNo == 2) is { } newer)
        {
            var newerRun = await reader.DetailsAsync(owner, project, new Guid(newer.RunId, bigEndian: true), token);
            Assert.That(newerRun!.AuthorizationModelVersion, Is.EqualTo(2));
            Assert.That(newerRun.OpenApiSpecificationVersion, Is.EqualTo(2));
        }
        Assert.That(await reader.DetailsAsync(owner, project, initial.RunId, token), Is.EqualTo(initial));
        Assert.That(await reader.DetailsAsync(otherOwner, project, initial.RunId, token), Is.Null);
        Assert.That(await reader.DetailsAsync(otherOwner, otherProject, initial.RunId, token), Is.Null);
        Assert.That(await reader.DetailsAsync(owner, project, historical, token), Is.Null);
        Assert.That(await reader.DetailsAsync(owner, project, analysis, token), Is.Null);
        Assert.That((await reader.ListAsync(otherOwner, project, new(100), token)).Items, Is.Empty);
        Assert.That(fresh.ChangeTracker.Entries(), Is.Empty);
        // Verify nullable UTC metadata through supported transitions, without fabricating completion.
        var claim = new EfDetectionRunLifecycleStore(factory, new CoordinationClock(Timestamp));
        var finish = new EfDetectionRunLifecycleStore(factory, new CoordinationClock(Timestamp.AddSeconds(1)));
        Assert.That((await claim.ApplyAsync(project, initial.RunId, ManagedRunDecision.Claim, token)).Outcome,
            Is.EqualTo(RunLifecycleOutcome.Transitioned));
        Assert.That((await finish.ApplyAsync(project, initial.RunId, ManagedRunDecision.Incomplete, token)).Outcome,
            Is.EqualTo(RunLifecycleOutcome.Transitioned));
        var finished = await reader.DetailsAsync(owner, project, initial.RunId, token);
        Assert.That(finished, Is.EqualTo(initial with { Status = "incomplete", StartedAt = Timestamp, FinishedAt = Timestamp.AddSeconds(1) }));
        Assert.That(finished!.StartedAt!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(finished.FinishedAt!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(await reader.DetailsAsync(owner, project, initial.RunId, token), Is.EqualTo(finished));
    }
}
