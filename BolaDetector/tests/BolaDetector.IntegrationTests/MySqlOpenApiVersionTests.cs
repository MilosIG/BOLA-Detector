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
    [TestCase("upload", "same", "Created", "Existing", 1, false)]
    [TestCase("upload", "different", "Created", "Created", 2, false)]
    [TestCase("archive", "upload", "Updated", "Archived", 0, true)]
    [TestCase("upload", "archive", "Created", "Updated", 1, true)]
    [TestCase("upload", "bundle", "Created", "bundle committed", 1, false)]
    [TestCase("bundle", "upload", "bundle committed", "Existing", 1, false)]
    [TestCase("rollback", "different", "rolled back", "Created", 1, false)]
    [TestCase("upload", "cancel", "Created", "cancelled", 1, false)]
    public async Task OpenApiUploadsCoordinateWithIndependentMySqlWriters(string first, string second,
        string expectedFirst, string expectedSecond, int expectedCount, bool archived)
    {
        var supplied = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied))
        {
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION for OpenAPI version coordination verification.");
        }

        var settings = new MySqlConnectionStringBuilder(supplied) { GuidFormat = MySqlGuidFormat.None };
        Assert.That(settings.Server, Is.EqualTo("127.0.0.1"));
        Assert.That(settings.Port, Is.EqualTo(3310));
        Assert.That(settings.Database, Is.EqualTo("bola"));
        Assert.That(settings.UserID, Is.EqualTo("bola"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = timeout.Token;
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        Assert.That(connection.ServerVersion, Does.StartWith("8.4.13"));
        var baseline = await SnapshotDatabaseAsync(connection, token);
        IDbContextFactory<BolaDbContext> factory = new CoordinationContexts(settings.ConnectionString);
        var owner = "specification-" + Guid.NewGuid().ToString("N");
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
            var persistence = new EfProjectPersistence(factory);
            await persistence.CreateAsync(owner, project, "OpenAPI fixture", Timestamp, token);
            if (first == "rollback")
            {
                await persistence.AppendVersionsAsync(owner, project, Bundle(1, includeSpecification: false), token);
            }

            var firstGate = new ProjectLockGate(pauseAfterLock: true);
            var secondGate = new ProjectLockGate(pauseAfterLock: false);
            using var contender = CancellationTokenSource.CreateLinkedTokenSource(token);
            var firstWork = RunSpecificationWriterAsync(new CoordinationContexts(settings.ConnectionString, firstGate),
                first, owner, project, token);
            Task<string>? secondWork = null;
            try
            {
                await firstGate.Locked.Task.WaitAsync(token);
                await AssertProjectRowLockedAsync(connection, key, token);
                secondWork = RunSpecificationWriterAsync(new CoordinationContexts(settings.ConnectionString, secondGate),
                    second, owner, project, contender.Token);
                Assert.That(await secondGate.Started.Task.WaitAsync(token), Is.Not.SameAs(await firstGate.Started.Task.WaitAsync(token)));
                Assert.That(secondGate.Locked.Task.IsCompleted, Is.False);
                if (second == "cancel")
                {
                    await contender.CancelAsync();
                    Assert.That(await secondWork.WaitAsync(token), Is.EqualTo("cancelled"));
                }

                firstGate.Release.TrySetResult();
                Assert.That(await firstWork.WaitAsync(token), Is.EqualTo(expectedFirst));
                Assert.That(await secondWork.WaitAsync(token), Is.EqualTo(expectedSecond));
            }
            finally
            {
                firstGate.Release.TrySetResult();
                await Task.WhenAll(ObserveAsync(firstWork), ObserveAsync(secondWork));
            }

            await using var fresh = await factory.CreateDbContextAsync(token);
            var row = await fresh.Projects.AsNoTracking().SingleAsync(item => item.ProjectId == key, token);
            Assert.That(row.ArchivedAt.HasValue, Is.EqualTo(archived));
            var versions = await fresh.Set<OpenapiSpecificationVersionEntity>().AsNoTracking().Where(item => item.ProjectId == key)
                .OrderBy(item => item.VersionNo).ToListAsync(token);
            Assert.That(versions, Has.Count.EqualTo(expectedCount));
            var firstVersion = first == "bundle" ? 2 : 1;
            Assert.That(versions.Select(item => item.VersionNo),
                Is.EqualTo(Enumerable.Range(firstVersion, expectedCount).Select(number => (uint)number)));
            foreach (var item in versions)
            {
                var yaml = first == "rollback" || item.VersionNo == 2 && second == "different";
                var expected = Encoding.UTF8.GetBytes(yaml ? OpenApiSpecificationTests.Yaml : OpenApiSpecificationTests.Json);
                Assert.That(item.Content, Is.EqualTo(expected));
                Assert.That(item.ContentSha256, Is.EqualTo(SHA256.HashData(expected)));
                Assert.That(item.MediaType, Is.EqualTo(yaml ? "yaml" : "json"));
                Assert.That(item.CreatedAt, Is.EqualTo(Timestamp));
            }

            var configurations = await fresh.Set<DetectionConfigurationVersionEntity>().AsNoTracking()
                .Where(item => item.ProjectId == key).ToListAsync(token);
            if (first == "bundle" || second == "bundle")
            {
                var configuration = configurations.Single();
                Assert.That(configuration.VersionNo, Is.EqualTo(2));
                Assert.That(configuration.OpenapiVersionNo, Is.EqualTo(firstVersion));
            }
            else if (first == "rollback")
            {
                Assert.That(configurations.Select(item => item.VersionNo), Is.EqualTo(new uint[] { 1 }));
                Assert.That(await fresh.Set<AuthorizationModelVersionEntity>().CountAsync(item => item.ProjectId == key, token), Is.EqualTo(1));
            }
            else
            {
                Assert.That(configurations, Is.Empty);
            }

            if (second == "cancel")
            {
                Assert.That(await RunSpecificationWriterAsync(new CoordinationContexts(settings.ConnectionString),
                    "different", owner, project, token), Is.EqualTo("Created"));
            }

            if (first == "bundle")
            {
                Assert.That(await RunSpecificationWriterAsync(new CoordinationContexts(settings.ConnectionString),
                    "different", owner, project, token), Is.EqualTo("Created"));
                await using var history = await factory.CreateDbContextAsync(token);
                var historical = await history.Set<DetectionConfigurationVersionEntity>().AsNoTracking()
                    .SingleAsync(item => item.ProjectId == key && item.VersionNo == 2, token);
                Assert.That(historical.OpenapiVersionNo, Is.EqualTo(2));
                var original = await history.Set<OpenapiSpecificationVersionEntity>().AsNoTracking()
                    .SingleAsync(item => item.ProjectId == key && item.VersionNo == historical.OpenapiVersionNo, token);
                Assert.That(original.Content, Is.EqualTo(Encoding.UTF8.GetBytes(OpenApiSpecificationTests.Json)));
            }
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await RemoveFixtureAsync(factory, key, owner, cleanup.Token);
            Assert.That(await SnapshotDatabaseAsync(connection, cleanup.Token), Is.EqualTo(baseline));
        }
    }

    private static async Task<string> RunSpecificationWriterAsync(CoordinationContexts contexts, string action, string owner, Guid project,
        CancellationToken token)
    {
        try
        {
            if (action == "archive")
            {
                return (await new EfProjectLifecyclePersistence(contexts, new CoordinationClock(Timestamp))
                    .ArchiveAsync(owner, project, token)).Status.ToString();
            }

            if (action is "bundle" or "rollback")
            {
                await new EfProjectPersistence(contexts).AppendVersionsAsync(owner, project, Bundle(2, includeSpecification: true), token);
                return "bundle committed";
            }

            var upload = new ManageOpenApiSpecifications(new OpenApiImporter(),
                new EfOpenApiSpecificationStore(contexts, new CoordinationClock(Timestamp)));
            var yaml = action == "different";
            var result = await upload.UploadAsync(owner, project, yaml ? OpenApiDocumentFormat.Yaml : OpenApiDocumentFormat.Json,
                Encoding.UTF8.GetBytes(yaml ? OpenApiSpecificationTests.Yaml : OpenApiSpecificationTests.Json), token);
            return result.Status.ToString();
        }
        catch (DbUpdateException failure) when (action == "rollback" && failure.InnerException is MySqlException { Number: 1062 })
        {
            return "rolled back";
        }
        catch (OperationCanceledException) when (action == "cancel" && token.IsCancellationRequested)
        {
            return "cancelled";
        }
    }

    private static PreparedProjectVersions Bundle(uint version, bool includeSpecification) => new(version,
        includeSpecification ? "json" : null, includeSpecification ? [.. Encoding.UTF8.GetBytes(OpenApiSpecificationTests.Json)] : [],
        1, "{\"kind\":\"fixture-model\"}", 1, "{\"kind\":\"fixture-configuration\"}", Timestamp);
}
