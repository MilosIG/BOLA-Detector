using System.Net.Http.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public sealed partial class DetectionRunCreationTests
{
    private static SubmittedDetectionRun FixtureRun(string status = "submitted", string kind = "managed") =>
        new(Project, Guid.NewGuid(), kind, status, 2, 1, 4, DateTime.UnixEpoch,
            status == "submitted" ? null : DateTime.UnixEpoch.AddSeconds(1),
            status is "submitted" or "running" ? null : DateTime.UnixEpoch.AddSeconds(2));

    [TestCase(false, "submitted")]
    [TestCase(true, "submitted")]
    [TestCase(true, "cancelled")]
    public async Task CancelIsIdempotentAcrossArchiveAndRestore(bool archived, string status)
    {
        var run = FixtureRun(status);
        var store = new Store { Archived = archived, Runs = { run } };
        await using var app = Factory(store);
        using var browser = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        var path = $"{Route}/{run.RunId}/cancel";
        using var response = await browser.PostAsync(path, null);
        Assert.That((int)response.StatusCode, Is.EqualTo(200));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        var saved = await response.Content.ReadFromJsonAsync<SubmittedDetectionRun>();
        Assert.That(saved, Is.EqualTo(run with { Status = "cancelled", FinishedAt = run.FinishedAt ?? DateTime.UnixEpoch.AddSeconds(3) }));
        store.Archived = false;
        using var repeat = await browser.PostAsync(path, null);
        Assert.That((int)repeat.StatusCode, Is.EqualTo(200));
        Assert.That(await repeat.Content.ReadFromJsonAsync<SubmittedDetectionRun>(), Is.EqualTo(saved));
    }

    [TestCase("running", "cancellation_unavailable")]
    [TestCase("completed", "run_state_conflict")]
    [TestCase("incomplete", "run_state_conflict")]
    [TestCase("failed", "run_state_conflict")]
    public async Task CancelRejectsIncompatibleStates(string status, string code)
    {
        var run = FixtureRun(status);
        var store = new Store { Runs = { run } };
        await using var app = Factory(store);
        using var browser = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var result = await browser.PostAsync($"{Route}/{run.RunId}/cancel", null);
        await ProjectReadTests.AssertProblemAsync(result, 409, code);
        Assert.That(store.Runs.Single(), Is.EqualTo(run));
    }

    [TestCase("historical")]
    [TestCase("analysis")]
    [TestCase("managed")]
    public async Task CancellationDoesNotCrossOwnershipProjectOrKind(string kind)
    {
        var run = FixtureRun(kind: kind);
        var store = new Store { Runs = { run } };
        await using var app = Factory(store);
        using var owner = Browser(app, Owner);
        using var other = Browser(app, "other");
        await SessionTests.RefreshAntiforgeryAsync(owner);
        await SessionTests.RefreshAntiforgeryAsync(other);
        using var foreign = await other.PostAsync($"{Route}/{run.RunId}/cancel", null);
        await ProjectReadTests.AssertProblemAsync(foreign, 404, "project_not_found");
        var project = kind == "managed" ? Sibling : Project;
        using var hidden = await owner.PostAsync($"{RunPath(project)}/{run.RunId}/cancel", null);
        await ProjectReadTests.AssertProblemAsync(hidden, 404, "run_not_found");
        Assert.That(store.Runs.Single(), Is.EqualTo(run));
    }

    [Test]
    public async Task CancelRequiresCookieHttpsAntiforgeryAndEmptyBody()
    {
        var store = new Store();
        await using var app = Factory(store);
        using var anonymous = Browser(app);
        using var owner = Browser(app, Owner);
        var path = $"{Route}/{Guid.NewGuid()}/cancel";
        using var unauthorized = await anonymous.PostAsync(path, null);
        await ProjectReadTests.AssertProblemAsync(unauthorized, 401, "authentication_required");
        using var csrf = await owner.PostAsync(path, null);
        await ProjectReadTests.AssertProblemAsync(csrf, 400, "invalid_antiforgery");
        await SessionTests.RefreshAntiforgeryAsync(owner);
        using var insecure = await owner.PostAsync("http://localhost" + path, null);
        Assert.That(insecure.IsSuccessStatusCode, Is.False);
        using var malformed = await owner.PostAsync($"{Route}/bad/cancel", null);
        await ProjectReadTests.AssertProblemAsync(malformed, 404, "run_not_found");
        using var body = await SendAsync(owner, path, "{}");
        await ProjectReadTests.AssertProblemAsync(body, 400, "invalid_request");
        using var streamed = await owner.PostAsync(path, new UnknownLengthBody());
        await ProjectReadTests.AssertProblemAsync(streamed, 400, "invalid_request");
        Assert.That(store.Calls, Is.Zero);
    }

    [Test]
    public async Task CancelSanitizesFailedCommit()
    {
        await using var app = Factory(new Store { Fail = true });
        using var browser = Browser(app, Owner);
        await SessionTests.RefreshAntiforgeryAsync(browser);
        using var response = await browser.PostAsync($"{Route}/{Guid.NewGuid()}/cancel", null);
        await ProjectReadTests.AssertProblemAsync(response, 503, "platform_unavailable");
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("sensitive"));
    }

    private sealed partial class Store : IOwnedRunCancellationStore
    {
        public Task<RunLifecycleResult> CancelAsync(string owner, Guid project, Guid run, CancellationToken token)
        {
            Calls++;
            if (Fail)
                throw new DbUpdateException("sensitive");
            var row = Visible(owner, project).SingleOrDefault(item => item.RunId == run);
            if (row is null)
                return Task.FromResult(new RunLifecycleResult(RunLifecycleOutcome.Missing));
            var decision = ManagedRunLifecycle.Decide(new(row.Kind, row.Status, row.CreatedAt, row.StartedAt, row.FinishedAt),
                ManagedRunDecision.CancelSubmitted, Archived, DateTimeOffset.UnixEpoch.AddSeconds(3));
            if (decision.Outcome == RunLifecycleOutcome.Transitioned)
                Runs[Runs.IndexOf(row)] = row with { Status = decision.State.Status, FinishedAt = decision.State.FinishedAt };
            return Task.FromResult(new RunLifecycleResult(decision.Outcome, decision.State, row.ConfigurationVersion));
        }
    }
}
