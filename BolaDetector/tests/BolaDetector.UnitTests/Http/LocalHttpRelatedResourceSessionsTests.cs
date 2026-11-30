using System.Net;
using System.Text;
using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class LocalHttpRelatedResourceSessionsTests
{
    private static readonly ResourceIdentity Parent = new(Guid.NewGuid(), RelatedResourceType.Document);
    private static readonly ResourceIdentity Child = new(Guid.NewGuid(), RelatedResourceType.Attachment);
    private static readonly ResourceCreationIntent Intent = new(Guid.NewGuid(), RelatedResourceType.Attachment, Parent, 10);
    private static readonly string ChildPath = $"/documents/attachments/{Child.Id:N}";

    [Test]
    public async Task Create_UsesFixedLoopbackScopedParentAndCreationKey()
    {
        using var client = Client(async (request, token) =>
        {
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.RequestUri!.ToString(), Is.EqualTo($"{DetectionInputPolicy.LocalOrigin}/documents/{Parent.Id:N}/attachments"));
            Assert.That(request.Headers.GetValues("X-Test-User"), Is.EqualTo(new[] { "alice" }));
            Assert.That(request.Headers.GetValues("X-Creation-Key"), Is.EqualTo(new[] { Intent.Key.ToString("N") }));
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.That(json.RootElement.GetProperty("value").GetInt32(), Is.EqualTo(10));
            var response = Response(HttpStatusCode.Created, CreationJson(Intent.Key, Parent.Id, "alice", "org-a", 10));
            response.Headers.Location = new Uri(ChildPath, UriKind.Relative);
            return response;
        });

        var creation = await Session(client).CreateAsync(Intent, CancellationToken.None);

        Assert.That(creation.Outcome, Is.EqualTo(RelatedCreationOutcome.Confirmed));
        Assert.That(creation.State!.Identity, Is.EqualTo(Child));
        Assert.That(creation.State.Parent, Is.EqualTo(Parent));
    }

    [TestCase("none", RelatedCreationOutcome.Confirmed)]
    [TestCase("key", RelatedCreationOutcome.Unconfirmed)]
    [TestCase("parent", RelatedCreationOutcome.Unconfirmed)]
    [TestCase("owner", RelatedCreationOutcome.Unconfirmed)]
    [TestCase("organization", RelatedCreationOutcome.Unconfirmed)]
    [TestCase("value", RelatedCreationOutcome.Unconfirmed)]
    public async Task Recover_UsesReadOnlyLookupAndValidatesCorrelatedEvidence(string fault, RelatedCreationOutcome expected)
    {
        using var client = Client((request, _) =>
        {
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Get));
            Assert.That(request.RequestUri!.AbsolutePath, Is.EqualTo($"/documents/attachments/creations/{Intent.Key:N}"));
            Assert.That(request.Content, Is.Null);
            Assert.That(request.Headers.Contains("X-Creation-Key"), Is.False);
            var json = CreationJson(fault == "key" ? Guid.NewGuid() : Intent.Key,
                fault == "parent" ? Guid.NewGuid() : Parent.Id, fault == "owner" ? "bob" : "alice",
                fault == "organization" ? "org-b" : "org-a", fault == "value" ? 11 : 10);
            return Task.FromResult(Response(HttpStatusCode.OK, json));
        });

        var result = await Session(client).RecoverAsync(Intent, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(expected));
    }

    [TestCase("{")]
    [TestCase("{}")]
    [TestCase("{\"value\":10}")]
    public async Task Observe_WhenJsonIsMalformedOrIncomplete_ReturnsUnavailable(string json)
    {
        using var client = Client((_, _) => Task.FromResult(Response(HttpStatusCode.OK, json)));

        var observation = await Session(client).ObserveAsync(Child, CancellationToken.None);

        Assert.That(observation, Is.EqualTo(new ResourceObservation(ResourceAvailability.Unavailable)));
    }

    [Test]
    public async Task Observe_WhenResponseExceedsLimit_ReturnsUnavailable()
    {
        using var client = Client((_, _) => Task.FromResult(Response(HttpStatusCode.OK, new string(' ', 64 * 1024 + 1))));

        var observation = await Session(client).ObserveAsync(Child, CancellationToken.None);

        Assert.That(observation.Availability, Is.EqualTo(ResourceAvailability.Unavailable));
    }

    [Test]
    public async Task UpdateAcknowledgementLeavesStateToIndependentGet()
    {
        var calls = new List<HttpMethod>();
        using var client = Client((request, _) =>
        {
            Assert.That(request.RequestUri!.AbsolutePath, Is.EqualTo(ChildPath));
            calls.Add(request.Method);
            return Task.FromResult(request.Method == HttpMethod.Put
                ? Response(HttpStatusCode.NoContent)
                : Response(HttpStatusCode.OK, AttachmentJson(Parent.Id, "alice", "org-a", 10)));
        });
        var session = Session(client);

        Assert.That(await session.UpdateAsync(Child, 20, CancellationToken.None), Is.True);
        var observation = await session.ObserveAsync(Child, CancellationToken.None);

        Assert.That(observation.State!.Value, Is.EqualTo(10));
        Assert.That(observation.State.Parent, Is.EqualTo(Parent));
        Assert.That(calls, Is.EqualTo(new[] { HttpMethod.Put, HttpMethod.Get }));
    }

    [Test]
    public async Task TransportFailurePreservesCreationUncertainty()
    {
        using var client = Client((_, _) => throw new HttpRequestException());
        var session = Session(client);

        Assert.That((await session.CreateAsync(Intent, CancellationToken.None)).Outcome, Is.EqualTo(RelatedCreationOutcome.Unconfirmed));
        Assert.That((await session.ObserveAsync(Child, CancellationToken.None)).Availability, Is.EqualTo(ResourceAvailability.Unavailable));
    }

    [Test]
    public void CallerCancellationReachesInFlightRequest()
    {
        using var tokenSource = new CancellationTokenSource();
        using var client = Client((_, token) =>
        {
            tokenSource.Cancel();
            Assert.That(token.IsCancellationRequested, Is.True);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Response(HttpStatusCode.OK));
        });

        Assert.CatchAsync<OperationCanceledException>(() => Session(client).CreateAsync(Intent, tokenSource.Token));
    }

    private static IRelatedResourceSession Session(HttpClient client) => new LocalHttpRelatedResourceSessions(client).Open();
    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) => new(new Handler(send));

    private static HttpResponseMessage Response(HttpStatusCode status, string json = "") =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string AttachmentJson(Guid parent, string owner, string organization, int value) =>
        JsonSerializer.Serialize(new { id = Child.Id, parentId = parent.ToString("N"), owner, organization, value });

    private static string CreationJson(Guid key, Guid parent, string owner, string organization, int value) =>
        JsonSerializer.Serialize(new { key, attachment = new { id = Child.Id, parentId = parent.ToString("N"), owner, organization, value } });

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
