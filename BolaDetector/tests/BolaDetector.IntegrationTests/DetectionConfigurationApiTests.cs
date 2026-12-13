using System.Net;
using System.Text;
using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;
using static BolaDetector.IntegrationTests.AuthorizationModelApiTests;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed partial class DetectionConfigurationApiTests
{
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid OtherProject = Guid.NewGuid();
    private const string Owner = "configuration-owner";
    private static readonly string Route = $"/api/projects/{Project:D}/detection-configurations";
    private static readonly DateTime Timestamp = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    internal const string Specification = """
        {"openapi":"3.0.3","info":{"title":"Fixture","version":"1.0"},"paths":{"/documents/{id}":{"get":{
        "operationId":"read","parameters":[{"name":"id","in":"path","required":true,"schema":{"type":"string"}}],
        "responses":{"200":{"description":"OK"}}}}}}
        """;

    internal const string Mapping = """
        {"version":1,"resources":[{"resourceKey":"/documents","resourceType":"document"}],"relationships":[],
        "operations":[{"operationKey":"GET /documents/{id}","meaning":"Read","targetResourceKey":"/documents",
        "authorizationResourceKey":"/documents","rule":{"resourceType":"document","action":"read"},
        "identifiers":[{"parameterName":"id","location":"path","resourceKey":"/documents","role":"Target"}]}]}
        """;

    [Test]
    public async Task ConfigurationUseCaseRejectsInvalidScopeBeforeAccessingDependencies()
    {
        var store = new Store();
        await using var app = Factory(store);
        using var scope = app.Services.CreateScope();
        var configurations = scope.ServiceProvider.GetRequiredService<ManageDetectionConfigurations>();
        var input = new ConfigurationInput(1, 1, null, Json);

        foreach (var (owner, project) in new[] { (" ", Project), (Owner, Guid.Empty) })
        {
            Assert.ThrowsAsync<ArgumentException>(() => configurations.SubmitAsync(owner, project, input, true, default));
            Assert.ThrowsAsync<ArgumentException>(() => configurations.ListAsync(owner, project, null, 1, default));
        }

        Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => configurations.ListAsync(Owner, Project, 0, 1, default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAsync<OperationCanceledException>(() => configurations.ListAsync(Owner, Project, null, 1, cancelled.Token));
        Assert.That(store.ReadCalls, Is.Zero);
        Assert.That(store.Rows, Is.Empty);
    }

    [Test]
    public async Task VersionReferencesDryRunPaginationAndArchivedReadsArePreserved()
    {
        var store = new Store();
        await using var app = Factory(store);
        using var browser = Browser(app);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var dryRun = await SubmitAsync(browser, Route + "/validate", Input(Json));
        Assert.That(await dryRun.Content.ReadAsStringAsync(), Is.EqualTo("{\"valid\":true}"));
        Assert.That(store.Rows, Is.Empty);
        using var created = await SubmitAsync(browser, Route, Input(Json));
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(created.Headers.Location?.OriginalString, Is.EqualTo(Route + "/1"));
        Assert.That(created.Headers.CacheControl?.NoStore, Is.True);
        using var duplicate = await SubmitAsync(browser, Route, Input(Json));
        Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var distinct = await SubmitAsync(browser, Route, Input(Json, model: 2));
        Assert.That(distinct.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var list = await browser.GetAsync(Route + "?limit=1");
        using var page = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.That(page.RootElement.GetProperty("nextBeforeVersion").GetUInt32(), Is.EqualTo(2));
        Assert.That(page.RootElement.GetProperty("items")[0].TryGetProperty("configuration", out _), Is.False);
        store.Archived = true;
        using var archived = await SubmitAsync(browser, Route + "/validate", Input(Json));
        await ProjectReadTests.AssertProblemAsync(archived, 409, "project_archived");
        using var read = await browser.GetAsync(created.Headers.Location);
        using var detail = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
        Assert.That(detail.RootElement.GetProperty("authorizationModelVersion").GetUInt32(), Is.EqualTo(1));
        Assert.That(detail.RootElement.GetProperty("openApiSpecificationVersion").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(detail.RootElement.GetProperty("configuration").TryGetProperty("rules", out _), Is.True);
    }

    [Test]
    public async Task ExactOpenApiMappingAndBothDependencyVersionsAreValidated()
    {
        var store = new Store();
        await using var app = Factory(store);
        using var browser = Browser(app);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var accepted = await SubmitAsync(browser, Route, Input(Mapping, specification: "1"));
        Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.Created), await accepted.Content.ReadAsStringAsync());
        using var distinct = await SubmitAsync(browser, Route, Input(Mapping, specification: "2"));
        Assert.That(distinct.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var missing = await SubmitAsync(browser, Route, Input(Mapping, specification: "3"));
        await ProjectReadTests.AssertProblemAsync(missing, 422, "invalid_version_reference");
        using var otherProject = await SubmitAsync(browser, $"/api/projects/{OtherProject:D}/detection-configurations/validate",
            Input(Mapping, model: 3, specification: "3"));
        Assert.That(otherProject.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var crossProject = await SubmitAsync(browser, Route, Input(Mapping, model: 3, specification: "3"));
        await ProjectReadTests.AssertProblemAsync(crossProject, 422, "invalid_version_reference");
        using var crossProjectItem = await browser.GetAsync($"/api/projects/{OtherProject:D}/detection-configurations/1");
        await ProjectReadTests.AssertProblemAsync(crossProjectItem, 404, "version_not_found");
        using var incompatible = await SubmitAsync(browser, Route,
            Input(Mapping.Replace("GET /documents/{id}", "GET /other/{id}", StringComparison.Ordinal), specification: "1"));
        await ProjectReadTests.AssertProblemAsync(incompatible, 422, "invalid_document");
        Assert.That(store.Rows, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task RejectedInputDoesNotWriteAndUnsafeHistoricalDetailsAreHidden()
    {
        var store = new Store();
        store.Rows.Add(new(new(Project, 1, 1, 1, null, Timestamp, "fixture"), "{\"unknown\":1}"));
        await using var app = Factory(store);
        using var browser = Browser(app);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var mismatch = await SubmitAsync(browser, Route,
            Input(Json.Replace("\"member\"", "\"other\"", StringComparison.Ordinal)));
        await ProjectReadTests.AssertProblemAsync(mismatch, 422, "invalid_document");
        using var missing = await SubmitAsync(browser, Route, Input(Json, model: 3));
        await ProjectReadTests.AssertProblemAsync(missing, 422, "invalid_version_reference");
        using var duplicated = await SubmitAsync(browser, Route, Input(Json)[..^1] + ",\"openApiSpecificationVersion\":null}");
        await ProjectReadTests.AssertProblemAsync(duplicated, 400, "invalid_request");
        using var detail = await browser.GetAsync(Route + "/1");
        await ProjectReadTests.AssertProblemAsync(detail, 409, "version_conflict");
        using var page = await browser.GetAsync(Route);
        Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(store.Rows, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task CookieOwnerAndAntiforgeryAreRequired()
    {
        await using var app = Factory(new());
        using var anonymous = Browser(app, null);
        using var owner = Browser(app);
        using var other = Browser(app, "another-owner");
        using var unauthenticated = await anonymous.GetAsync(Route);
        await ProjectReadTests.AssertProblemAsync(unauthenticated, 401, "authentication_required");
        using var inaccessible = await other.GetAsync(Route + "/1");
        await ProjectReadTests.AssertProblemAsync(inaccessible, 404, "project_not_found");
        using var missingToken = await SubmitAsync(owner, Route, Input(Json));
        await ProjectReadTests.AssertProblemAsync(missingToken, 400, "invalid_antiforgery");
    }

    [TestCase("schemaVersion", "2", 422, "invalid_document")]
    [TestCase("authorizationModelVersion", "0", 400, "invalid_request")]
    [TestCase("openApiSpecificationVersion", "0", 400, "invalid_request")]
    [TestCase("configuration", "[]", 400, "invalid_request")]
    public async Task WrongSchemesReferencesAndRootTypesAreRejected(string field, string value, int status, string code)
    {
        var store = new Store();
        await using var app = Factory(store);
        using var browser = Browser(app);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        var body = System.Text.Json.Nodes.JsonNode.Parse(Input(Json))!.AsObject();
        body[field] = System.Text.Json.Nodes.JsonNode.Parse(value);
        using var response = await SubmitAsync(browser, Route, body.ToJsonString());
        await ProjectReadTests.AssertProblemAsync(response, status, code);
        Assert.That(store.Rows, Is.Empty);
    }

    [Test]
    public async Task PersistenceErrorsAreSanitizedAndHttpIsRejected()
    {
        await using var app = Factory(new() { FailWrites = true });
        using var browser = Browser(app);
        using var http = await browser.GetAsync(new Uri("http://localhost" + Route));
        Assert.That(http.IsSuccessStatusCode, Is.False);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var failure = await SubmitAsync(browser, Route, Input(Json));
        await ProjectReadTests.AssertProblemAsync(failure, 503, "platform_unavailable");
        Assert.That(await failure.Content.ReadAsStringAsync(), Does.Not.Contain("synthetic provider detail"));
    }

    private static string Input(string configuration, uint model = 1, string specification = "null") =>
        $$"""{"schemaVersion":1,"authorizationModelVersion":{{model}},"openApiSpecificationVersion":{{specification}},"configuration":{{configuration}}}""";

    private static WebApplicationFactory<Program> Factory(Store store) =>
        RegistrationTests.CreatePlatformFactory("Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1",
            configure: services =>
            {
                services.Configure<IdentityOptions>(options => options.ClaimsIdentity.UserIdClaimType = CurrentUserTests.IdClaim);
                services.RemoveAll<IAuthorizationModelStore>();
                services.RemoveAll<IOpenApiSpecificationStore>();
                services.RemoveAll<IDetectionConfigurationStore>();
                services.RemoveAll<IProjectAccessReader>();
                services.RemoveAll<IManagedProjectReader>();
                services.AddSingleton<IAuthorizationModelStore>(store);
                services.AddSingleton<IOpenApiSpecificationStore>(store);
                services.AddSingleton<IDetectionConfigurationStore>(store);
                services.AddSingleton<IProjectAccessReader>(store);
                services.AddSingleton<IManagedProjectReader>(store);
            });

    private static HttpClient Browser(WebApplicationFactory<Program> app, string? owner = Owner)
    {
        var browser = app.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        if (owner is not null)
            browser.DefaultRequestHeaders.Add("Cookie", CurrentUserTests.Ticket(app, owner));
        return browser;
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PlansPinnedVersionAndOnlyFreshClaimReachesCompletionGate(bool mapped)
    {
        var store = new Store();
        uint? specification = mapped ? 1u : null;
        store.Rows.Add(new(new(Project, 1, 1, 2, specification, Timestamp, "fixture"), mapped ? Mapping : Json));
        store.Rows.Add(new(new(Project, 2, 1, 1, null, Timestamp, "later"), "{}"));
        var runs = new Runs(2, specification);
        await using var app = Factory(store).WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IDetectionRunReader>(runs);
            services.AddSingleton<IDetectionRunLifecycleStore>(runs);
        }));
        using var scope = app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PrepareManagedDetectionRun>();
        var preview = await service.PlanAsync(Owner, Project, runs.Id, default);
        Assert.That(preview.Plan, Is.EqualTo(new OfflineRunPlan(1, 2, specification, 1)));
        Assert.That(runs.Claims, Is.Zero);
        runs.Archived = true;
        var archived = await service.PrepareAndClaimAsync(Owner, Project, runs.Id, default);
        Assert.That(archived.Claim, Is.EqualTo(RunLifecycleOutcome.ProjectArchived));
        runs.Archived = false;
        var first = await service.PrepareAndClaimAsync(Owner, Project, runs.Id, default);
        Assert.That(first.Execution, Is.EqualTo(ManagedExecutionStatus.CompletionDeferred));
        var duplicate = await service.PrepareAndClaimAsync(Owner, Project, runs.Id, default);
        Assert.That(duplicate.Execution, Is.EqualTo(ManagedExecutionStatus.ClaimRejected));
        Assert.That(duplicate.Claim, Is.EqualTo(RunLifecycleOutcome.AlreadyClaimed));
        Assert.That(runs.State.Status, Is.EqualTo("running"));
    }

    [TestCase("configuration", PreparationStatus.DependencyMissing)]
    [TestCase("model", PreparationStatus.DependencyMissing)]
    [TestCase("specification", PreparationStatus.DependencyMissing)]
    [TestCase("modelMismatch", PreparationStatus.Invalid)]
    [TestCase("mappingMismatch", PreparationStatus.Invalid)]
    [TestCase("invalid", PreparationStatus.Invalid)]
    [TestCase("owner", PreparationStatus.Missing)]
    public async Task RejectsUnresolvedInputsWithoutClaim(string mode, PreparationStatus expected)
    {
        var store = new Store();
        uint model = mode == "model" ? 3u : 1u;
        uint? spec = mode == "specification" ? 3u : null;
        var runs = new Runs(model, spec);
        if (mode != "configuration")
            store.Rows.Add(new(new(Project, 1, 1, mode == "modelMismatch" ? 2u : model,
                mode == "mappingMismatch" ? 1u : spec, Timestamp, "fixture"),
                mode == "invalid" ? "sensitive" : spec == null ? Json : Mapping));
        await using var app = Factory(store).WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IDetectionRunReader>(runs);
            services.AddSingleton<IDetectionRunLifecycleStore>(runs);
        }));
        using var scope = app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PrepareManagedDetectionRun>();
        var result = await service.PrepareAndClaimAsync(mode == "owner" ? "other" : Owner, Project, runs.Id, default);
        Assert.That(result, Is.EqualTo(new ManagedPreparation(expected)));
        Assert.That(runs.Claims, Is.Zero);
    }

    [TestCase("ready", 2, 1)]
    [TestCase("lost", 0, 0)]
    [TestCase("archived", 1, 0)]
    public async Task DispatchRequiresReadinessAndOneFreshClaim(string mode, int claims, int dispatches)
    {
        var store = new Store();
        store.Rows.Add(new(new(Project, 1, 1, 1, null, Timestamp, "fixture"), Json));
        var runs = new Runs(1, null) { Archived = mode == "archived", SynchronizeClaims = mode == "ready" };
        var dispatcher = new Dispatcher(mode);
        await using var app = Factory(store).WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IDetectionRunReader>(runs);
            services.AddSingleton<IDetectionRunLifecycleStore>(runs);
            services.AddSingleton<IManagedRunDispatcher>(dispatcher);
            services.AddScoped<IManagedRunCoordinator, CoordinateManagedRun>();
        }));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var candidate = new SubmittedRunCandidate(Owner, Project, runs.Id);
        async Task ProcessAsync()
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IManagedRunCoordinator>().ProcessAsync(candidate, timeout.Token);
        }
        if (mode == "ready")
            await Task.WhenAll(ProcessAsync(), ProcessAsync());
        else
            await ProcessAsync();
        Assert.That(runs.Claims, Is.EqualTo(claims));
        Assert.That(dispatcher.Count, Is.EqualTo(dispatches));
        Assert.That(runs.State.Status, Is.EqualTo(dispatches == 1 ? "incomplete" : "submitted"));
    }

    [TestCase("shutdown", ExecutionCause.HostShutdown, TerminalRecording.Recorded, "incomplete")]
    [TestCase("cancel", ExecutionCause.UserCancellationConfirmed, TerminalRecording.Recorded, "cancelled")]
    [TestCase("interrupt", ExecutionCause.Interrupted, TerminalRecording.Recorded, "incomplete")]
    [TestCase("exception", ExecutionCause.Failed, TerminalRecording.Recorded, "failed")]
    [TestCase("missing", ExecutionCause.OutcomeMissing, TerminalRecording.Recorded, "incomplete")]
    [TestCase("write", ExecutionCause.Failed, TerminalRecording.PersistenceUncertain, "running")]
    [TestCase("deadline", ExecutionCause.Failed, TerminalRecording.PersistenceUncertain, "running")]
    [TestCase("conflict", ExecutionCause.Failed, TerminalRecording.Conflict, "running")]
    [TestCase("claim", ExecutionCause.ClaimUncertain, TerminalRecording.NotAttempted, "submitted")]
    [TestCase("invalid", ExecutionCause.PreparationRejected, TerminalRecording.NotAttempted, "submitted")]
    public async Task ManagedProcessingRecordsOnlyConfirmedOutcomes(string mode, ExecutionCause cause,
        TerminalRecording recording, string expected)
    {
        var store = new Store();
        store.Rows.Add(new(new(Project, 1, 1, 1, null, Timestamp, "fixture"), mode == "invalid" ? "{}" : Json));
        using var shutdown = new CancellationTokenSource();
        var clock = new CleanupClock();
        var runs = new Runs(1, null) { Mode = mode, Clock = clock };
        var dispatcher = new OutcomeDispatcher(mode, shutdown);
        await using var app = Factory(store).WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IDetectionRunReader>(runs);
            services.AddSingleton<IDetectionRunLifecycleStore>(runs);
        }));
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var coordinator = new CoordinateManagedRun(services.GetRequiredService<PrepareManagedDetectionRun>(), dispatcher, clock);
        var result = await coordinator.ProcessWithOutcomeAsync(new(Owner, Project, runs.Id), shutdown.Token);
        Assert.That(result, Is.EqualTo(new ManagedProcessingResult(cause, recording)));
        Assert.That(result.ToString(), Does.Not.Contain("sensitive"));
        Assert.That(runs.State.Status, Is.EqualTo(expected));
        Assert.That(runs.State.StartedAt, Is.EqualTo(runs.OriginalStart));
        var claimed = recording != TerminalRecording.NotAttempted;
        Assert.That(dispatcher.Calls, Is.EqualTo(claimed ? 1 : 0));
        Assert.That(runs.TerminalAttempts, Is.EqualTo(claimed ? 1 : 0));
        if (claimed)
        {
            Assert.That(dispatcher.Token, Is.EqualTo(shutdown.Token));
            Assert.That(clock.Delay, Is.EqualTo(TimeSpan.FromSeconds(5)));
            Assert.That(runs.CleanupToken, Is.Not.EqualTo(shutdown.Token));
            Assert.That(runs.CleanupToken.CanBeCanceled, Is.True);
            Assert.That(runs.CleanupToken.IsCancellationRequested, Is.EqualTo(mode == "deadline"));
        }
    }

    private sealed class CleanupClock : TimeProvider
    {
        internal TimeSpan Delay;
        internal Action Expire = null!;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delay = dueTime;
            Expire = () => callback(state);
            return new Timer(callback, state, Timeout.Infinite, Timeout.Infinite);
        }
    }

    private sealed class OutcomeDispatcher(string mode, CancellationTokenSource shutdown) : IManagedRunDispatcher
    {
        internal int Calls;
        internal CancellationToken Token;
        public bool IsReady => true;
        public Task DispatchAsync(SubmittedRunCandidate candidate, OfflineRunPlan plan, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<DispatchOutcome> DispatchWithOutcomeAsync(SubmittedRunCandidate candidate, OfflineRunPlan plan, CancellationToken token)
        {
            Calls++;
            Token = token;
            if (mode == "shutdown")
                shutdown.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(mode switch
            {
                "cancel" => DispatchOutcome.UserCancellationConfirmed,
                "interrupt" => throw new OperationCanceledException("sensitive"),
                "exception" => throw new InvalidOperationException("sensitive"),
                "missing" => DispatchOutcome.OutcomeMissing,
                _ => DispatchOutcome.Failed
            });
        }
    }

    private sealed class Dispatcher(string mode) : IManagedRunDispatcher
    {
        private int checks;
        internal int Count;
        public bool IsReady => mode != "lost" || Interlocked.Increment(ref checks) == 1;

        public Task DispatchAsync(SubmittedRunCandidate candidate, OfflineRunPlan plan, CancellationToken token)
        {
            Assert.That(plan, Is.EqualTo(new OfflineRunPlan(1, 1, null, 1)));
            Interlocked.Increment(ref Count);
            return Task.CompletedTask;
        }
    }

    private sealed class Runs(uint model, uint? spec) : IDetectionRunReader, IDetectionRunLifecycleStore
    {
        private readonly TaskCompletionSource bothReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int waiting;
        internal bool SynchronizeClaims { get; init; }
        internal string? Mode { get; init; }
        internal CleanupClock? Clock { get; init; }
        internal CancellationToken CleanupToken;
        internal int TerminalAttempts;
        internal DateTime? OriginalStart;
        internal Guid Id { get; } = Guid.NewGuid();
        internal bool Archived { get; set; }
        internal int Claims { get; private set; }
        internal ManagedRunState State { get; private set; } = new("managed", "submitted", Timestamp, null, null);

        // Simulate concurrent callers that all observed submitted before the atomic claim.
        public Task<SubmittedDetectionRun?> FindAsync(string owner, Guid project, Guid run, CancellationToken token) =>
            Task.FromResult<SubmittedDetectionRun?>(owner == Owner && project == Project && run == Id
                ? new(project, run, "managed", "submitted", 1, model, spec, Timestamp, null, null) : null);

        public Task<IReadOnlyList<SubmittedDetectionRun>> ListAsync(string owner, Guid project,
            DetectionRunQuery query, CancellationToken token) => throw new NotSupportedException();

        public async Task<RunLifecycleResult> ApplyAsync(Guid project, Guid run, ManagedRunDecision decision, CancellationToken token)
        {
            if (SynchronizeClaims && decision == ManagedRunDecision.Claim)
            {
                if (Interlocked.Increment(ref waiting) == 2)
                    bothReady.TrySetResult();
                await bothReady.Task.WaitAsync(token);
            }
            lock (bothReady)
            {
                if (decision == ManagedRunDecision.Claim)
                {
                    Claims++;
                    if (Mode == "claim")
                        throw new DbUpdateException("sensitive");
                }
                else
                {
                    TerminalAttempts++;
                    CleanupToken = token;
                    if (Mode == "deadline")
                        Clock!.Expire();
                    token.ThrowIfCancellationRequested();
                    if (Mode == "write")
                        throw new DbUpdateException("sensitive");
                    if (Mode == "conflict")
                        return new(RunLifecycleOutcome.StateConflict);
                }
                var transition = ManagedRunLifecycle.Decide(State, decision, Archived, DateTimeOffset.UtcNow);
                State = transition.State;
                if (decision == ManagedRunDecision.Claim && transition.Outcome == RunLifecycleOutcome.Transitioned)
                    OriginalStart = State.StartedAt;
                return new(transition.Outcome, State, 1);
            }
        }
    }

    private sealed partial class Store : IDetectionConfigurationStore, IAuthorizationModelStore, IOpenApiSpecificationStore,
        IProjectAccessReader, IManagedProjectReader
    {
        internal List<StoredConfiguration> Rows { get; } = [];
        internal int ReadCalls { get; private set; }
        internal bool Archived { get; set; }
        internal bool FailWrites { get; init; }

        public Task<ConfigurationWriteResult> AppendAsync(string owner, Guid project, PreparedManagedConfiguration prepared, CancellationToken token)
        {
            Assert.That((owner, project), Is.EqualTo((Owner, Project)));
            if (FailWrites)
                return Task.FromException<ConfigurationWriteResult>(new DbUpdateException("synthetic provider detail"));
            var input = prepared.Input;
            var digest = Convert.ToHexString(prepared.Digest.AsSpan()).ToLowerInvariant();
            if (Rows.SingleOrDefault(row => row.Version.ContentSha256 == digest) is { } same)
                return Task.FromResult(new ConfigurationWriteResult(ConfigurationWriteStatus.Existing, same.Version));
            var version = new ConfigurationVersion(project, (uint)Rows.Count + 1, input.SchemaVersion, input.AuthorizationModelVersion,
                input.OpenApiSpecificationVersion, Timestamp, digest);
            Rows.Add(new(version, input.Json));
            return Task.FromResult(new ConfigurationWriteResult(ConfigurationWriteStatus.Created, version));
        }

        public Task<StoredConfiguration?> ReadAsync(string owner, Guid project, uint version, CancellationToken token) =>
            Task.FromResult(Rows.SingleOrDefault(row => owner == Owner && row.Version.ProjectId == project && row.Version.Version == version));
        public Task<IReadOnlyList<ConfigurationVersion>> ReadVersionsAsync(string owner, Guid project, uint? before, int take, CancellationToken token)
        {
            ReadCalls++;
            return Task.FromResult<IReadOnlyList<ConfigurationVersion>>(Rows.Select(row => row.Version)
                .Where(row => owner == Owner && row.ProjectId == project && (before == null || row.Version < before))
                .OrderByDescending(row => row.Version).Take(take).ToArray());
        }
        public Task<ProjectAccessMetadata?> FindOwnedAsync(string owner, Guid project, CancellationToken token) =>
            Task.FromResult(owner == Owner && (project == Project || project == OtherProject)
                ? new ProjectAccessMetadata(project, Archived) : null);
        public Task<ProjectDetails?> FindDetailsAsync(string owner, Guid project, CancellationToken token) =>
            Task.FromResult(owner == Owner && (project == Project || project == OtherProject)
                ? new ProjectDetails(project, "Fixture", Timestamp, Archived ? Timestamp : null) : null);
        public Task<IReadOnlyList<ProjectDetails>> ReadPageAsync(string owner, ProjectPageQuery query, CancellationToken token) =>
            throw new NotSupportedException();
        Task<StoredAuthorizationModel?> IAuthorizationModelStore.ReadAsync(string owner, Guid project, uint version, CancellationToken token)
        {
            ReadCalls++;
            return Task.FromResult<StoredAuthorizationModel?>(CanReadDependency(owner, project, version)
                ? new(new(project, version, 1, Timestamp, "fixture"), Json) : null);
        }
        public Task<SpecificationContent?> ReadContentAsync(string owner, Guid project, uint version, CancellationToken token) =>
            Task.FromResult<SpecificationContent?>(CanReadDependency(owner, project, version)
                ? new(Encoding.UTF8.GetBytes(Specification), "json") : null);

        private static bool CanReadDependency(string owner, Guid project, uint version) => owner == Owner &&
            ((project == Project && version is 1 or 2) || (project == OtherProject && version == 3));

        Task<IReadOnlyList<ModelVersion>> IAuthorizationModelStore.ReadVersionsAsync(string owner, Guid project, uint? before, int take,
            CancellationToken token) => throw new NotSupportedException();
        Task<IReadOnlyList<SpecificationVersion>> IOpenApiSpecificationStore.ReadVersionsAsync(string owner, Guid project, uint? before, int take,
            CancellationToken token) => throw new NotSupportedException();
        public Task<ModelWriteResult> AppendAsync(string owner, Guid project, PreparedAuthorizationModel model, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<SpecificationUploadResult> AppendAsync(string owner, Guid project, PreparedOpenApiSpecification specification,
            CancellationToken token) => throw new NotSupportedException();
        public Task<SpecificationVersion?> ReadVersionAsync(string owner, Guid project, uint version, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
