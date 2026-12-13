using System.Net;
using System.Net.Http.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Worker;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;
using static BolaDetector.IntegrationTests.AuthorizationModelApiTests;

namespace BolaDetector.IntegrationTests;

public sealed partial class DetectionConfigurationApiTests
{
    private static readonly string RunsRoute = $"/api/projects/{Project:D}/detection-runs";

    private static WebApplicationFactory<Program> ManagementApi(Store store) =>
        Factory(store).WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IDetectionRunSubmissionStore>(store);
            services.AddSingleton<IDetectionRunReader>(store);
            services.AddSingleton<IOwnedRunCancellationStore>(store);
            services.AddSingleton<IProjectLifecyclePersistence>(store);
        }));

    private static ServiceProvider WorkerServices(Store store, IManagedRunDispatcher? dispatcher = null, TimeProvider? clock = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        Worker.Program.Configure(services, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Server=127.0.0.1;Port=1;Database=bola"
        }).Build());
        services.AddSingleton<ISubmittedRunDiscovery>(store);
        services.AddSingleton<IDetectionRunReader>(store);
        services.AddSingleton<IDetectionRunLifecycleStore>(store);
        services.AddSingleton<IInterruptedRunStore>(store);
        services.AddSingleton<IDetectionConfigurationStore>(store);
        services.AddSingleton<IAuthorizationModelStore>(store);
        services.AddSingleton<IOpenApiSpecificationStore>(store);
        if (dispatcher != null)
            services.AddSingleton(dispatcher);
        if (clock != null)
            services.AddSingleton(clock);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static async Task<SubmittedDetectionRun> SubmitPinnedAsync(HttpClient client)
    {
        await SessionTests.RefreshAntiforgeryAsync(client);
        using var mapped = await SubmitAsync(client, Route, Input(Mapping, model: 2, specification: "1"));
        using var later = await SubmitAsync(client, Route, Input(Json));
        Assert.That(mapped.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(later.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var response = await client.PostAsJsonAsync(RunsRoute, new { configurationVersion = 1 });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        var row = (await response.Content.ReadFromJsonAsync<SubmittedDetectionRun>())!;
        Assert.That(row, Is.EqualTo(new SubmittedDetectionRun(Project, row.RunId, "managed", "submitted",
            1, 2, 1, row.CreatedAt, null, null)));
        Assert.That(row.CreatedAt.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(row.CreatedAt.Ticks % TimeSpan.TicksPerMicrosecond, Is.Zero);
        Assert.That(response.Headers.Location?.OriginalString, Is.EqualTo($"{RunsRoute}/{row.RunId:D}"));
        Assert.That(await client.GetFromJsonAsync<SubmittedDetectionRun>(response.Headers.Location), Is.EqualTo(row));
        return row;
    }

    private sealed record Page(SubmittedDetectionRun[] Items);

    private static async Task<SubmittedDetectionRun> AssertVisibleAsync(HttpClient client, SubmittedDetectionRun original,
        string status)
    {
        using var detail = await client.GetAsync($"{RunsRoute}/{original.RunId}");
        Assert.That(detail.Headers.CacheControl?.NoStore, Is.True);
        var value = (await detail.Content.ReadFromJsonAsync<SubmittedDetectionRun>())!;
        Assert.That(value, Is.EqualTo(original with { Status = status, StartedAt = value.StartedAt, FinishedAt = value.FinishedAt }));
        using var list = await client.GetAsync($"{RunsRoute}?status={status}&configurationVersion=1");
        Assert.That(list.Headers.CacheControl?.NoStore, Is.True);
        Assert.That((await list.Content.ReadFromJsonAsync<Page>())!.Items, Is.EqualTo(new[] { value }));
        if (status != "submitted")
            Assert.That((await client.GetFromJsonAsync<Page>($"{RunsRoute}?status=submitted"))!.Items, Is.Empty);
        return value;
    }

    [Test]
    public async Task PublicHistoryTracksDiscoveryAcrossArchiveRestoreAndCancellation()
    {
        var store = new Store();
        await using var app = ManagementApi(store);
        using var owner = Browser(app);
        using var other = Browser(app, "foreign-owner");
        var row = await SubmitPinnedAsync(owner);
        var path = $"{RunsRoute}/{row.RunId}";
        using var foreign = await other.GetAsync(path);
        await ProjectReadTests.AssertProblemAsync(foreign, 404, "project_not_found");
        await using var worker = WorkerServices(store);
        await using var scope = worker.CreateAsyncScope();
        var discovery = scope.ServiceProvider.GetRequiredService<ISubmittedRunDiscovery>();
        var candidate = new SubmittedRunCandidate(Owner, Project, row.RunId);
        Assert.That(await discovery.DiscoverAsync(1, default), Is.EqualTo(new[] { candidate }));
        Assert.That(await AssertVisibleAsync(owner, row, "submitted"), Is.EqualTo(row));

        async Task ChangeAsync(string action)
        {
            using var change = await owner.PostAsync($"/api/projects/{Project}/{action}", null);
            Assert.That(change.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        await ChangeAsync("archive");
        Assert.That(await discovery.DiscoverAsync(1, default), Is.Empty);
        Assert.That(await AssertVisibleAsync(owner, row, "submitted"), Is.EqualTo(row));
        var lifecycle = scope.ServiceProvider.GetRequiredService<ManageDetectionRunLifecycle>();
        Assert.That((await lifecycle.ClaimAsync(Project, row.RunId, default)).Outcome, Is.EqualTo(RunLifecycleOutcome.ProjectArchived));
        using var blocked = await owner.PostAsJsonAsync(RunsRoute, new { configurationVersion = 1 });
        await ProjectReadTests.AssertProblemAsync(blocked, 409, "project_archived");
        await ChangeAsync("restore");
        Assert.That(await discovery.DiscoverAsync(1, default), Is.EqualTo(new[] { candidate }));
        using var cancelled = await owner.PostAsync(path + "/cancel", null);
        Assert.That(cancelled.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var saved = await AssertVisibleAsync(owner, row, "cancelled");
        Assert.That(saved.StartedAt, Is.Null);
        Assert.That(saved.FinishedAt, Is.GreaterThanOrEqualTo(row.CreatedAt));
        Assert.That(await cancelled.Content.ReadFromJsonAsync<SubmittedDetectionRun>(), Is.EqualTo(saved));
        Assert.That(await discovery.DiscoverAsync(1, default), Is.Empty);
        await ChangeAsync("archive");
        using var repeated = await owner.PostAsync(path + "/cancel", null);
        Assert.That(await repeated.Content.ReadFromJsonAsync<SubmittedDetectionRun>(), Is.EqualTo(saved));
        await ChangeAsync("restore");
        Assert.That(await discovery.DiscoverAsync(1, default), Is.Empty);
        Assert.That(await AssertVisibleAsync(owner, row, "cancelled"), Is.EqualTo(saved));
    }

    [Test]
    public async Task ProductionWorkerPollLeavesSubmittedAndRunningHistoryUntouched()
    {
        var store = new Store();
        await using var app = ManagementApi(store);
        using var owner = Browser(app);
        var row = await SubmitPinnedAsync(owner);
        using var second = await owner.PostAsJsonAsync(RunsRoute, new { configurationVersion = 1 });
        var running = (await second.Content.ReadFromJsonAsync<SubmittedDetectionRun>())!;
        await store.ApplyAsync(Project, running.RunId, ManagedRunDecision.Claim, default);
        var before = await store.FindAsync(Owner, Project, running.RunId, default);
        var clock = new PollClock();
        await using var provider = WorkerServices(store, clock: clock);
        var service = provider.GetRequiredService<IHostedService>();
        var reads = store.ReadCalls;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await service.StartAsync(deadline.Token);
        try
        {
            await clock.PollFinished.Task.WaitAsync(deadline.Token);
        }
        finally
        {
            await service.StopAsync(deadline.Token);
        }
        Assert.That(store.Discoveries, Is.EqualTo(1));
        Assert.That(store.ReadCalls, Is.EqualTo(reads));
        Assert.That(store.Claims, Is.EqualTo(1));
        Assert.That(await AssertVisibleAsync(owner, row, "submitted"), Is.EqualTo(row));
        Assert.That(await owner.GetFromJsonAsync<SubmittedDetectionRun>($"{RunsRoute}/{running.RunId}"), Is.EqualTo(before));
    }

    private sealed class PollClock : TimeProvider
    {
        internal readonly TaskCompletionSource PollFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            PollFinished.TrySetResult();
            return new Timer(callback, state, Timeout.Infinite, Timeout.Infinite);
        }
    }

    [TestCase("invalid", ExecutionCause.PreparationRejected)]
    [TestCase("lost", ExecutionCause.Unavailable)]
    public async Task InvalidPinnedInputOrReadinessLossLeavesOriginalSubmission(string mode, ExecutionCause cause)
    {
        var store = new Store();
        await using var app = ManagementApi(store);
        using var owner = Browser(app);
        var row = await SubmitPinnedAsync(owner);
        // Simulate an incompatible stored mapping. The later valid version must never be substituted.
        if (mode == "invalid")
            store.Rows[0] = store.Rows[0] with { Json = Mapping.Replace("GET /documents/{id}", "GET /unknown/{id}") };
        using var stop = new CancellationTokenSource();
        var dispatcher = new AcceptanceDispatcher(mode, stop);
        await using var worker = WorkerServices(store, dispatcher);
        await using var scope = worker.CreateAsyncScope();
        var coordinator = (CoordinateManagedRun)scope.ServiceProvider.GetRequiredService<IManagedRunCoordinator>();
        var reads = store.ReadCalls;
        var result = await coordinator.ProcessWithOutcomeAsync(new(Owner, Project, row.RunId), stop.Token);
        Assert.That(result, Is.EqualTo(new ManagedProcessingResult(cause)));
        Assert.That(store.ReadCalls, Is.GreaterThan(reads));
        Assert.That(dispatcher.Calls, Is.Zero);
        Assert.That(store.Claims, Is.Zero);
        Assert.That(await AssertVisibleAsync(owner, row, "submitted"), Is.EqualTo(row));
    }

    [TestCase("definitive", ExecutionCause.Failed, "failed")]
    [TestCase("unexpected", ExecutionCause.Failed, "failed")]
    [TestCase("shutdown", ExecutionCause.HostShutdown, "incomplete")]
    [TestCase("confirmed", ExecutionCause.UserCancellationConfirmed, "cancelled")]
    [TestCase("missing", ExecutionCause.OutcomeMissing, "incomplete")]
    [TestCase("persistence", ExecutionCause.Failed, "running")]
    public async Task WorkerDecisionMatchesCommittedApiHistory(string mode, ExecutionCause cause, string status)
    {
        var store = new Store { RejectTerminalWrite = mode == "persistence" };
        await using var app = ManagementApi(store);
        using var owner = Browser(app);
        var row = await SubmitPinnedAsync(owner);
        using var stop = new CancellationTokenSource();
        var dispatcher = new AcceptanceDispatcher(mode, stop);
        await using var worker = WorkerServices(store, dispatcher);
        await using var scope = worker.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var discovery = services.GetRequiredService<ISubmittedRunDiscovery>();
        var candidate = (await discovery.DiscoverAsync(1, default)).Single();
        var coordinator = (CoordinateManagedRun)services.GetRequiredService<IManagedRunCoordinator>();
        var result = await coordinator.ProcessWithOutcomeAsync(candidate, stop.Token);
        Assert.That(result, Is.EqualTo(new ManagedProcessingResult(cause,
            mode == "persistence" ? TerminalRecording.PersistenceUncertain : TerminalRecording.Recorded)));
        Assert.That(dispatcher.Plan, Is.EqualTo(new OfflineRunPlan(1, 2, 1, 1)));
        var saved = await AssertVisibleAsync(owner, row, status);
        Assert.That(saved.StartedAt, Is.GreaterThanOrEqualTo(row.CreatedAt));
        if (mode == "persistence")
        {
            Assert.That(saved.FinishedAt, Is.Null);
            using var conflict = await owner.PostAsync($"{RunsRoute}/{row.RunId}/cancel", null);
            await ProjectReadTests.AssertProblemAsync(conflict, 409, "cancellation_unavailable");
            store.RejectTerminalWrite = false;
            var admin = services.GetRequiredService<ReconcileInterruptedRun>();
            var start = saved.StartedAt!.Value;
            Task<RunLifecycleResult> Reconcile(DateTime expected) =>
                admin.ExecuteAsync(Project, row.RunId, expected, ExecutionHandoff.PreviousExecutionStopped, default);
            Assert.That((await Reconcile(start.AddSeconds(-1))).Outcome, Is.EqualTo(RunLifecycleOutcome.StateConflict));
            Assert.That(await AssertVisibleAsync(owner, row, "running"), Is.EqualTo(saved));
            Assert.That((await Reconcile(start)).Outcome, Is.EqualTo(RunLifecycleOutcome.Transitioned));
            Assert.That((await Reconcile(start)).Outcome, Is.EqualTo(RunLifecycleOutcome.Repeated));
            saved = await AssertVisibleAsync(owner, row, "incomplete");
            Assert.That(saved.StartedAt, Is.EqualTo(start));
        }
        Assert.That(saved.FinishedAt, Is.GreaterThanOrEqualTo(saved.StartedAt!.Value));
        Assert.That(await discovery.DiscoverAsync(1, default), Is.Empty);
        await coordinator.ProcessAsync(candidate, default);
        Assert.That(dispatcher.Calls, Is.EqualTo(1));
        Assert.That(store.Claims, Is.EqualTo(1));
        Assert.That(await AssertVisibleAsync(owner, row, saved.Status), Is.EqualTo(saved));
    }

    private sealed class AcceptanceDispatcher(string mode, CancellationTokenSource stop) : IManagedRunDispatcher
    {
        internal int Calls;
        internal OfflineRunPlan? Plan;
        private int checks;
        public bool IsReady => mode != "lost" || ++checks == 1;

        public Task DispatchAsync(SubmittedRunCandidate candidate, OfflineRunPlan plan, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<DispatchOutcome> DispatchWithOutcomeAsync(SubmittedRunCandidate candidate, OfflineRunPlan plan, CancellationToken token)
        {
            Calls++;
            Plan = plan;
            if (mode == "shutdown")
                stop.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(mode switch
            {
                "confirmed" => DispatchOutcome.UserCancellationConfirmed,
                "unexpected" => throw new InvalidOperationException("fixture-sensitive"),
                "missing" => DispatchOutcome.OutcomeMissing,
                _ => DispatchOutcome.Failed
            });
        }
    }
}
