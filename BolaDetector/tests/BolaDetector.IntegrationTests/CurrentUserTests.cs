using System.Net;
using System.Security.Claims;
using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed class CurrentUserTests
{
    private const string Me = "/api/auth/me";
    internal const string IdClaim = "fixture-platform-id";
    private const string NoDatabase = "Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1";

    [Test]
    public async Task AnonymousAndInsecureRequestsReceiveUncacheableChallenges()
    {
        await using var factory = CreateFactory();
        using var anonymous = CreateClient(factory);
        using var insecure = CreateClient(factory, "http");
        insecure.DefaultRequestHeaders.Add("Cookie", Ticket(factory, "fixture-user"));
        await AssertUnauthorizedAsync(anonymous);
        await AssertUnauthorizedAsync(insecure);
        anonymous.DefaultRequestHeaders.Add("Cookie", Ticket(factory, "fixture-first", authenticated: false));
        await AssertUnauthorizedAsync(anonymous);
    }

    [TestCase(null, TestName = "MissingIdentifierClaimIsRejected")]
    [TestCase("", TestName = "EmptyIdentifierClaimIsRejected")]
    [TestCase(" ", TestName = "WhitespaceIdentifierClaimIsRejected")]
    [TestCase("invalid\u0001key", TestName = "IdentifierWithControlCharacterIsRejected")]
    public async Task InvalidIdentifierClaimsAreRejected(string? id)
    {
        await using var factory = CreateFactory();
        using var browser = CreateClient(factory);
        browser.DefaultRequestHeaders.Add("Cookie", Ticket(factory, id));
        await AssertUnauthorizedAsync(browser);
        using var projects = await browser.GetAsync("/api/projects");
        Assert.That(projects.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(projects.Headers.Location, Is.Null);
    }

    [Test]
    public async Task ConcurrentCookiesUseConfiguredOpaqueIdsAndReadAuthoritativeAccountData()
    {
        await using var factory = CreateFactory();
        using var first = CreateClient(factory);
        using var second = CreateClient(factory);
        first.DefaultRequestHeaders.Add("Cookie", Ticket(factory, "fixture-first"));
        second.DefaultRequestHeaders.Add("Cookie", Ticket(factory, "fixture-second"));
        first.DefaultRequestHeaders.Add("X-User-Id", "fixture-second");
        first.DefaultRequestHeaders.Add("X-Test-User", "fixture-second");
        await Task.WhenAll(
            AssertUserAsync(first, "/api/auth/me?id=fixture-second", "fixture-first", "first@example.invalid", false),
            AssertUserAsync(second, Me, "fixture-second", "second@example.invalid", true));
        using var projects = await first.GetAsync("/api/projects?ownerId=fixture-second");
        Assert.That(projects.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(projects.Headers.CacheControl?.NoStore, Is.True);
        using var json = JsonDocument.Parse(await projects.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.EnumerateArray().Single().GetProperty("name").GetString(), Is.EqualTo("fixture-first"));
    }

    [Test]
    public async Task AValidTicketForAnAbsentAccountIsRejectedBeforeStampValidation()
    {
        await using var factory = CreateFactory();
        using var browser = CreateClient(factory);
        browser.DefaultRequestHeaders.Add("Cookie", Ticket(factory, "fixture-missing"));
        await AssertUnauthorizedAsync(browser);
    }

    [Test]
    public async Task StampMismatchIsRejectedAfterTheValidationInterval()
    {
        var time = new FixtureClock(DateTimeOffset.UtcNow);
        await using var factory = CreateFactory(time);
        using var browser = CreateClient(factory);
        browser.DefaultRequestHeaders.Add("Cookie", Ticket(factory, "fixture-first", time.GetUtcNow()));
        await AssertUserAsync(browser, Me, "fixture-first", "first@example.invalid", false);
        time.Advance(TimeSpan.FromMinutes(6));
        await AssertUnauthorizedAsync(browser);
    }

    [Test]
    public async Task BearerAndDetectionCredentialsDoNotAuthenticatePlatformEndpoints()
    {
        await using var factory = CreateFactory();
        using var browser = CreateClient(factory);
        var schemes = factory.Services.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.That((await schemes.GetDefaultAuthenticateSchemeAsync())?.Name, Is.EqualTo(IdentityConstants.ApplicationScheme));
        Assert.That((await schemes.GetAllSchemesAsync()).Select(scheme => scheme.HandlerType),
            Is.All.EqualTo(typeof(CookieAuthenticationHandler)));
        browser.DefaultRequestHeaders.Add("Authorization", "Bearer synthetic-token");
        browser.DefaultRequestHeaders.Add("X-Test-User", "fixture-first");
        await AssertUnauthorizedAsync(browser);
        using var projects = await browser.GetAsync("/api/projects");
        Assert.That(projects.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(projects.Headers.Location, Is.Null);
        using var logout = await browser.PostAsync("/api/auth/logout", null);
        Assert.That(logout.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [TestCase("/api/projects", false, "fixture-store-failure", 503, "platform_unavailable")]
    [TestCase("/api/auth/me", true, "fixture-store-failure", 503, "platform_unavailable")]
    [TestCase("/api/projects", false, "fixture-unexpected-failure", 500, "internal_error")]
    public async Task UnhandledFailuresReturnSanitizedResponses(string path, bool duringStampValidation,
        string id, int status, string code)
    {
        var time = new FixtureClock(DateTimeOffset.UtcNow);
        await using var factory = CreateFactory(time);
        using var browser = CreateClient(factory);
        browser.DefaultRequestHeaders.Add("Cookie", Ticket(factory, id, time.GetUtcNow()));
        if (duringStampValidation)
        {
            time.Advance(TimeSpan.FromMinutes(6));
        }

        using var response = await browser.GetAsync(path);
        Assert.That((int)response.StatusCode, Is.EqualTo(status));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(response.Headers.Location, Is.Null);
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        Assert.That(json.RootElement.GetProperty("code").GetString(), Is.EqualTo(code));
        Assert.That(body, Does.Not.Contain("synthetic diagnostic").And.Not.Contain("Exception"));
    }

    [Test]
    public async Task ExpiredCookieIsRejected()
    {
        var time = new FixtureClock(DateTimeOffset.UtcNow);
        await using var factory = CreateFactory(time);
        using var browser = CreateClient(factory);
        browser.DefaultRequestHeaders.Add("Cookie", Ticket(factory, "fixture-first", time.GetUtcNow()));
        time.Advance(TimeSpan.FromMinutes(31));
        await AssertUnauthorizedAsync(browser);
    }

    internal static async Task AssertUserAsync(HttpClient browser, string path, string id, string email, bool confirmed)
    {
        using var response = await browser.GetAsync(path);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var user = json.RootElement;
        Assert.That(user.EnumerateObject().Select(property => property.Name),
            Is.EquivalentTo(new[] { "id", "email", "emailConfirmed" }));
        Assert.That(user.GetProperty("id").GetString(), Is.EqualTo(id));
        Assert.That(user.GetProperty("email").GetString(), Is.EqualTo(email));
        Assert.That(user.GetProperty("emailConfirmed").GetBoolean(), Is.EqualTo(confirmed));
    }

    internal static async Task AssertUnauthorizedAsync(HttpClient browser)
    {
        using var response = await browser.GetAsync(Me);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(response.Headers.Location, Is.Null);
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("code").GetString(), Is.EqualTo("authentication_required"));
    }

    private static WebApplicationFactory<Program> CreateFactory(TimeProvider? time = null) =>
        RegistrationTests.CreatePlatformFactory(NoDatabase, configure: services =>
        {
            services.Configure<IdentityOptions>(options => options.ClaimsIdentity.UserIdClaimType = IdClaim);
            services.RemoveAll<IUserStore<IdentityUser>>();
            services.AddScoped<IUserStore<IdentityUser>, FixtureUserStore>();
            services.RemoveAll<IApiProjectReader>();
            services.AddScoped<IApiProjectReader, FixtureProjectReader>();
            if (time is not null)
            {
                services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options => options.TimeProvider = time);
                services.PostConfigure<SecurityStampValidatorOptions>(options => options.TimeProvider = time);
            }
        });

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory, string scheme = "https") =>
        factory.CreateClient(new() { BaseAddress = new Uri($"{scheme}://localhost"), AllowAutoRedirect = false });

    internal static string Ticket(WebApplicationFactory<Program> factory, string? id, DateTimeOffset? issued = null,
        bool authenticated = true)
    {
        var scheme = IdentityConstants.ApplicationScheme;
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "fixture-must-not-be-used"),
            new Claim(ClaimTypes.Email, "stale@example.invalid")
        }, authenticated ? scheme : null);
        if (id is not null)
        {
            identity.AddClaim(new Claim(IdClaim, id));
        }

        var now = issued ?? DateTimeOffset.UtcNow;
        var properties = new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddMinutes(30) };
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), properties, scheme);
        return $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
    }

    private sealed class FixtureProjectReader : IApiProjectReader
    {
        public Task<IReadOnlyList<ApiProject>> ReadAsync(string trustedOwnerId, CancellationToken cancellationToken) =>
            trustedOwnerId switch
            {
                "fixture-store-failure" => throw new DbUpdateException("synthetic diagnostic"),
                "fixture-unexpected-failure" => throw new InvalidOperationException("synthetic diagnostic"),
                _ => Task.FromResult<IReadOnlyList<ApiProject>>([new ApiProject { Name = trustedOwnerId }])
            };
    }

    private sealed class FixtureUserStore : IUserSecurityStampStore<IdentityUser>
    {
        public Task<IdentityUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
            Task.FromResult<IdentityUser?>(userId switch
            {
                "fixture-store-failure" => throw new DbUpdateException("synthetic diagnostic"),
                "fixture-first" => new IdentityUser { Id = userId, Email = "first@example.invalid", SecurityStamp = "fixture" },
                "fixture-second" => new IdentityUser { Id = userId, Email = "second@example.invalid", EmailConfirmed = true },
                _ => null
            });

        public Task<string> GetUserIdAsync(IdentityUser user, CancellationToken cancellationToken) => Task.FromResult(user.Id);
        public Task<string?> GetSecurityStampAsync(IdentityUser user, CancellationToken cancellationToken) => Task.FromResult(user.SecurityStamp);
        public Task SetSecurityStampAsync(IdentityUser user, string stamp, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string?> GetUserNameAsync(IdentityUser user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SetUserNameAsync(IdentityUser user, string? userName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string?> GetNormalizedUserNameAsync(IdentityUser user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SetNormalizedUserNameAsync(IdentityUser user, string? normalizedName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IdentityResult> CreateAsync(IdentityUser user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IdentityResult> UpdateAsync(IdentityUser user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IdentityResult> DeleteAsync(IdentityUser user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IdentityUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class FixtureClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        internal void Advance(TimeSpan duration) => now += duration;
    }
}
