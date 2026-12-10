using System.Collections.Immutable;
using System.Text;
using BolaDetector.Application;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using NUnit.Framework;
using static BolaDetector.IntegrationTests.AuthorizationModelApiTests;

namespace BolaDetector.IntegrationTests;

public sealed partial class MySqlPersistenceTests
{
    [TestCase("configuration", "duplicate", "Created", "Existing", 2)]
    [TestCase("configuration", "another-model", "Created", "Created", 3)]
    [TestCase("configuration", "cancel", "Created", "cancelled", 2)]
    [TestCase("archive", "configuration", "Updated", "Archived", 1)]
    [TestCase("configuration", "archive", "Created", "Updated", 2)]
    [TestCase("configuration", "dependency", "Created", "Created", 2)]
    [TestCase("configuration", "bundle", "Created", "bundled", 2)]
    [TestCase("bundle", "configuration", "bundled", "Existing", 2)]
    [TestCase("rollback", "configuration", "rolled back", "Created", 2)]
    public async Task ManagedConfigurationsSerializeAndRoundTripOnMySql(string firstOperation, string secondOperation,
        string firstExpected, string secondExpected, int count)
    {
        var supplied = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied))
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION for configuration coordination verification.");

        var settings = new MySqlConnectionStringBuilder(supplied) { GuidFormat = MySqlGuidFormat.None };
        Assert.That((settings.Server, (int)settings.Port, settings.Database, settings.UserID),
            Is.EqualTo(("127.0.0.1", 3310, "bola", "bola")));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = timeout.Token;
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        var baseline = await SnapshotDatabaseAsync(connection, token);
        IDbContextFactory<BolaDbContext> factory = new CoordinationContexts(settings.ConnectionString);
        var owner = "configuration-" + Guid.NewGuid().ToString("N");
        var project = Guid.NewGuid();
        var key = project.ToByteArray(bigEndian: true);
        await using (var fixture = await factory.CreateDbContextAsync(token))
        {
            Assert.That(await fixture.Users.AnyAsync(row => row.Id == owner, token), Is.False);
            fixture.Users.Add(new IdentityUser(owner) { Id = owner, NormalizedUserName = owner.ToUpperInvariant() });
            await fixture.SaveChangesAsync(token);
        }

        try
        {
            var projects = new EfProjectPersistence(factory);
            await projects.CreateAsync(owner, project, "Configuration coordination", Timestamp, token);
            await projects.AppendVersionsAsync(owner, project, new(1, null, [], 1, Json, 1, Json, Timestamp), token);
            var modelStore = new EfAuthorizationModelStore(factory, TimeProvider.System);
            var models = new ManageAuthorizationModels(new JsonAuthorizationModelParser(), modelStore);
            var alternateModel = Json.Replace("\"member\"", "\"reader\"", StringComparison.Ordinal);
            Assert.That((await models.CreateAsync(owner, project, 1, alternateModel, token)).Status, Is.EqualTo(ModelWriteStatus.Created));
            // A differently encoded model version can still be structurally equal.
            Assert.That((await models.CreateAsync(owner, project, 1, "{ " + Json[1..], token)).Status, Is.EqualTo(ModelWriteStatus.Created));

            var input = new ConfigurationInput(1, 1, null, "{ " + Json[1..]);
            var direct = new EfDetectionConfigurationStore(factory, TimeProvider.System);
            Assert.That((await direct.AppendAsync(owner, project, Prepare(input with { Json = Json }), token)).Status,
                Is.EqualTo(ConfigurationWriteStatus.Existing));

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

            var history = await direct.ReadVersionsAsync(owner, project, null, 100, token);
            Assert.That(history.Select(row => row.Version), Is.EqualTo(Enumerable.Range(1, count).Reverse().Select(value => (uint)value)));
            Assert.That(history[^1].AuthorizationModelVersion, Is.EqualTo(1));
            Assert.That(await direct.ReadAsync("unrelated-owner", project, 1, token), Is.Null);
            if (secondOperation == "another-model")
                Assert.That(history[0].AuthorizationModelVersion, Is.EqualTo(3));
            if (count >= 2)
            {
                var normalized = await direct.ReadAsync(owner, project, 2, token);
                Assert.That(AuthorizationModelRows.Matches(normalized!.Json, input.Json), Is.True);
                Assert.That(normalized.Version.AuthorizationModelVersion, Is.EqualTo(1));
                Assert.That(normalized.Version.OpenApiSpecificationVersion, Is.Null);
            }

            await using var fresh = await factory.CreateDbContextAsync(token);
            var modelCount = await fresh.Set<AuthorizationModelVersionEntity>().CountAsync(row => row.ProjectId == key, token);
            Assert.That(modelCount, Is.EqualTo(secondOperation == "dependency" ? 4 : 3));
            if (secondOperation == "another-model")
            {
                var importer = new OpenApiImporter();
                var specificationStore = new EfOpenApiSpecificationStore(factory, TimeProvider.System);
                var specifications = new ManageOpenApiSpecifications(importer, specificationStore);
                var uploaded = await specifications.UploadAsync(owner, project, OpenApiDocumentFormat.Json,
                    Encoding.UTF8.GetBytes(DetectionConfigurationApiTests.Specification), token);
                Assert.That(uploaded.Status, Is.EqualTo(SpecificationUploadStatus.Created));
                var oracle = new AuthorizationOracle();
                var mapper = new MapOpenApiAuthorization(oracle);
                var manager = new ManageDetectionConfigurations(direct, modelStore, specificationStore, new JsonAuthorizationModelParser(),
                    new JsonManagedConfigurationParser(), importer, new DiscoverOpenApi(), mapper, new AnalyzeOpenApiCoverage(mapper, oracle),
                    new PlanOpenApiVerification(), new ValidateOpenApiStageConsistency());
                var mapped = new ConfigurationInput(1, 3, uploaded.Version!.Version, DetectionConfigurationApiTests.Mapping);
                Assert.That((await manager.SubmitAsync(owner, project, mapped, false, token)).Status, Is.EqualTo(ConfigurationWriteStatus.Valid));
                Assert.That(await direct.ReadVersionsAsync(owner, project, null, 100, token), Has.Count.EqualTo(count));
                var stored = await manager.SubmitAsync(owner, project, mapped, true, token);
                Assert.That(stored.Status, Is.EqualTo(ConfigurationWriteStatus.Created));
                var read = await direct.ReadAsync(owner, project, stored.Version!.Version, token);
                Assert.That(read!.Version.OpenApiSpecificationVersion, Is.EqualTo(uploaded.Version.Version));
                Assert.That(read.Version.AuthorizationModelVersion, Is.EqualTo(3));
                Assert.That(AuthorizationModelRows.Matches(read.Json, mapped.Json), Is.True);

                var otherProject = Guid.NewGuid();
                await projects.CreateAsync(owner, otherProject, "Isolated configuration project", Timestamp, token);
                try
                {
                    Assert.That((await manager.SubmitAsync(owner, otherProject, mapped, false, token)).Status,
                        Is.EqualTo(ConfigurationWriteStatus.DependencyMissing));
                    Assert.That((await direct.AppendAsync(owner, otherProject, Prepare(input), token)).Status,
                        Is.EqualTo(ConfigurationWriteStatus.DependencyMissing));
                    Assert.That(await direct.ReadVersionsAsync(owner, otherProject, null, 100, token), Is.Empty);
                }
                finally
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var otherKey = otherProject.ToByteArray(bigEndian: true);
                    await using var isolated = await factory.CreateDbContextAsync(cleanup.Token);
                    Assert.That(await isolated.Projects.Where(row => row.ProjectId == otherKey && row.OwnerUserId == owner)
                        .ExecuteDeleteAsync(cleanup.Token), Is.EqualTo(1));
                }
            }

            async Task<string> WriteAsync(string operation, CoordinationContexts contexts, CancellationToken cancellation)
            {
                try
                {
                    switch (operation)
                    {
                        case "archive":
                            return (await new EfProjectLifecyclePersistence(contexts, TimeProvider.System)
                                .ArchiveAsync(owner, project, cancellation)).Status.ToString();
                        case "bundle":
                        case "rollback":
                            var rollback = operation == "rollback";
                            await new EfProjectPersistence(contexts).AppendVersionsAsync(owner, project,
                                new(rollback ? 4u : 2u, null, [], 1, rollback ? DependencyModel() : Json, 1,
                                    rollback ? Json : input.Json, Timestamp), cancellation);
                            return "bundled";
                        case "dependency":
                            var writer = new ManageAuthorizationModels(new JsonAuthorizationModelParser(),
                                new EfAuthorizationModelStore(contexts, TimeProvider.System));
                            return (await writer.CreateAsync(owner, project, 1, DependencyModel(), cancellation)).Status.ToString();
                        default:
                            var request = operation == "another-model" ? input with { AuthorizationModelVersion = 3 } : input;
                            return (await new EfDetectionConfigurationStore(contexts, TimeProvider.System)
                                .AppendAsync(owner, project, Prepare(request), cancellation)).Status.ToString();
                    }
                }
                catch (DbUpdateException failure) when (operation == "rollback" && failure.InnerException is MySqlException { Number: 1062 })
                {
                    return "rolled back";
                }
                catch (OperationCanceledException) when (operation == "cancel" && cancellation.IsCancellationRequested)
                {
                    return "cancelled";
                }
            }

            static string DependencyModel() => Json.Replace("\"member\"", "\"second-reader\"", StringComparison.Ordinal);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await RemoveFixtureAsync(factory, key, owner, cleanup.Token);
            Assert.That(await SnapshotDatabaseAsync(connection, cleanup.Token), Is.EqualTo(baseline));
        }
    }

    private static PreparedManagedConfiguration Prepare(ConfigurationInput input) =>
        new(input, new JsonAuthorizationModelParser().Parse(input.Json, default),
            ImmutableArray.Create(ManageDetectionConfigurations.ComputeDigest(input)));
}
