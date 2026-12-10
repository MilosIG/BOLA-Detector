using System.Security.Cryptography;
using System.Text;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public sealed partial class MySqlPersistenceTests
{
    [TestCase("model", "same", "Created", "Existing", 1)]
    [TestCase("model", "different", "Created", "Created", 2)]
    [TestCase("archive", "model", "Updated", "Archived", 0)]
    [TestCase("model", "archive", "Created", "Updated", 1)]
    [TestCase("model", "bundle", "Created", "bundled", 1)]
    [TestCase("bundle", "model", "bundled", "Existing", 1)]
    [TestCase("specification", "model", "Created", "Created", 1)]
    [TestCase("rollback", "different", "rolled back", "Created", 2)]
    [TestCase("model", "cancel", "Created", "cancelled", 1)]
    public async Task ModelWritersShareThePhysicalProjectLock(string first, string second, string firstStatus, string secondStatus, int count)
    {
        var supplied = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied))
        {
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION for authorization model coordination verification.");
        }

        var settings = new MySqlConnectionStringBuilder(supplied) { GuidFormat = MySqlGuidFormat.None };
        Assert.That((settings.Server, (int)settings.Port, settings.Database, settings.UserID),
            Is.EqualTo(("127.0.0.1", 3310, "bola", "bola")));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = timeout.Token;
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        Assert.That(connection.ServerVersion, Does.StartWith("8.4.13"));
        var baseline = await SnapshotDatabaseAsync(connection, token);
        IDbContextFactory<BolaDbContext> factory = new CoordinationContexts(settings.ConnectionString);
        var owner = "model-" + Guid.NewGuid().ToString("N");
        var project = Guid.NewGuid();
        var key = project.ToByteArray(bigEndian: true);
        await using (var fixture = await factory.CreateDbContextAsync(token))
        {
            Assert.That(await fixture.Users.AnyAsync(row => row.Id == owner, token), Is.False);
            Assert.That(await fixture.Projects.AnyAsync(row => row.ProjectId == key, token), Is.False);
            fixture.Users.Add(new IdentityUser(owner) { Id = owner, NormalizedUserName = owner.ToUpperInvariant() });
            await fixture.SaveChangesAsync(token);
        }

        try
        {
            var writer = new EfProjectPersistence(factory);
            await writer.CreateAsync(owner, project, "Model coordination", Timestamp, token);
            if (first == "rollback")
            {
                await writer.AppendVersionsAsync(owner, project, ModelBundle(1, AuthorizationModelApiTests.Json), token);
            }

            var firstGate = new ProjectLockGate(pauseAfterLock: true);
            var secondGate = new ProjectLockGate(pauseAfterLock: false);
            using var contender = CancellationTokenSource.CreateLinkedTokenSource(token);
            var firstWork = RunModelWriterAsync(new CoordinationContexts(settings.ConnectionString, firstGate), first, owner, project, token);
            Task<string>? secondWork = null;
            try
            {
                await firstGate.Locked.Task.WaitAsync(token);
                await AssertProjectRowLockedAsync(connection, key, token);
                secondWork = RunModelWriterAsync(new CoordinationContexts(settings.ConnectionString, secondGate), second, owner, project, contender.Token);
                Assert.That(await secondGate.Started.Task.WaitAsync(token), Is.Not.SameAs(await firstGate.Started.Task.WaitAsync(token)));
                Assert.That(secondGate.Locked.Task.IsCompleted, Is.False);
                if (second == "cancel")
                {
                    await contender.CancelAsync();
                    Assert.That(await secondWork.WaitAsync(token), Is.EqualTo("cancelled"));
                }

                firstGate.Release.TrySetResult();
                Assert.That(await firstWork.WaitAsync(token), Is.EqualTo(firstStatus));
                Assert.That(await secondWork.WaitAsync(token), Is.EqualTo(secondStatus));
            }
            finally
            {
                firstGate.Release.TrySetResult();
                await Task.WhenAll(ObserveAsync(firstWork), ObserveAsync(secondWork));
            }

            await using var fresh = await factory.CreateDbContextAsync(token);
            var projectRow = await fresh.Projects.AsNoTracking().SingleAsync(row => row.ProjectId == key, token);
            Assert.That(projectRow.ArchivedAt.HasValue, Is.EqualTo(first == "archive" || second == "archive"));
            var rows = await fresh.Set<AuthorizationModelVersionEntity>().AsNoTracking().Where(row => row.ProjectId == key)
                .OrderBy(row => row.VersionNo).ToListAsync(token);
            Assert.That(rows, Has.Count.EqualTo(count));
            var start = first == "bundle" ? 2 : 1;
            Assert.That(rows.Select(row => row.VersionNo), Is.EqualTo(Enumerable.Range(start, count).Select(number => (uint)number)));
            for (var index = 0; index < rows.Count; index++)
            {
                var raw = index == 0 ? AuthorizationModelApiTests.Json : AlternateModel;
                Assert.That(rows[index].SchemaVersion, Is.EqualTo(1));
                Assert.That(rows[index].CreatedAt, Is.EqualTo(Timestamp));
                Assert.That(rows[index].ContentSha256, Is.EqualTo(SHA256.HashData(Encoding.UTF8.GetBytes(raw))));
                Assert.That(AuthorizationModelRows.Matches(rows[index].Model, raw), Is.True);
            }

            var configurations = await fresh.Set<DetectionConfigurationVersionEntity>().AsNoTracking()
                .Where(row => row.ProjectId == key).ToListAsync(token);
            if (first == "bundle" || second == "bundle" || first == "rollback")
            {
                var config = configurations.Single();
                Assert.That(config.VersionNo, Is.EqualTo(first == "rollback" ? 1 : 2));
                Assert.That(config.AuthorizationVersionNo, Is.EqualTo(start));
            }
            else
            {
                Assert.That(configurations, Is.Empty);
            }

            Assert.That(await fresh.Set<OpenapiSpecificationVersionEntity>().CountAsync(row => row.ProjectId == key, token),
                Is.EqualTo(first == "specification" ? 1 : 0));
            if (second == "cancel" || first == "bundle")
            {
                Assert.That(await RunModelWriterAsync(new CoordinationContexts(settings.ConnectionString), "different", owner, project, token),
                    Is.EqualTo("Created"));
                if (first == "bundle")
                {
                    Assert.That(await fresh.Set<DetectionConfigurationVersionEntity>().AsNoTracking()
                        .Where(row => row.ProjectId == key).Select(row => row.AuthorizationVersionNo).SingleAsync(token), Is.EqualTo(2));
                }
            }
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await RemoveFixtureAsync(factory, key, owner, cleanup.Token);
            Assert.That(await SnapshotDatabaseAsync(connection, cleanup.Token), Is.EqualTo(baseline));
        }
    }

    private static string AlternateModel =>
        AuthorizationModelApiTests.Json.Replace("\"member\"", "\"reader\"", StringComparison.Ordinal);

    private static PreparedProjectVersions ModelBundle(uint version, string json) =>
        new(version, null, [], 1, json, 1, "{\"kind\":\"model-coordination\"}", Timestamp);

    private static async Task<string> RunModelWriterAsync(CoordinationContexts contexts, string operation, string owner, Guid project,
        CancellationToken token)
    {
        try
        {
            switch (operation)
            {
                case "specification":
                    return await RunSpecificationWriterAsync(contexts, "upload", owner, project, token);
                case "archive":
                    return (await new EfProjectLifecyclePersistence(contexts, new CoordinationClock(Timestamp))
                        .ArchiveAsync(owner, project, token)).Status.ToString();
                case "bundle":
                case "rollback":
                    await new EfProjectPersistence(contexts).AppendVersionsAsync(owner, project,
                        ModelBundle(2, operation == "rollback" ? AlternateModel : AuthorizationModelApiTests.Json), token);
                    return "bundled";
                default:
                    var service = new ManageAuthorizationModels(new JsonAuthorizationModelParser(),
                        new EfAuthorizationModelStore(contexts, new CoordinationClock(Timestamp)));
                    return (await service.CreateAsync(owner, project, 1,
                        operation == "different" ? AlternateModel : AuthorizationModelApiTests.Json, token)).Status.ToString();
            }
        }
        catch (DbUpdateException failure) when (operation == "rollback" && failure.InnerException is MySqlException { Number: 1062 })
        {
            return "rolled back";
        }
        catch (OperationCanceledException) when (operation == "cancel" && token.IsCancellationRequested)
        {
            return "cancelled";
        }
    }
}
