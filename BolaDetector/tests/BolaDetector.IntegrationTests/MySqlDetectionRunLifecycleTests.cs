using System.Data.Common;
using System.Net;
using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public sealed partial class MySqlPersistenceTests
{
    [TestCase("claim", "claim", "Transitioned", "AlreadyClaimed", "running")]
    [TestCase("archive", "claim", "Updated", "ProjectArchived", "submitted")]
    [TestCase("claim", "archive", "Transitioned", "Updated", "running")]
    [TestCase("queued-cancel", "claim", "Transitioned", "InvalidTransition", "cancelled")]
    [TestCase("queued-cancel", "queued-cancel", "Transitioned", "Repeated", "cancelled")]
    [TestCase("claim", "queued-cancel", "Transitioned", "StateConflict", "running")]
    [TestCase("fail", "incomplete", "Transitioned", "StateConflict", "failed")]
    [TestCase("fail", "reconcile", "Transitioned", "StateConflict", "failed")]
    [TestCase("reconcile", "fail", "Transitioned", "StateConflict", "incomplete")]
    [TestCase("claim", "interrupt", "Transitioned", "interrupted", "running")]
    public async Task LifecycleSerializesAndPreservesRunMetadata(string firstOperation, string secondOperation,
        string firstExpected, string secondExpected, string expectedStatus)
    {
        var supplied = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied))
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION for run lifecycle verification.");

        var settings = new MySqlConnectionStringBuilder(supplied) { GuidFormat = MySqlGuidFormat.None };
        Assert.That((settings.Server, (int)settings.Port, settings.Database, settings.UserID),
            Is.EqualTo(("127.0.0.1", 3310, "bola", "bola")));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = timeout.Token;
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        var baseline = await SnapshotDatabaseAsync(connection, token);
        IDbContextFactory<BolaDbContext> factory = new CoordinationContexts(settings.ConnectionString);
        var owner = "lifecycle-" + Guid.NewGuid().ToString("N");
        var project = Guid.NewGuid();
        var projectKey = project.ToByteArray(bigEndian: true);
        await using (var fixture = await factory.CreateDbContextAsync(token))
        {
            Assert.That(await fixture.Users.AnyAsync(row => row.Id == owner, token), Is.False);
            fixture.Users.Add(new IdentityUser(owner) { Id = owner, NormalizedUserName = owner.ToUpperInvariant() });
            await fixture.SaveChangesAsync(token);
        }

        try
        {
            var projects = new EfProjectPersistence(factory);
            await projects.CreateAsync(owner, project, "Lifecycle fixture", Timestamp, token);
            await projects.AppendVersionsAsync(owner, project, new(1, null, [], 1, "{\"fixtureModel\":true}", 1,
                "{\"fixtureVersion\":1}", Timestamp), token);
            var history = EmptyReport("lifecycle-history");
            var analysis = EmptyReport("lifecycle-analysis") with { RunKind = "analysis" };
            var reports = new EfPreparedReportPersistence(factory, new ValidateRecordedEvidenceArtifact());
            Assert.That((await reports.AppendAsync(owner, project, history, token)).Status, Is.EqualTo(ReportReceiptStatus.Created));
            Assert.That((await reports.AppendAsync(owner, project, analysis, token)).Status, Is.EqualTo(ReportReceiptStatus.Created));
            var submitted = await new SubmitDetectionRun(new EfDetectionRunSubmissionStore(factory), new CoordinationClock(Timestamp))
                .ExecuteAsync(owner, project, 1, token);
            var run = submitted.Run!;
            async Task AssertDiscoveryAsync(bool eligible)
            {
                await using var context = await factory.CreateDbContextAsync(token);
                var scoped = context.Set<DetectionRunEntity>().AsNoTracking().Where(row => row.ProjectId == projectKey);
                var candidates = await EfSubmittedRunDiscovery.Candidates(scoped, 2).ToListAsync(token);
                Assert.That(candidates.Select(row => (row.Owner, new Guid(row.Project, true), new Guid(row.Run, true))),
                    Is.EqualTo(eligible ? new[] { (owner, project, run.RunId) } : Array.Empty<(string, Guid, Guid)>()));
            }
            await AssertDiscoveryAsync(true);
            var at = Timestamp.AddSeconds(2);
            var clock = new CoordinationClock(at);
            var store = new EfDetectionRunLifecycleStore(factory, clock);
            var service = new ManageDetectionRunLifecycle(store);
            Assert.That((await store.CancelAsync("other", project, run.RunId, token)).Outcome, Is.EqualTo(RunLifecycleOutcome.Missing));
            Assert.That((await store.CancelAsync(owner, project, history.RunId, token)).Outcome, Is.EqualTo(RunLifecycleOutcome.Missing));
            Assert.That((await store.CancelAsync(owner, project, analysis.RunId, token)).Outcome, Is.EqualTo(RunLifecycleOutcome.Missing));

            Assert.That((await service.ClaimAsync(project, history.RunId, token)).Outcome, Is.EqualTo(RunLifecycleOutcome.Missing));
            Assert.That((await service.ClaimAsync(project, analysis.RunId, token)).Outcome, Is.EqualTo(RunLifecycleOutcome.Missing));
            Assert.That((await service.ClaimAsync(Guid.NewGuid(), run.RunId, token)).Outcome, Is.EqualTo(RunLifecycleOutcome.Missing));
            Assert.That((await service.FinishAsync(project, run.RunId, RunTerminalDecision.Failed, token)).Outcome,
                Is.EqualTo(RunLifecycleOutcome.InvalidTransition));

            var broken = new EfDetectionRunLifecycleStore(new CoordinationContexts(settings.ConnectionString, new ThrowAfterRunUpdate()), clock);
            Assert.ThrowsAsync<InvalidOperationException>(() => broken.ApplyAsync(project, run.RunId, ManagedRunDecision.Claim, token));
            await using (var rolledBack = await factory.CreateDbContextAsync(token))
            {
                Assert.That(await new EfDetectionRunReader(rolledBack).FindAsync(owner, project, run.RunId, token), Is.EqualTo(run));
            }

            if (firstOperation is "fail" or "reconcile")
                Assert.That((await service.ClaimAsync(project, run.RunId, token)).Outcome, Is.EqualTo(RunLifecycleOutcome.Transitioned));
            var firstGate = new ProjectLockGate(pauseAfterLock: true);
            var secondGate = new ProjectLockGate(pauseAfterLock: false);
            using var contender = CancellationTokenSource.CreateLinkedTokenSource(token);
            var first = WriteAsync(firstOperation, new CoordinationContexts(settings.ConnectionString, firstGate), token);
            Task<string>? second = null;
            try
            {
                await firstGate.Locked.Task.WaitAsync(token);
                await AssertProjectRowLockedAsync(connection, projectKey, token);
                second = WriteAsync(secondOperation, new CoordinationContexts(settings.ConnectionString, secondGate), contender.Token);
                Assert.That(await secondGate.Started.Task.WaitAsync(token), Is.Not.SameAs(await firstGate.Started.Task.WaitAsync(token)));
                Assert.That(secondGate.Locked.Task.IsCompleted, Is.False);
                if (secondOperation == "interrupt")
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

            await using var fresh = await factory.CreateDbContextAsync(token);
            var reader = new EfDetectionRunReader(fresh);
            var saved = await reader.FindAsync(owner, project, run.RunId, token);
            Assert.That(saved, Is.EqualTo(run with
            {
                Status = expectedStatus,
                StartedAt = expectedStatus is "running" or "failed" or "incomplete" ? at : null,
                FinishedAt = expectedStatus is "failed" or "cancelled" or "incomplete" ? at : null
            }));

            await AssertDiscoveryAsync(false);
            if (firstOperation == "archive")
            {
                var lifecycle = new EfProjectLifecyclePersistence(factory, clock);
                Assert.That((await lifecycle.RestoreAsync(owner, project, token)).Status, Is.EqualTo(ProjectChangeStatus.Updated));
                await AssertDiscoveryAsync(true);
                Assert.That((await service.ClaimAsync(project, run.RunId, token)).Outcome, Is.EqualTo(RunLifecycleOutcome.Transitioned));
            }
            else if (secondOperation == "archive")
            {
                var finished = await service.AcknowledgeCancellationAsync(project, run.RunId, token);
                Assert.That(finished.Outcome, Is.EqualTo(RunLifecycleOutcome.Transitioned));
                Assert.That(finished.State!.StartedAt, Is.EqualTo(at));
                await VerifyRepeatAsync(ManagedRunDecision.AcknowledgeCancellation, finished.State);
                await using var app = RegistrationTests.CreatePlatformFactory(settings.ConnectionString,
                    configure: services => services.Configure<IdentityOptions>(options => options.ClaimsIdentity.UserIdClaimType = CurrentUserTests.IdClaim));
                using var browser = app.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
                browser.DefaultRequestHeaders.Add("Cookie", CurrentUserTests.Ticket(app, owner));
                using var response = await browser.GetAsync($"/api/projects/{project:D}/detection-runs/{run.RunId:D}", token);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                Assert.That(json.RootElement.GetProperty("status").GetString(), Is.EqualTo("cancelled"));
                Assert.That(json.RootElement.GetProperty("finishedAt").GetDateTime(), Is.EqualTo(at));
                Assert.That(json.RootElement.GetProperty("configurationVersion").GetUInt32(), Is.EqualTo(1));
            }
            else if (expectedStatus == "running")
            {
                Assert.That((await store.ApplyAsync(project, run.RunId, ManagedRunDecision.Complete, token)).Outcome,
                    Is.EqualTo(RunLifecycleOutcome.CompletionDeferred));
                Assert.That(await reader.FindAsync(owner, project, run.RunId, token), Is.EqualTo(saved));
                var reconcile = new ReconcileInterruptedRun(store);
                var start = saved!.StartedAt!.Value;
                var stale = await reconcile.ExecuteAsync(project, run.RunId, start.AddSeconds(-1),
                    ExecutionHandoff.PreviousExecutionStopped, token);
                Assert.That(stale.Outcome, Is.EqualTo(RunLifecycleOutcome.StateConflict));
                var incomplete = await reconcile.ExecuteAsync(project, run.RunId, start, ExecutionHandoff.PreviousExecutionStopped, token);
                Assert.That(incomplete.Outcome, Is.EqualTo(RunLifecycleOutcome.Transitioned));
                Assert.That(incomplete.State!.StartedAt, Is.EqualTo(start));
                var repeat = await reconcile.ExecuteAsync(project, run.RunId, start, ExecutionHandoff.PreviousExecutionStopped, token);
                Assert.That(repeat.Outcome, Is.EqualTo(RunLifecycleOutcome.Repeated));
                await VerifyRepeatAsync(ManagedRunDecision.Incomplete, incomplete.State!);
            }
            else
            {
                var decision = expectedStatus switch
                {
                    "incomplete" => ManagedRunDecision.Incomplete,
                    "failed" => ManagedRunDecision.Fail,
                    _ => ManagedRunDecision.CancelSubmitted
                };
                await VerifyRepeatAsync(decision, new("managed", saved!.Status, saved.CreatedAt, saved.StartedAt, saved.FinishedAt));
            }

            var legacy = await fresh.Set<DetectionRunEntity>().AsNoTracking().Where(row => row.ProjectId == projectKey && row.RunKind != "managed")
                .Select(row => row.Status).ToListAsync(token);
            Assert.That(legacy, Is.EqualTo(new[] { "completed", "completed" }));
            Assert.That(await fresh.Set<DetectionReportEntity>().CountAsync(row => row.ProjectId == projectKey, token), Is.EqualTo(2));

            async Task VerifyRepeatAsync(ManagedRunDecision decision, ManagedRunState expected)
            {
                var later = new EfDetectionRunLifecycleStore(factory, new CoordinationClock(at.AddHours(1)));
                var repeated = await later.ApplyAsync(project, run.RunId, decision, token);
                Assert.That(repeated.Outcome, Is.EqualTo(RunLifecycleOutcome.Repeated));
                Assert.That(repeated.State, Is.EqualTo(expected));
                var persisted = await reader.FindAsync(owner, project, run.RunId, token);
                Assert.That(persisted, Is.EqualTo(run with
                {
                    Status = expected.Status,
                    StartedAt = expected.StartedAt,
                    FinishedAt = expected.FinishedAt
                }));
            }

            async Task<string> WriteAsync(string operation, CoordinationContexts contexts, CancellationToken cancellation)
            {
                if (operation == "archive")
                    return (await new EfProjectLifecyclePersistence(contexts, clock).ArchiveAsync(owner, project, cancellation)).Status.ToString();
                try
                {
                    var decision = operation switch
                    {
                        "fail" => ManagedRunDecision.Fail,
                        "incomplete" => ManagedRunDecision.Incomplete,
                        _ => ManagedRunDecision.Claim
                    };
                    var writer = new EfDetectionRunLifecycleStore(contexts, clock);
                    if (operation == "reconcile")
                        return (await new ReconcileInterruptedRun(writer).ExecuteAsync(project, run.RunId, at,
                            ExecutionHandoff.PreviousExecutionStopped, cancellation)).Outcome.ToString();
                    if (operation == "queued-cancel")
                        return (await writer.CancelAsync(owner, project, run.RunId, cancellation)).Outcome.ToString();
                    return (await writer.ApplyAsync(project, run.RunId, decision, cancellation)).Outcome.ToString();
                }
                catch (OperationCanceledException) when (operation == "interrupt" && cancellation.IsCancellationRequested)
                {
                    return "interrupted";
                }
            }
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await RemoveFixtureAsync(factory, projectKey, owner, cleanup.Token);
            Assert.That(await SnapshotDatabaseAsync(connection, cleanup.Token), Is.EqualTo(baseline));
        }
    }

    private sealed class ThrowAfterRunUpdate : DbCommandInterceptor
    {
        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("detection_runs", StringComparison.Ordinal) && result == 1)
                throw new InvalidOperationException("Synthetic failure after run update and before commit.");
            return ValueTask.FromResult(result);
        }
    }
}
