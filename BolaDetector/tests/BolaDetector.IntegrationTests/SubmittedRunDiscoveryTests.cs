using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using BolaDetector.Infrastructure.Persistence;
using BolaDetector.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public sealed class SubmittedRunDiscoveryTests
{
    [Test]
    public async Task WorkerCompositionTranslatesBoundedQueryAndCannotDispatch()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Server=127.0.0.1;Port=1;Database=bola",
            ["Worker:BatchSize"] = "7"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        Worker.Program.Configure(services, configuration);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        Assert.That(provider.GetServices<IHostedService>().Select(service => service.GetType()),
            Is.EqualTo(new[] { typeof(SubmittedRunWorker) }));
        Assert.That(provider.GetRequiredService<WorkerSettings>().BatchSize, Is.EqualTo(7));
        await using var scope = provider.CreateAsyncScope();
        var scoped = scope.ServiceProvider;
        Assert.That(scoped.GetService<IManagedRunDispatcher>(), Is.Null);
        Assert.That(scoped.GetRequiredService<ReconcileInterruptedRun>(), Is.Not.Null);
        await scoped.GetRequiredService<IManagedRunCoordinator>().ProcessAsync(new("owner", Guid.NewGuid(), Guid.NewGuid()), default);
        var source = scoped.GetRequiredService<ISubmittedRunDiscovery>();
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => source.DiscoverAsync(0, default));
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => source.DiscoverAsync(101, default));
        var db = scoped.GetRequiredService<BolaDbContext>();
        var sql = EfSubmittedRunDiscovery.Candidates(db.Set<DetectionRunEntity>().AsNoTracking(), 7).ToQueryString();
        Assert.That(sql, Does.Contain("LIMIT").And.Contain("submitted").And.Contain("managed").And.Contain("archived_at"));
        Assert.That(sql, Does.Match(@"ORDER BY .*created_at.*, .*project_id.*, .*run_id"));
        Assert.That(sql, Does.Not.Contain("evidence").And.Not.Contain("configuration_versions"));
    }

    [Test]
    public void InvalidSubmittedTimestampsCannotStarveAClaimableRun()
    {
        var project = new ProjectEntity { OwnerUserId = "fixture", ProjectId = Guid.NewGuid().ToByteArray(true) };
        DetectionRunEntity Row(int second) => new()
        {
            Project = project,
            ProjectId = project.ProjectId,
            RunId = Guid.NewGuid().ToByteArray(true),
            RunKind = "managed",
            Status = "submitted",
            CreatedAt = DateTime.UnixEpoch.AddSeconds(second),
            ConfigurationVersionNo = 1
        };
        var started = Row(0);
        started.StartedAt = started.CreatedAt;
        var finished = Row(1);
        finished.FinishedAt = finished.CreatedAt;
        var valid = Row(2);
        var rows = new[] { started, finished, valid };
        var claimable = rows.Single(row => ManagedRunLifecycle.Decide(
            new(row.RunKind, row.Status, row.CreatedAt, row.StartedAt, row.FinishedAt),
            ManagedRunDecision.Claim, false, DateTimeOffset.UnixEpoch).Outcome == RunLifecycleOutcome.Transitioned);
        Assert.That(EfSubmittedRunDiscovery.Candidates(rows.AsQueryable(), 1).Single().Run, Is.EqualTo(claimable.RunId));
    }

    [Test]
    public void SelectionRespectsScopeStateArchiveRestoreAndLimit()
    {
        var project = new ProjectEntity { OwnerUserId = "owner", ProjectId = Guid.NewGuid().ToByteArray(true) };
        DetectionRunEntity Row(int second, string kind = "managed", string status = "submitted") => new()
        {
            Project = project,
            ProjectId = project.ProjectId,
            RunId = Guid.NewGuid().ToByteArray(true),
            RunKind = kind,
            Status = status,
            CreatedAt = DateTime.UnixEpoch.AddSeconds(second),
            ConfigurationVersionNo = 1
        };
        var first = Row(1);
        var missing = Row(0);
        missing.ConfigurationVersionNo = null;
        var rows = new[] { Row(2), Row(0, "historical"), Row(0, "analysis"), missing, first,
            Row(0, status: "running"), Row(0, status: "failed"), Row(0, status: "completed"),
            Row(0, status: "incomplete"), Row(0, status: "cancelled") }.AsQueryable();
        var query = EfSubmittedRunDiscovery.Candidates(rows, 1);
        project.ArchivedAt = DateTime.UtcNow;
        Assert.That(query, Is.Empty);
        project.ArchivedAt = null;
        Assert.That(query.Single(), Is.EqualTo(new EfSubmittedRunDiscovery.CandidateRow("owner", project.ProjectId, first.RunId)));
        Assert.That(EfSubmittedRunDiscovery.Candidates(rows, 100).Count(), Is.EqualTo(2));
    }
}
