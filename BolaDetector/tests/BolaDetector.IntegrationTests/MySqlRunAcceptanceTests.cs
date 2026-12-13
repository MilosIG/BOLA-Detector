using System.Net;
using System.Net.Http.Json;
using System.Text;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public sealed partial class MySqlPersistenceTests
{
    [Test]
    public async Task ApiAndWorkerShareOnlyDurableScopedRunState()
    {
        var supplied = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied))
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION for API and worker acceptance.");

        var settings = new MySqlConnectionStringBuilder(supplied) { GuidFormat = MySqlGuidFormat.None };
        Assert.That((settings.Server, (int)settings.Port, settings.Database, settings.UserID),
            Is.EqualTo(("127.0.0.1", 3310, "bola", "bola")));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = deadline.Token;
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        var baseline = await SnapshotDatabaseAsync(connection, token);
        IDbContextFactory<BolaDbContext> factory = new CoordinationContexts(settings.ConnectionString);
        var project = Guid.NewGuid();
        var key = project.ToByteArray(true);
        var owner = "acceptance-" + Guid.NewGuid().ToString("N");
        await using (var db = await factory.CreateDbContextAsync(token))
        {
            Assert.That(await db.Users.AnyAsync(user => user.Id == owner, token), Is.False);
            Assert.That(await db.Projects.AnyAsync(row => row.ProjectId == key, token), Is.False);
            db.Users.Add(new IdentityUser(owner) { Id = owner, NormalizedUserName = owner.ToUpperInvariant() });
            await db.SaveChangesAsync(token);
        }

        try
        {
            var projects = new EfProjectPersistence(factory);
            await projects.CreateAsync(owner, project, "Run acceptance", Timestamp, token);
            await projects.AppendVersionsAsync(owner, project, new(1, "json",
                [.. Encoding.UTF8.GetBytes(DetectionConfigurationApiTests.Specification)],
                1, AuthorizationModelApiTests.Json, 1, DetectionConfigurationApiTests.Mapping, Timestamp), token);

            await using var api = RegistrationTests.CreatePlatformFactory(settings.ConnectionString, configure: services =>
                services.Configure<IdentityOptions>(options => options.ClaimsIdentity.UserIdClaimType = CurrentUserTests.IdClaim));
            using var client = api.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            client.DefaultRequestHeaders.Add("Cookie", CurrentUserTests.Ticket(api, owner));
            await SessionTests.RefreshAntiforgeryAsync(client);
            var path = $"/api/projects/{project:D}";
            var route = path + "/detection-runs";
            using var created = await client.PostAsJsonAsync(route, new { configurationVersion = 1 }, token);
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            var row = (await created.Content.ReadFromJsonAsync<SubmittedDetectionRun>(token))!;
            Assert.That(row, Is.EqualTo(new SubmittedDetectionRun(project, row.RunId, "managed", "submitted",
                1, 1, 1, row.CreatedAt, null, null)));
            var item = created.Headers.Location!.OriginalString;
            Assert.That(item, Is.EqualTo($"{route}/{row.RunId:D}"));

            var services = new ServiceCollection();
            services.AddLogging();
            Worker.Program.Configure(services, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = settings.ConnectionString
            }).Build());
            await using var worker = services.BuildServiceProvider(validateScopes: true);
            await using var scope = worker.CreateAsyncScope();
            var scoped = scope.ServiceProvider;

            async Task CheckDiscoveryAsync(bool eligible)
            {
                await using var db = await factory.CreateDbContextAsync(token);
                var scopedRuns = db.Set<DetectionRunEntity>().AsNoTracking().Where(run => run.ProjectId == key);
                var candidates = await EfSubmittedRunDiscovery.Candidates(scopedRuns, 2).ToListAsync(token);
                Assert.That(candidates.Count, Is.EqualTo(eligible ? 1 : 0));
                if (eligible)
                {
                    var one = candidates.Single();
                    Assert.That((one.Owner, new Guid(one.Project, true), new Guid(one.Run, true)), Is.EqualTo((owner, project, row.RunId)));
                }
            }

            await CheckDiscoveryAsync(true);
            var preview = await scoped.GetRequiredService<PrepareManagedDetectionRun>().PlanAsync(owner, project, row.RunId, token);
            Assert.That(preview.Plan, Is.EqualTo(new OfflineRunPlan(1, 1, 1, 1)));
            await scoped.GetRequiredService<IManagedRunCoordinator>().ProcessAsync(new(owner, project, row.RunId), token);
            Assert.That(await client.GetFromJsonAsync<SubmittedDetectionRun>(item, token), Is.EqualTo(row));
            using var archive = await client.PostAsync(path + "/archive", null, token);
            Assert.That(archive.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            await CheckDiscoveryAsync(false);
            var lifecycle = scoped.GetRequiredService<ManageDetectionRunLifecycle>();
            Assert.That((await lifecycle.ClaimAsync(project, row.RunId, token)).Outcome, Is.EqualTo(RunLifecycleOutcome.ProjectArchived));
            Assert.That(await client.GetFromJsonAsync<SubmittedDetectionRun>(item, token), Is.EqualTo(row));
            using var restore = await client.PostAsync(path + "/restore", null, token);
            Assert.That(restore.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            await CheckDiscoveryAsync(true);
            using var cancel = await client.PostAsync(item + "/cancel", null, token);
            Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var saved = (await cancel.Content.ReadFromJsonAsync<SubmittedDetectionRun>(token))!;
            Assert.That(saved, Is.EqualTo(row with { Status = "cancelled", FinishedAt = saved.FinishedAt }));
            Assert.That(saved.FinishedAt, Is.GreaterThanOrEqualTo(row.CreatedAt));
            using var repeat = await client.PostAsync(item + "/cancel", null, token);
            Assert.That(await repeat.Content.ReadFromJsonAsync<SubmittedDetectionRun>(token), Is.EqualTo(saved));
            await CheckDiscoveryAsync(false);
            Assert.That(await client.GetFromJsonAsync<SubmittedDetectionRun>(item, token), Is.EqualTo(saved));
            await using var final = await factory.CreateDbContextAsync(token);
            Assert.That(await final.Set<DetectionRunEntity>().CountAsync(run => run.ProjectId == key, token), Is.EqualTo(1));
            Assert.That(await final.Set<DetectionReportEntity>().AnyAsync(report => report.ProjectId == key, token), Is.False);
            Assert.That(await final.Set<ScenarioExecutionEntity>().AnyAsync(run => run.ProjectId == key, token), Is.False);
            Assert.That(await final.Set<FindingEntity>().AnyAsync(finding => finding.ProjectId == key, token), Is.False);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await RemoveFixtureAsync(factory, key, owner, cleanup.Token);
            Assert.That(await SnapshotDatabaseAsync(connection, cleanup.Token), Is.EqualTo(baseline));
        }
    }
}
