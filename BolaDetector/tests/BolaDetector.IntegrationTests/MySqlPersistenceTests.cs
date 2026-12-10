using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using BolaDetector.Api.Authorization;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed partial class MySqlPersistenceTests
{
    private static readonly DateTime Timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(1234560);

    [Test]
    public async Task PreparedGraphRoundTripsWithIsolationRollbackAndConcurrentReceipts()
    {
        var connectionString = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION to explicitly enable local MySQL writes.");
        }

        var settings = new MySqlConnectionStringBuilder(connectionString) { GuidFormat = MySqlGuidFormat.None };
        Assert.That(settings.Server, Is.EqualTo("127.0.0.1"));
        Assert.That(settings.Port, Is.EqualTo(3310));
        Assert.That(settings.Database, Is.EqualTo("bola"));
        Assert.That(settings.UserID, Is.EqualTo("bola"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        Assert.That(connection.ServerVersion, Does.StartWith("8.4.13"));
        var baseline = await SnapshotDatabaseAsync(connection, token);

        await using var platform = RegistrationTests.CreatePlatformFactory(settings.ConnectionString);
        await using var scope = platform.Services.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BolaDbContext>>();
        var projectStore = scope.ServiceProvider.GetRequiredService<IProjectPersistence>();
        var reports = scope.ServiceProvider.GetRequiredService<IPreparedReportPersistence>();
        var reader = scope.ServiceProvider.GetRequiredService<IApiProjectReader>();
        var owner = "phase-1029-" + Guid.NewGuid().ToString("N");
        var otherOwner = "phase-1029-" + Guid.NewGuid().ToString("N");
        var project = Guid.NewGuid();
        var otherProject = Guid.NewGuid();
        var key = project.ToByteArray(bigEndian: true);
        var otherKey = otherProject.ToByteArray(bigEndian: true);
        await using (var fixture = await factory.CreateDbContextAsync(token))
        {
            Assert.That(await fixture.Users.AnyAsync(row => row.Id == owner || row.Id == otherOwner, token), Is.False);
            Assert.That(await fixture.Projects.AnyAsync(row => row.ProjectId == key || row.ProjectId == otherKey, token), Is.False);
            fixture.Users.AddRange(
                new IdentityUser(owner) { Id = owner, NormalizedUserName = owner.ToUpperInvariant() },
                new IdentityUser(otherOwner) { Id = otherOwner, NormalizedUserName = otherOwner.ToUpperInvariant() });
            await fixture.SaveChangesAsync(token);
        }

        try
        {
            await projectStore.CreateAsync(owner, project, "Persistence fixture", Timestamp, token);
            await projectStore.CreateAsync(otherOwner, otherProject, "Independent fixture", Timestamp, token);
            var principalFactory = scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<IdentityUser>>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var accessReader = scope.ServiceProvider.GetRequiredService<IProjectAccessReader>();
            await using (var accounts = await factory.CreateDbContextAsync(token))
            {
                var actualOwner = await accounts.Users.AsNoTracking().SingleAsync(row => row.Id == owner, token);
                var actualOther = await accounts.Users.AsNoTracking().SingleAsync(row => row.Id == otherOwner, token);
                var access = new ProjectAccess(project, ProjectAccessOperation.Read, token);
                Assert.That(await ProjectAuthorizationTests.IsAllowedAsync(scope.ServiceProvider,
                    await principalFactory.CreateAsync(actualOwner), access), Is.True);
                Assert.That(await ProjectAuthorizationTests.IsAllowedAsync(scope.ServiceProvider,
                    await principalFactory.CreateAsync(actualOther), access), Is.False);

                // Exercise MySQL comparison using synthetic aliases without treating them as authenticated IDs.
                foreach (var alias in new[] { owner.ToUpperInvariant(), "pháse" + owner["phase".Length..] })
                {
                    var resolved = await users.FindByIdAsync(alias);
                    Assert.That(resolved?.Id, Is.EqualTo(owner));
                    var canonical = await principalFactory.CreateAsync(resolved!);
                    Assert.That(canonical.FindFirstValue(ClaimTypes.NameIdentifier), Is.EqualTo(owner));
                    Assert.That(await accessReader.FindOwnedAsync(alias, project, token),
                        Is.EqualTo(new ProjectAccessMetadata(project, false)));
                    Assert.That(await accessReader.FindOwnedAsync(alias, otherProject, token), Is.Null);
                }
            }

            Assert.That(await ProjectAuthorizationTests.IsAllowedAsync(scope.ServiceProvider, owner, Guid.NewGuid(), token: token), Is.False);
            ImmutableArray<byte> bytes = [.. Encoding.UTF8.GetBytes("{\"openapi\":\"3.0.0\"}")];
            var versions = new PreparedProjectVersions(1, "json", bytes, 1, "{\"kind\":\"model\"}", 1, "{\"kind\":\"configuration\"}", Timestamp);
            await projectStore.AppendVersionsAsync(owner, project, versions, token);
            Assert.ThrowsAsync<UnauthorizedAccessException>(() => projectStore.AppendVersionsAsync(otherOwner, project, versions, token));

            var historical = Fixture();
            var created = await reports.AppendAsync(owner, project, historical, token);
            Assert.That(created.Status, Is.EqualTo(ReportReceiptStatus.Created));
            await VerifyGraphAsync(factory, key, historical, bytes, token);
            Assert.That((await reader.ReadAsync(owner, token)).Select(row => row.Id), Is.EqualTo(new[] { project }));
            Assert.That((await reader.ReadAsync(otherOwner, token)).Select(row => row.Id), Is.EqualTo(new[] { otherProject }));
            Assert.ThrowsAsync<UnauthorizedAccessException>(() => reports.AppendAsync(otherOwner, project, historical, token));
            Assert.ThrowsAsync<ArgumentException>(() => reports.AppendAsync(otherOwner, otherProject, historical, token));
            var wrongExecution = historical with { Findings = [historical.Findings[0] with { ExecutionId = Guid.NewGuid() }] };
            Assert.ThrowsAsync<ArgumentException>(() => reports.AppendAsync(owner, project, wrongExecution, token));

            var duplicate = await reports.AppendAsync(owner, project, historical, token);
            Assert.That(duplicate, Is.EqualTo(created with { Status = ReportReceiptStatus.Existing }));
            var conflict = await reports.AppendAsync(owner, project, historical with { RequestDigest = Digest("different") }, token);
            Assert.That(conflict, Is.EqualTo(new ReportReceipt(ReportReceiptStatus.Conflict, null, null)));

            var independent = EmptyReport(historical.IngestionKey);
            Assert.That((await reports.AppendAsync(otherOwner, otherProject, independent, token)).Status, Is.EqualTo(ReportReceiptStatus.Created));
            var lowerCase = EmptyReport("casekey");
            Assert.That((await reports.AppendAsync(owner, project, lowerCase, token)).Status, Is.EqualTo(ReportReceiptStatus.Created));

            var rollback = EmptyReport("Rollback") with { Artifacts = historical.Artifacts };
            var failure = Assert.ThrowsAsync<DbUpdateException>(() => reports.AppendAsync(owner, project, rollback, token));
            Assert.That(failure!.InnerException, Is.TypeOf<MySqlException>().With.Property(nameof(MySqlException.Number)).EqualTo(1062));

            var concurrent = EmptyReport("Race");
            var contender = concurrent with { RunId = Guid.NewGuid(), ReportId = Guid.NewGuid() };
            var receipts = await Task.WhenAll(reports.AppendAsync(owner, project, concurrent, token),
                reports.AppendAsync(owner, project, contender, token));
            Assert.That(receipts.Select(row => row.Status), Is.EquivalentTo(new[] { ReportReceiptStatus.Created, ReportReceiptStatus.Existing }));
            Assert.That(receipts.Select(row => row.RunId).Distinct().Count(), Is.EqualTo(1));
            Assert.That(receipts.Select(row => row.ReportId).Distinct().Count(), Is.EqualTo(1));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.CatchAsync<OperationCanceledException>(() => reports.AppendAsync(owner, project, EmptyReport("Cancelled"), cancelled.Token));

            await using var readBack = await factory.CreateDbContextAsync(token);
            var runs = await readBack.Set<DetectionRunEntity>().AsNoTracking().Where(row => row.ProjectId == key).ToListAsync(token);
            var savedReports = await readBack.Set<DetectionReportEntity>().AsNoTracking().Where(row => row.ProjectId == key).ToListAsync(token);
            Assert.That(runs.Select(row => new Guid(row.RunId, bigEndian: true)),
                Is.EquivalentTo(new[] { historical.RunId, receipts[0].RunId!.Value, lowerCase.RunId }));
            Assert.That(savedReports.Select(row => row.IngestionKey), Is.EquivalentTo(new[] { historical.IngestionKey, "Race", lowerCase.IngestionKey }));
            Assert.That(await readBack.Set<DetectionReportEntity>().CountAsync(row => row.ProjectId == otherKey, token), Is.EqualTo(1));

            var lifecycle = scope.ServiceProvider.GetRequiredService<IProjectLifecyclePersistence>();
            Assert.That((await lifecycle.ArchiveAsync(otherOwner, project, token)).Status, Is.EqualTo(ProjectChangeStatus.Missing));
            Assert.That((await lifecycle.ArchiveAsync(owner, project, token)).Status, Is.EqualTo(ProjectChangeStatus.Updated));
            Assert.That(await ProjectAuthorizationTests.IsAllowedAsync(scope.ServiceProvider, owner, project, token: token), Is.True);
            Assert.That(await ProjectAuthorizationTests.IsAllowedAsync(scope.ServiceProvider, owner, project,
                ProjectAccessOperation.Append, token), Is.False);
            Assert.ThrowsAsync<UnauthorizedAccessException>(() => projectStore.AppendVersionsAsync(owner, project, versions, token));
            Assert.ThrowsAsync<UnauthorizedAccessException>(() => reports.AppendAsync(owner, project, historical, token));
            await VerifyGraphAsync(factory, key, historical, bytes, token, archived: true);
            Assert.That((await lifecycle.RestoreAsync(owner, project, token)).Status, Is.EqualTo(ProjectChangeStatus.Updated));
            await VerifyGraphAsync(factory, key, historical, bytes, token);
            Assert.That((await reports.AppendAsync(owner, project, historical, token)).Status, Is.EqualTo(ReportReceiptStatus.Existing));
            var afterRestore = EmptyReport("AfterRestore");
            Assert.That((await reports.AppendAsync(owner, project, afterRestore, token)).Status, Is.EqualTo(ReportReceiptStatus.Created));
            await projectStore.AppendVersionsAsync(owner, project, versions with
            {
                Version = 2,
                SpecificationFormat = null,
                Specification = [],
                ModelJson = "{\"kind\":\"restored-model\"}",
                ConfigurationJson = "{\"kind\":\"restored-configuration\"}"
            }, token);
            await using var restored = await factory.CreateDbContextAsync(token);
            Assert.That(await restored.Set<DetectionConfigurationVersionEntity>()
                .AnyAsync(row => row.ProjectId == key && row.VersionNo == 2, token), Is.True);
        }
        finally
        {
            var cleanupFailures = new List<Exception>();
            foreach (var (fixtureKey, fixtureOwner) in new[] { (key, owner), (otherKey, otherOwner) })
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    await RemoveFixtureAsync(factory, fixtureKey, fixtureOwner, cleanup.Token);
                }
                catch (Exception failure)
                {
                    cleanupFailures.Add(new InvalidOperationException(
                        $"Cleanup failed for synthetic project {new Guid(fixtureKey, bigEndian: true)} and owner {fixtureOwner}.", failure));
                }
            }

            if (cleanupFailures.Count > 0)
            {
                throw new AggregateException("Synthetic persistence fixture cleanup failed.", cleanupFailures);
            }

            using var verifyCleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Assert.That(await SnapshotDatabaseAsync(connection, verifyCleanup.Token), Is.EqualTo(baseline));
            TestContext.Progress.WriteLine("MySQL fixture cleanup verified for both projects and users. All 19 table definitions and row counts match.");
        }
    }

    private static PreparedHistoricalReport Fixture()
    {
        var execution = Guid.NewGuid();
        var scenario = Guid.NewGuid();
        var finding = Guid.NewGuid();
        var lifecycle = Guid.NewGuid();
        var input = new ReadAssessmentInput("synthetic-assessment",
            new("fixture", "fixture", "fixture", "GET", "/fixture", false,
                new(200, 0, null), FindingVerdict.ConfirmedViolation, "Synthetic verification", ""),
            AssessmentSource.Synthetic, scenario, execution);
        var oracle = new AuthorizationOracle();
        var assessment = new RunUnifiedDetectionAnalysis(new(oracle, new UnusedWritePreparer()), new(oracle))
            .Execute("fixture", [input]).Assessments.Single();
        var built = new BuildRecordedEvidenceArtifact(new ValidateRecordedEvidenceArtifact()).Execute(assessment);
        Assert.That(built.Succeeded, Is.True);
        var artifact = built.Artifact!;
        return EmptyReport("CaseKey") with
        {
            ConfigurationVersion = 1,
            Executions = [new(execution, "ReadExecution", "Completed", "Read", scenario)],
            Findings = [new(finding, execution, FindingVerdict.ConfirmedViolation, Timestamp)],
            Lifecycles = [new(lifecycle, 1, null, "{\"synthetic\":true}")],
            Assessments = [new("assessment", 1, "sufficient", execution, finding, lifecycle, FindingVerdict.ConfirmedViolation,
                false, "{\"synthetic\":true}", artifact.AssessmentId)],
            Artifacts = [artifact],
            ReplayResults = [new(1, ReplayComparisonOutcome.Match, "{\"synthetic\":true}", artifact.Id, "assessment", 1,
                FindingVerdict.ConfirmedViolation, FindingVerdict.ConfirmedViolation)]
        };
    }

    private sealed class UnusedWritePreparer : IRecordedWriteEvidencePreparer
    {
        public RecordedWriteEvidence Prepare(string resourceId, ResourceSnapshot before, ResourceSnapshot after,
            string protectedField, string intendedValue) => throw new InvalidOperationException("The fixture contains only recorded Read evidence.");
    }

    private static PreparedHistoricalReport EmptyReport(string key) =>
        new(key, Digest(key), Guid.NewGuid(), Guid.NewGuid(), null, "historical", "completed", "{\"synthetic\":true}",
            Timestamp, [], [], [], [], [], []);

    private static ImmutableArray<byte> Digest(string label) => [.. SHA256.HashData(Encoding.UTF8.GetBytes(label))];

    private static async Task VerifyGraphAsync(IDbContextFactory<BolaDbContext> factory, byte[] key,
        PreparedHistoricalReport expected, ImmutableArray<byte> specification, CancellationToken token, bool archived = false)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.ProjectId == key, token);
        var runKey = expected.RunId.ToByteArray(bigEndian: true);
        var reportKey = expected.ReportId.ToByteArray(bigEndian: true);
        var configuration = await db.Set<DetectionConfigurationVersionEntity>().AsNoTracking()
            .SingleAsync(row => row.ProjectId == key && row.VersionNo == expected.ConfigurationVersion, token);
        var openApi = await db.Set<OpenapiSpecificationVersionEntity>().AsNoTracking()
            .SingleAsync(row => row.ProjectId == key && row.VersionNo == configuration.OpenapiVersionNo, token);
        var model = await db.Set<AuthorizationModelVersionEntity>().AsNoTracking()
            .SingleAsync(row => row.ProjectId == key && row.VersionNo == configuration.AuthorizationVersionNo, token);
        var run = await db.Set<DetectionRunEntity>().AsNoTracking().SingleAsync(row => row.ProjectId == key && row.RunId == runKey, token);
        var execution = await db.Set<ScenarioExecutionEntity>().AsNoTracking().SingleAsync(row => row.ProjectId == key && row.RunId == runKey, token);
        var finding = await db.Set<FindingEntity>().AsNoTracking().SingleAsync(row => row.ProjectId == key && row.RunId == runKey, token);
        var lifecycle = await db.Set<RunLifecycleEntity>().AsNoTracking().SingleAsync(row => row.ProjectId == key && row.RunId == runKey, token);
        var report = await db.Set<DetectionReportEntity>().AsNoTracking()
            .SingleAsync(row => row.ProjectId == key && row.RunId == runKey && row.ReportId == reportKey, token);
        var assessment = await db.Set<ReportAssessmentEntity>().AsNoTracking()
            .SingleAsync(row => row.ProjectId == key && row.RunId == runKey && row.ReportId == reportKey, token);
        var artifact = await db.Set<ReplayArtifactEntity>().AsNoTracking()
            .SingleAsync(row => row.ProjectId == key && row.ArtifactId == expected.Artifacts[0].Id, token);
        var replay = await db.Set<ReportReplayResultEntity>().AsNoTracking()
            .SingleAsync(row => row.ProjectId == key && row.RunId == runKey && row.ReportId == reportKey, token);
        using var reportJson = JsonDocument.Parse(report.Report);
        using var modelJson = JsonDocument.Parse(model.Model);
        using var configurationJson = JsonDocument.Parse(configuration.Configuration);
        using var stream = new MemoryStream();
        RecordedEvidenceArtifactJson.Write(stream, expected.Artifacts[0]);
        Assert.Multiple(() =>
        {
            Assert.That(project.CreatedAt.Ticks, Is.EqualTo(Timestamp.Ticks));
            Assert.That(project.ArchivedAt.HasValue, Is.EqualTo(archived));
            Assert.That(openApi.Content, Is.EqualTo(specification.ToArray()));
            Assert.That(openApi.ContentSha256, Is.EqualTo(SHA256.HashData(specification.AsSpan())));
            Assert.That(modelJson.RootElement.GetProperty("kind").GetString(), Is.EqualTo("model"));
            Assert.That(configurationJson.RootElement.GetProperty("kind").GetString(), Is.EqualTo("configuration"));
            Assert.That(configuration.AuthorizationVersionNo, Is.EqualTo(model.VersionNo));
            Assert.That(configuration.OpenapiVersionNo, Is.EqualTo(openApi.VersionNo));
            Assert.That(run.ConfigurationVersionNo, Is.EqualTo(configuration.VersionNo));
            Assert.That(run.Status, Is.EqualTo("completed"));
            Assert.That(new Guid(run.RunId, bigEndian: true), Is.EqualTo(expected.RunId));
            Assert.That(execution.RunId, Is.EqualTo(run.RunId));
            Assert.That(execution.Operation, Is.EqualTo("Read"));
            Assert.That(finding.ExecutionId, Is.EqualTo(execution.ExecutionId));
            Assert.That(finding.OriginalVerdict, Is.EqualTo("ConfirmedViolation"));
            Assert.That(lifecycle.UnresolvedCleanup, Is.Null);
            Assert.That(report.RequestSha256, Is.EqualTo(expected.RequestDigest.ToArray()));
            Assert.That(reportJson.RootElement.GetProperty("synthetic").GetBoolean(), Is.True);
            Assert.That(assessment.ReportId, Is.EqualTo(report.ReportId));
            Assert.That(assessment.FindingId, Is.EqualTo(finding.FindingId));
            Assert.That(assessment.LifecycleId, Is.EqualTo(lifecycle.LifecycleId));
            Assert.That(artifact.CanonicalBytes, Is.EqualTo(stream.ToArray()));
            Assert.That(artifact.PayloadSha256, Is.EqualTo(SHA256.HashData(artifact.CanonicalBytes)));
            Assert.That(replay.ArtifactId, Is.EqualTo(artifact.ArtifactId));
            Assert.That(replay.OriginalEntryNo, Is.EqualTo(assessment.EntryNo));
            Assert.That(replay.Outcome, Is.EqualTo("Match"));
        });
        TestContext.Progress.WriteLine("Materialized a committed synthetic graph across all twelve application tables.");
    }

    private static async Task RemoveFixtureAsync(IDbContextFactory<BolaDbContext> factory, byte[] key, string owner, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var project = db.Projects.Where(row => row.ProjectId == key);
        if (await project.AnyAsync(row => row.OwnerUserId != owner, token))
        {
            throw new InvalidOperationException("Fixture project is outside its registered synthetic owner scope.");
        }

        await db.Set<ReportReplayResultEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await db.Set<ReportAssessmentEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await db.Set<DetectionReportEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await db.Set<ReplayArtifactEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await db.Set<RunLifecycleEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await db.Set<FindingEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await db.Set<ScenarioExecutionEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await db.Set<DetectionRunEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await db.Set<DetectionConfigurationVersionEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await db.Set<AuthorizationModelVersionEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await db.Set<OpenapiSpecificationVersionEntity>().Where(row => row.ProjectId == key).ExecuteDeleteAsync(token);
        await project.ExecuteDeleteAsync(token);
        await db.Users.Where(row => row.Id == owner).ExecuteDeleteAsync(token);
        await transaction.CommitAsync(token);
        await using var verified = await factory.CreateDbContextAsync(token);
        Assert.That(await verified.Projects.AnyAsync(row => row.ProjectId == key, token), Is.False);
        Assert.That(await verified.Users.AnyAsync(row => row.Id == owner, token), Is.False);
    }

    internal static async Task<string[]> SnapshotDatabaseAsync(MySqlConnection connection, CancellationToken token)
    {
        var tables = new List<string>();
        await using (var query = new MySqlCommand("SHOW FULL TABLES WHERE Table_type = 'BASE TABLE'", connection))
        await using (var rows = await query.ExecuteReaderAsync(token))
        {
            while (await rows.ReadAsync(token))
            {
                tables.Add(rows.GetString(0));
            }
        }

        Assert.That(tables, Has.Count.EqualTo(19));
        var definitions = new List<string>();
        foreach (var table in tables.Order(StringComparer.Ordinal))
        {
            var identifier = "`" + table.Replace("`", "``") + "`";
            await using (var query = new MySqlCommand("SHOW CREATE TABLE " + identifier, connection))
            await using (var rows = await query.ExecuteReaderAsync(token))
            {
                Assert.That(await rows.ReadAsync(token), Is.True);
                definitions.Add(rows.GetString(1));
            }

            await using var count = new MySqlCommand("SELECT COUNT(*) FROM " + identifier, connection);
            definitions.Add((await count.ExecuteScalarAsync(token))!.ToString()!);
        }

        return definitions.ToArray();
    }
}
