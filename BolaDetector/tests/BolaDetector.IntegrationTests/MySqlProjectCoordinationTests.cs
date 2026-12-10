using System.Data;
using System.Data.Common;
using System.Text;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySqlConnector;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public sealed partial class MySqlPersistenceTests
{
    [TestCase("append", "archive", "appended", "Updated", true, 1, 0)]
    [TestCase("archive", "append", "Updated", "rejected", true, 0, 0)]
    [TestCase("report", "archive", "Created", "Updated", true, 0, 1)]
    [TestCase("archive", "report", "Updated", "rejected", true, 0, 0)]
    [TestCase("archive", "rename", "Updated", "Archived", true, 0, 0)]
    [TestCase("rename", "archive", "Updated", "Updated", true, 0, 0)]
    [TestCase("archive", "archive", "Updated", "Unchanged", true, 0, 0)]
    [TestCase("archive", "restore", "Updated", "Updated", false, 0, 0)]
    [TestCase("restore", "archive", "Updated", "Updated", true, 0, 0)]
    [TestCase("restore", "restore", "Updated", "Unchanged", false, 0, 0)]
    [TestCase("duplicate", "archive", "rolled back", "Updated", true, 1, 0)]
    [TestCase("archive", "cancel", "Updated", "cancelled", true, 0, 0)]
    public async Task ProjectRowLockSerializesIndependentMySqlWriters(string first, string second,
        string expectedFirst, string expectedSecond, bool archived, int versions, int reports)
    {
        var supplied = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied))
        {
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION for project-row coordination verification.");
        }

        var settings = new MySqlConnectionStringBuilder(supplied) { GuidFormat = MySqlGuidFormat.None };
        Assert.That(settings.Server, Is.EqualTo("127.0.0.1"));
        Assert.That(settings.Port, Is.EqualTo(3310));
        Assert.That(settings.Database, Is.EqualTo("bola"));
        Assert.That(settings.UserID, Is.EqualTo("bola"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        Assert.That(connection.ServerVersion, Does.StartWith("8.4.13"));
        var baseline = await SnapshotDatabaseAsync(connection, token);
        IDbContextFactory<BolaDbContext> factory = new CoordinationContexts(settings.ConnectionString);
        var owner = "coordination-" + Guid.NewGuid().ToString("N");
        var id = Guid.NewGuid();
        var key = id.ToByteArray(bigEndian: true);
        var bundle = new PreparedProjectVersions(1, "json", [.. Encoding.UTF8.GetBytes("{\"openapi\":\"3.0.0\"}")],
            1, "{\"kind\":\"model\"}", 1, "{\"kind\":\"configuration\"}", Timestamp);
        var report = EmptyReport("coordination-receipt");
        var firstTime = Timestamp.AddMinutes(1).AddTicks(7);
        var secondTime = Timestamp.AddMinutes(2).AddTicks(9);
        await using (var fixture = await factory.CreateDbContextAsync(token))
        {
            Assert.That(await fixture.Users.AnyAsync(row => row.Id == owner, token), Is.False);
            Assert.That(await fixture.Projects.AnyAsync(row => row.ProjectId == key, token), Is.False);
            fixture.Users.Add(new IdentityUser(owner) { Id = owner, NormalizedUserName = owner.ToUpperInvariant() });
            await fixture.SaveChangesAsync(token);
        }

        try
        {
            var projects = new EfProjectPersistence(factory);
            await projects.CreateAsync(owner, id, "Original", Timestamp, token);
            if (first == "restore")
            {
                // A clock earlier than project creation must clamp the archive value to creation.
                var seeded = await new EfProjectLifecyclePersistence(factory, new CoordinationClock(Timestamp.AddSeconds(-1)))
                    .ArchiveAsync(owner, id, token);
                Assert.That(seeded.Project?.ArchivedAt, Is.EqualTo(Timestamp));
            }
            else if (first == "duplicate")
            {
                await projects.AppendVersionsAsync(owner, id, bundle, token);
            }

            var firstGate = new ProjectLockGate(pauseAfterLock: true);
            var secondGate = new ProjectLockGate(pauseAfterLock: false);
            var firstContexts = new CoordinationContexts(settings.ConnectionString, firstGate);
            var secondContexts = new CoordinationContexts(settings.ConnectionString, secondGate);
            using var secondCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var firstWork = RunWriterAsync(firstContexts, first, owner, id, bundle, report, firstTime, token);
            Task<string>? secondWork = null;
            try
            {
                await firstGate.Locked.Task.WaitAsync(token);
                await AssertProjectRowLockedAsync(connection, key, token);
                secondWork = RunWriterAsync(secondContexts, second, owner, id, bundle, report, secondTime, secondCancellation.Token);
                var firstConnection = await firstGate.Started.Task.WaitAsync(token);
                var secondConnection = await secondGate.Started.Task.WaitAsync(token);
                Assert.That(secondConnection, Is.Not.SameAs(firstConnection));
                Assert.That(secondGate.Locked.Task.IsCompleted, Is.False);
                if (second == "cancel")
                {
                    await secondCancellation.CancelAsync();
                    Assert.That(await secondWork.WaitAsync(token), Is.EqualTo(expectedSecond));
                    Assert.That(secondGate.Locked.Task.IsCompleted, Is.False);
                }

                firstGate.Release.TrySetResult();
                Assert.That(await firstWork.WaitAsync(token), Is.EqualTo(expectedFirst));
                Assert.That(await secondWork.WaitAsync(token), Is.EqualTo(expectedSecond));
            }
            finally
            {
                firstGate.Release.TrySetResult();
                // Observe both tasks before fixture cleanup, also when a barrier assertion fails.
                await Task.WhenAll(ObserveAsync(firstWork), ObserveAsync(secondWork));
            }

            await using var fresh = await factory.CreateDbContextAsync(token);
            var actual = await fresh.Projects.AsNoTracking().SingleAsync(row => row.ProjectId == key, token);
            Assert.That(actual.OwnerUserId, Is.EqualTo(owner));
            Assert.That(actual.CreatedAt, Is.EqualTo(Timestamp));
            Assert.That(actual.Name, Is.EqualTo(first == "rename" ? "Renamed" : "Original"));
            var archivedAt = first == "archive" ? firstTime.AddTicks(-7) : secondTime.AddTicks(-9);
            Assert.That(actual.ArchivedAt, Is.EqualTo(archived ? archivedAt : null));
            Assert.That(await fresh.Set<OpenapiSpecificationVersionEntity>().CountAsync(row => row.ProjectId == key, token), Is.EqualTo(versions));
            Assert.That(await fresh.Set<AuthorizationModelVersionEntity>().CountAsync(row => row.ProjectId == key, token), Is.EqualTo(versions));
            Assert.That(await fresh.Set<DetectionConfigurationVersionEntity>().CountAsync(row => row.ProjectId == key, token), Is.EqualTo(versions));
            Assert.That(await fresh.Set<DetectionRunEntity>().CountAsync(row => row.ProjectId == key, token), Is.EqualTo(reports));
            Assert.That(await fresh.Set<DetectionReportEntity>().CountAsync(row => row.ProjectId == key, token), Is.EqualTo(reports));

            if (first == "report")
            {
                var writer = new EfPreparedReportPersistence(factory, new ValidateRecordedEvidenceArtifact());
                Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.AppendAsync(owner, id, report, token));
                var lifecycle = new EfProjectLifecyclePersistence(factory, new CoordinationClock(secondTime));
                Assert.That((await lifecycle.RestoreAsync(owner, id, token)).Status, Is.EqualTo(ProjectChangeStatus.Updated));
                Assert.That(await writer.AppendAsync(owner, id, report, token),
                    Is.EqualTo(new ReportReceipt(ReportReceiptStatus.Existing, report.RunId, report.ReportId)));
            }
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await RemoveFixtureAsync(factory, key, owner, cleanup.Token);
            Assert.That(await SnapshotDatabaseAsync(connection, cleanup.Token), Is.EqualTo(baseline));
        }
    }

    private static async Task AssertProjectRowLockedAsync(MySqlConnection connection, byte[] key, CancellationToken token)
    {
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await using var probe = new MySqlCommand("SELECT project_id FROM projects WHERE project_id = @key FOR UPDATE NOWAIT",
            connection, transaction);
        probe.Parameters.AddWithValue("@key", key);
        var failure = Assert.ThrowsAsync<MySqlException>(() => probe.ExecuteScalarAsync(token));
        Assert.That(failure!.Number, Is.EqualTo(3572));
    }

    private static async Task<string> RunWriterAsync(CoordinationContexts contexts, string operation, string owner, Guid project,
        PreparedProjectVersions bundle, PreparedHistoricalReport report, DateTime timestamp, CancellationToken token)
    {
        var lifecycle = new EfProjectLifecyclePersistence(contexts, new CoordinationClock(timestamp));
        try
        {
            switch (operation)
            {
                case "archive":
                    return (await lifecycle.ArchiveAsync(owner, project, token)).Status.ToString();
                case "restore":
                case "cancel":
                    return (await lifecycle.RestoreAsync(owner, project, token)).Status.ToString();
                case "rename":
                    return (await lifecycle.RenameAsync(owner, project, "Renamed", token)).Status.ToString();
                case "append":
                case "duplicate":
                    await new EfProjectPersistence(contexts).AppendVersionsAsync(owner, project, bundle, token);
                    return "appended";
                case "report":
                    return (await new EfPreparedReportPersistence(contexts, new ValidateRecordedEvidenceArtifact())
                        .AppendAsync(owner, project, report, token)).Status.ToString();
                default:
                    throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }
        catch (UnauthorizedAccessException) when (operation is "append" or "report")
        {
            return "rejected";
        }
        catch (DbUpdateException failure) when (operation == "duplicate" && failure.InnerException is MySqlException { Number: 1062 })
        {
            return "rolled back";
        }
        catch (OperationCanceledException) when (operation == "cancel" && token.IsCancellationRequested)
        {
            return "cancelled";
        }
    }

    private static async Task ObserveAsync(Task? operation)
    {
        if (operation is not null)
        {
            await Task.WhenAny(operation);
            _ = operation.Exception;
        }
    }

    private sealed class CoordinationContexts(string connection, DbCommandInterceptor? interceptor = null) : IDbContextFactory<BolaDbContext>
    {
        public BolaDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<BolaDbContext>()
                .UseMySql(connection, new MySqlServerVersion(new Version(8, 4, 13)));
            if (interceptor is not null)
            {
                options.AddInterceptors(interceptor);
            }

            return new BolaDbContext(options.Options);
        }
    }

    private sealed class CoordinationClock(DateTime timestamp) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(timestamp);
    }

    private sealed class ProjectLockGate(bool pauseAfterLock) : DbCommandInterceptor
    {
        internal TaskCompletionSource<DbConnection> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Locked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (IsProjectLock(command))
            {
                Assert.That(command.Transaction, Is.Not.Null);
                Started.TrySetResult(command.Connection!);
            }

            return ValueTask.FromResult(result);
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (IsProjectLock(command))
            {
                Locked.TrySetResult();
                if (pauseAfterLock)
                {
                    await Release.Task.WaitAsync(cancellationToken);
                }
            }

            return result;
        }

        private static bool IsProjectLock(DbCommand command) => command.CommandText.TrimEnd().EndsWith("FOR UPDATE", StringComparison.Ordinal);
    }
}
