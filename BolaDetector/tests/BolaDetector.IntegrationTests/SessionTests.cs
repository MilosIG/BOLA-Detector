using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed class SessionTests
{
    private const string Login = "/api/auth/login";
    private const string Logout = "/api/auth/logout";
    private const string Projects = "/api/projects";
    private const string CsrfHeader = "X-CSRF-TOKEN";
    private const string Password = "  synthetic session passphrase  ";
    private const string NoDatabase = "Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1";

    [Test]
    public async Task LoginRejectsUnsafeRequestsBeforeAccessingIdentity()
    {
        await using var factory = RegistrationTests.CreatePlatformFactory(NoDatabase);
        using var browser = CreateClient(factory);
        using var anonymous = await browser.GetAsync(Projects);
        Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(anonymous.Headers.Location, Is.Null);
        using var unauthenticatedLogout = await browser.PostAsync(Logout, null);
        Assert.That(unauthenticatedLogout.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        using var getLogout = await browser.GetAsync(Logout);
        Assert.That(getLogout.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));

        using var cleartext = factory.CreateClient(new() { BaseAddress = new Uri("http://localhost"), AllowAutoRedirect = false });
        using var insecure = await cleartext.PostAsJsonAsync(Login, new { email = "fixture@example.invalid", password = Password });
        await CheckProblemAsync(insecure, HttpStatusCode.BadRequest, "https_required");
        using var missing = await browser.PostAsJsonAsync(Login, new { email = "fixture@example.invalid", password = Password });
        await CheckProblemAsync(missing, HttpStatusCode.BadRequest, "invalid_antiforgery");
        browser.DefaultRequestHeaders.Add(CsrfHeader, "malformed");
        using var malformedToken = await browser.PostAsJsonAsync(Login, new { email = "fixture@example.invalid", password = Password });
        await CheckProblemAsync(malformedToken, HttpStatusCode.BadRequest, "invalid_antiforgery");

        await RefreshAntiforgeryAsync(browser);
        using var malformed = await browser.PostAsync(Login, new StringContent("{", Encoding.UTF8, "application/json"));
        await CheckProblemAsync(malformed, HttpStatusCode.BadRequest, "invalid_body");
        using var badInput = await browser.PostAsJsonAsync(Login, new { email = "invalid", password = "" });
        await CheckProblemAsync(badInput, HttpStatusCode.BadRequest, "invalid_credentials_input");
        using var tooLarge = await browser.PostAsync(Login, new StringContent(new string('x', 4097), Encoding.UTF8, "application/json"));
        await CheckProblemAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge, "body_too_large");
    }

    [Test]
    public async Task LoginLimiterUsesConnectionAddressAndHasAnIndependentBudget()
    {
        await using var factory = RegistrationTests.CreatePlatformFactory(NoDatabase);
        using var browser = CreateClient(factory);
        await RefreshAntiforgeryAsync(browser);
        for (var index = 0; index < 30; index++)
        {
            browser.DefaultRequestHeaders.Remove("X-Forwarded-For");
            browser.DefaultRequestHeaders.Add("X-Forwarded-For", $"192.0.2.{index + 1}");
            using var rejected = await browser.PostAsJsonAsync(Login, new { email = "fixture@example.invalid", password = "" });
            Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        using var limited = await browser.PostAsJsonAsync(Login, new { email = "fixture@example.invalid", password = Password });
        await CheckProblemAsync(limited, HttpStatusCode.TooManyRequests, "login_throttled");
        Assert.That(limited.Headers.RetryAfter, Is.Not.Null);
        using var registration = await browser.PostAsJsonAsync("/api/auth/register", new { email = "fixture@example.invalid", password = "" });
        await CheckProblemAsync(registration, HttpStatusCode.BadRequest, "invalid_password");
    }

    [Test]
    public async Task LiveMySqlSupportsCookieSessionsLockoutRestartAndVerifiedCleanup()
    {
        var supplied = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied))
        {
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION for local session write verification.");
        }

        var settings = new MySqlConnectionStringBuilder(supplied) { GuidFormat = MySqlGuidFormat.None };
        Assert.That(settings.Server, Is.EqualTo("127.0.0.1"));
        Assert.That(settings.Port, Is.EqualTo(3310));
        Assert.That(settings.Database, Is.EqualTo("bola"));
        Assert.That(settings.UserID, Is.EqualTo("bola"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = timeout.Token;
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        Assert.That(connection.ServerVersion, Does.StartWith("8.4.13"));
        var baseline = await MySqlPersistenceTests.SnapshotDatabaseAsync(connection, token);
        var keyRing = Directory.CreateTempSubdirectory("bola-session-test-");
        var time = new TestClock(DateTimeOffset.UtcNow);
        var first = $"session-{Guid.NewGuid():N}@example.invalid";
        var second = $"session-{Guid.NewGuid():N}@example.invalid";
        var userNames = new[] { first.ToUpperInvariant(), second.ToUpperInvariant() };
        var firstProject = Guid.NewGuid();
        var secondProject = Guid.NewGuid();
        var projectKeys = new[] { firstProject.ToByteArray(bigEndian: true), secondProject.ToByteArray(bigEndian: true) };
        void ConfigureClock(IServiceCollection services)
        {
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options => options.TimeProvider = time);
            services.PostConfigure<SecurityStampValidatorOptions>(options => options.TimeProvider = time);
        }

        try
        {
            await using var factory = RegistrationTests.CreatePlatformFactory(settings.ConnectionString, keyRing: keyRing.FullName,
                allowUnconfirmed: true, configure: ConfigureClock);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BolaDbContext>();
                Assert.That(await db.Users.AnyAsync(user => userNames.Contains(user.NormalizedUserName!) ||
                    userNames.Contains(user.NormalizedEmail!), token), Is.False);
                Assert.That(await db.Projects.AnyAsync(project =>
                    project.ProjectId == projectKeys[0] || project.ProjectId == projectKeys[1], token), Is.False);
            }

            try
            {
                using var firstBrowser = CreateClient(factory);
                using var secondBrowser = CreateClient(factory);
                await RegisterAsync(firstBrowser, first, token);
                await RegisterAsync(secondBrowser, second, token);
                await CurrentUserTests.AssertUnauthorizedAsync(firstBrowser);

                string firstId;
                string secondId;
                await using (var scope = factory.Services.CreateAsyncScope())
                {
                    var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
                    var projects = scope.ServiceProvider.GetRequiredService<IProjectPersistence>();
                    var firstUser = await users.FindByNameAsync(first);
                    var secondUser = await users.FindByNameAsync(second);
                    firstId = firstUser!.Id;
                    secondId = secondUser!.Id;
                    var createdAt = DateTime.UtcNow;
                    createdAt = createdAt.AddTicks(-(createdAt.Ticks % 10));
                    await projects.CreateAsync(firstId, firstProject, "Synthetic first project", createdAt, token);
                    await projects.CreateAsync(secondId, secondProject, "Synthetic second project", createdAt, token);
                }

                await using (var defaultPolicy = RegistrationTests.CreatePlatformFactory(settings.ConnectionString, keyRing: keyRing.FullName))
                {
                    using var defaultBrowser = CreateClient(defaultPolicy);
                    await RefreshAntiforgeryAsync(defaultBrowser);
                    using var unconfirmed = await LoginAsync(defaultBrowser, first, Password, token);
                    await CheckProblemAsync(unconfirmed, HttpStatusCode.Unauthorized, "invalid_credentials");
                }

                using var unknown = await LoginAsync(firstBrowser, $"absent-{Guid.NewGuid():N}@example.invalid", Password, token);
                using var incorrect = await LoginAsync(firstBrowser, first, Password.Trim(), token);
                await CheckProblemAsync(unknown, HttpStatusCode.Unauthorized, "invalid_credentials");
                await CheckProblemAsync(incorrect, HttpStatusCode.Unauthorized, "invalid_credentials");
                Assert.That(await incorrect.Content.ReadAsStringAsync(token), Is.EqualTo(await unknown.Content.ReadAsStringAsync(token)));
                await CheckLockoutAsync(factory, first, 1, locked: false);

                using var success = await LoginAsync(firstBrowser, first.ToUpperInvariant(), Password, token);
                var firstCookie = await VerifyCookieAsync(success);
                await CheckLockoutAsync(factory, first, 0, locked: false);
                using var secondSuccess = await LoginAsync(secondBrowser, second, Password, token);
                var secondCookie = await VerifyCookieAsync(secondSuccess);
                await Task.WhenAll(
                    CurrentUserTests.AssertUserAsync(firstBrowser, "/api/auth/me", firstId, first, false),
                    CurrentUserTests.AssertUserAsync(secondBrowser, "/api/auth/me", secondId, second, false));
                await AssertProjectAsync(firstBrowser, firstProject, token);
                await AssertProjectAsync(secondBrowser, secondProject, token);
                Assert.That(keyRing.GetFiles("*.xml"), Is.Not.Empty);

                using var staleAnonymousToken = await firstBrowser.PostAsync(Logout, null, token);
                await CheckProblemAsync(staleAnonymousToken, HttpStatusCode.BadRequest, "invalid_antiforgery");

                await using var restarted = RegistrationTests.CreatePlatformFactory(settings.ConnectionString, keyRing: keyRing.FullName,
                    allowUnconfirmed: true, configure: ConfigureClock);
                using var restartedBrowser = CreateClient(restarted, handleCookies: false);
                restartedBrowser.DefaultRequestHeaders.Add("Cookie", firstCookie);
                await AssertProjectAsync(restartedBrowser, firstProject, token);

                await using (var restricted = RegistrationTests.CreatePlatformFactory(settings.ConnectionString, keyRing: keyRing.FullName,
                    configure: services =>
                    {
                        ConfigureClock(services);
                        services.PostConfigure<AuthorizationOptions>(options => options.DefaultPolicy =
                            new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim("fixture-only").Build());
                    }))
                {
                    using var forbiddenBrowser = CreateClient(restricted, handleCookies: false);
                    forbiddenBrowser.DefaultRequestHeaders.Add("Cookie", firstCookie);
                    using var forbidden = await forbiddenBrowser.GetAsync(Projects, token);
                    await CheckProblemAsync(forbidden, HttpStatusCode.Forbidden, "access_denied");
                }

                // Validate a still-valid ticket after the periodic stamp check, then verify its original expiry.
                time.Advance(TimeSpan.FromMinutes(6));
                await AssertProjectAsync(firstBrowser, firstProject, token);
                await RefreshAntiforgeryAsync(firstBrowser);
                using var loggedOut = await firstBrowser.PostAsync(Logout, null, token);
                Assert.That(loggedOut.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
                Assert.That(loggedOut.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("__Host-Bola.Session=", StringComparison.Ordinal)),
                    Does.StartWith("__Host-Bola.Session=;").And.Contain("expires="));
                using var signedOut = await firstBrowser.GetAsync(Projects, token);
                Assert.That(signedOut.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                await CurrentUserTests.AssertUnauthorizedAsync(firstBrowser);
                using var staleAuthenticated = await LoginAsync(firstBrowser, first, Password, token);
                await CheckProblemAsync(staleAuthenticated, HttpStatusCode.BadRequest, "invalid_antiforgery");
                await RefreshAntiforgeryAsync(firstBrowser);

                // A copied ticket still works after ordinary logout; a stamp update rejects it at the next check.
                await AssertProjectAsync(restartedBrowser, firstProject, token);
                await using (var scope = factory.Services.CreateAsyncScope())
                {
                    var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
                    Assert.That((await users.UpdateSecurityStampAsync((await users.FindByNameAsync(first))!)).Succeeded, Is.True);
                }

                time.Advance(TimeSpan.FromMinutes(6));
                await CurrentUserTests.AssertUnauthorizedAsync(restartedBrowser);
                using var invalidated = await restartedBrowser.GetAsync(Projects, token);
                Assert.That(invalidated.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

                using var freshLogin = await LoginAsync(firstBrowser, first, Password, token);
                await VerifyCookieAsync(freshLogin);
                // Remove just the first fixture while its new ticket is inside the stamp interval.
                await CleanupAsync(factory, [userNames[0]], [projectKeys[0]], token);
                await CurrentUserTests.AssertUnauthorizedAsync(firstBrowser);

                using var lockoutBrowser = CreateClient(restarted);
                await RefreshAntiforgeryAsync(lockoutBrowser);
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    using var failure = await LoginAsync(lockoutBrowser, second, Password.Trim(), token);
                    await CheckProblemAsync(failure, HttpStatusCode.Unauthorized, "invalid_credentials");
                }
                await CheckLockoutAsync(factory, second, 0, locked: true);
                using var locked = await LoginAsync(lockoutBrowser, second, Password, token);
                await CheckProblemAsync(locked, HttpStatusCode.Unauthorized, "invalid_credentials");
                Assert.That(locked.Headers.Contains("Set-Cookie"), Is.False);
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    using var stillLocked = await LoginAsync(lockoutBrowser, second, Password, token);
                    await CheckProblemAsync(stillLocked, HttpStatusCode.Unauthorized, "invalid_credentials");
                }
                using var identifierLimited = await LoginAsync(lockoutBrowser, second.ToUpperInvariant(), Password, token);
                await CheckProblemAsync(identifierLimited, HttpStatusCode.TooManyRequests, "login_throttled");

                await AssertProjectAsync(secondBrowser, secondProject, token);
                time.Advance(TimeSpan.FromMinutes(19));
                await CurrentUserTests.AssertUnauthorizedAsync(secondBrowser);
                using var expired = await secondBrowser.GetAsync(Projects, token);
                Assert.That(expired.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                using var expiredCopy = CreateClient(restarted, handleCookies: false);
                expiredCopy.DefaultRequestHeaders.Add("Cookie", secondCookie);
                using var expiredOriginal = await expiredCopy.GetAsync(Projects, token);
                Assert.That(expiredOriginal.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                TestContext.Progress.WriteLine("Live MySQL sessions verified: registration, lockout, ownership, logout, restart, stamp invalidation and expiration.");
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await CleanupAsync(factory, userNames, projectKeys, cleanup.Token);
                Assert.That(await MySqlPersistenceTests.SnapshotDatabaseAsync(connection, cleanup.Token), Is.EqualTo(baseline));
                TestContext.Progress.WriteLine("Session fixture cleanup verified. All 19 table definitions and row counts match.");
            }
        }
        finally
        {
            Assert.That(keyRing.Parent?.FullName, Is.EqualTo(Path.TrimEndingDirectorySeparator(Path.GetTempPath())));
            keyRing.Delete(recursive: true);
        }
    }

    [Test]
    public async Task LiveMySqlCreatesEmptyActiveProjectsThroughTheCookieAndAntiforgeryWorkflow()
    {
        var supplied = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied))
        {
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION for local project creation verification.");
        }

        var settings = new MySqlConnectionStringBuilder(supplied) { GuidFormat = MySqlGuidFormat.None };
        Assert.That(settings.Server, Is.EqualTo("127.0.0.1"));
        Assert.That(settings.Port, Is.EqualTo(3310));
        Assert.That(settings.Database, Is.EqualTo("bola"));
        Assert.That(settings.UserID, Is.EqualTo("bola"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = timeout.Token;
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        Assert.That(connection.ServerVersion, Does.StartWith("8.4.13"));
        var baseline = await MySqlPersistenceTests.SnapshotDatabaseAsync(connection, token);
        var first = $"create-{Guid.NewGuid():N}@example.invalid";
        var second = $"create-{Guid.NewGuid():N}@example.invalid";
        string[] userNames = [first.ToUpperInvariant(), second.ToUpperInvariant()];
        const string name = "Synthetic Café project";
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234567);
        await using var app = RegistrationTests.CreatePlatformFactory(settings.ConnectionString, allowUnconfirmed: true,
            configure: services => services.AddSingleton<TimeProvider>(new TestClock(now)));
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BolaDbContext>();
            Assert.That(await db.Users.AnyAsync(user => userNames.Contains(user.NormalizedUserName!) ||
                userNames.Contains(user.NormalizedEmail!), token), Is.False);
        }

        try
        {
            using var firstBrowser = CreateClient(app);
            using var secondBrowser = CreateClient(app);
            await RegisterAsync(firstBrowser, first, token);
            await RegisterAsync(secondBrowser, second, token);
            using var firstLogin = await LoginAsync(firstBrowser, first, Password, token);
            using var secondLogin = await LoginAsync(secondBrowser, second, Password, token);
            await VerifyCookieAsync(firstLogin);
            await VerifyCookieAsync(secondLogin);
            await RefreshAntiforgeryAsync(firstBrowser);
            await RefreshAntiforgeryAsync(secondBrowser);

            using var rejected = await firstBrowser.PostAsJsonAsync(Projects, new { name, ownerId = second }, token);
            await CheckProblemAsync(rejected, HttpStatusCode.BadRequest, "invalid_request");
            using var created = await firstBrowser.PostAsJsonAsync(Projects, new { name = $" {name} " }, token);
            var firstProject = await ProjectCreationTests.CheckCreatedAsync(created, name);
            using var linked = await firstBrowser.GetAsync(created.Headers.Location, token);
            Assert.That(linked.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await linked.Content.ReadAsStringAsync(token), Is.EqualTo(await created.Content.ReadAsStringAsync(token)));
            using var sameName = await firstBrowser.PostAsJsonAsync(Projects, new { name }, token);
            var secondProject = await ProjectCreationTests.CheckCreatedAsync(sameName, name);
            using var otherCreated = await secondBrowser.PostAsJsonAsync(Projects, new { name }, token);
            var otherProject = await ProjectCreationTests.CheckCreatedAsync(otherCreated, name);

            await using var verification = app.Services.CreateAsyncScope();
            var db = verification.ServiceProvider.GetRequiredService<BolaDbContext>();
            var users = await db.Users.AsNoTracking().Where(user => userNames.Contains(user.NormalizedUserName!)).ToListAsync(token);
            var firstId = users.Single(user => user.NormalizedUserName == userNames[0]).Id;
            var secondId = users.Single(user => user.NormalizedUserName == userNames[1]).Id;
            var rows = await db.Projects.AsNoTracking().Where(row => row.OwnerUserId == firstId || row.OwnerUserId == secondId)
                .ToListAsync(token);
            Assert.That(rows.Select(row => (new Guid(row.ProjectId, bigEndian: true), row.OwnerUserId)),
                Is.EquivalentTo(new[] { (firstProject.Id, firstId), (secondProject.Id, firstId), (otherProject.Id, secondId) }));
            Assert.That(rows.Select(row => Convert.ToHexString(row.ProjectId)),
                Is.EquivalentTo(new[] { firstProject.Id, secondProject.Id, otherProject.Id }
                    .Select(id => id.ToString("N").ToUpperInvariant())));
            var expectedTime = now.UtcDateTime.AddTicks(-7);
            Assert.That(rows.Select(row => row.CreatedAt), Is.All.EqualTo(expectedTime));
            Assert.That(new[] { firstProject.CreatedAt, secondProject.CreatedAt, otherProject.CreatedAt }, Is.All.EqualTo(expectedTime));
            Assert.That(rows.Select(row => row.ArchivedAt), Is.All.Null);
            Assert.That(rows.Select(row => row.Name), Is.All.EqualTo(name));
            var upperOwner = firstId.ToUpperInvariant();
            Assert.That(await db.Projects.CountAsync(row =>
                row.OwnerUserId == upperOwner && row.Name == "synthetic cafe project", token), Is.EqualTo(2));

            using var firstList = await firstBrowser.GetAsync(Projects, token);
            Assert.That(firstList.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var json = JsonDocument.Parse(await firstList.Content.ReadAsStringAsync(token));
            Assert.That(json.RootElement.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()),
                Is.EquivalentTo(new[] { firstProject.Id, secondProject.Id }));
            await AssertProjectAsync(secondBrowser, otherProject.Id, token);

            var path = created.Headers.Location!.OriginalString;
            const string renamed = "Renamed synthetic project";
            using var otherArchive = await secondBrowser.PostAsync(path + "/archive", null, token);
            await ProjectReadTests.AssertProblemAsync(otherArchive, 404, "project_not_found");
            using var rename = await firstBrowser.PatchAsJsonAsync(path, new { name = $" {renamed} " }, token);
            await ProjectMutationTests.CheckDetailsAsync(rename, renamed, null, firstProject.Id, expectedTime);
            using var firstArchive = await firstBrowser.PostAsync(path + "/archive", null, token);
            await ProjectMutationTests.CheckDetailsAsync(firstArchive, renamed, expectedTime, firstProject.Id, expectedTime);
            using var repeatedArchive = await firstBrowser.PostAsync(path + "/archive", null, token);
            await ProjectMutationTests.CheckDetailsAsync(repeatedArchive, renamed, expectedTime, firstProject.Id, expectedTime);
            using var blockedRename = await firstBrowser.PatchAsJsonAsync(path, new { name = "blocked" }, token);
            await ProjectReadTests.AssertProblemAsync(blockedRename, 409, "project_archived");
            using var archived = await firstBrowser.GetAsync(created.Headers.Location, token);
            Assert.That(archived.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var archivedJson = JsonDocument.Parse(await archived.Content.ReadAsStringAsync(token));
            Assert.That(archivedJson.RootElement.GetProperty("archivedAt").GetDateTime(),
                Is.EqualTo(expectedTime));
            Assert.That(archivedJson.RootElement.GetProperty("archivedAt").GetDateTime().Kind, Is.EqualTo(DateTimeKind.Utc));
            using var inaccessible = await secondBrowser.GetAsync(created.Headers.Location, token);
            using var missing = await secondBrowser.GetAsync($"/api/projects/{Guid.NewGuid():D}", token);
            await ProjectReadTests.AssertProblemAsync(inaccessible, 404, "project_not_found");
            await ProjectReadTests.AssertProblemAsync(missing, 404, "project_not_found");

            const string managed = "/api/projects?view=managed";
            var orderedIds = new[] { firstProject.Id, secondProject.Id }
                .OrderByDescending(id => id.ToString("N"), StringComparer.Ordinal).ToArray();
            var firstPage = await ProjectReadTests.ReadPageAsync(firstBrowser, managed + "&limit=1");
            Assert.That(firstPage.Ids, Is.EqualTo(orderedIds[..1]));
            Assert.That(firstPage.Cursor, Is.Not.Null);
            var repeat = await ProjectReadTests.ReadPageAsync(firstBrowser, managed + "&limit=1");
            Assert.That(repeat.Ids, Is.EqualTo(firstPage.Ids));
            Assert.That(repeat.Cursor, Is.EqualTo(firstPage.Cursor));
            var next = await ProjectReadTests.ReadPageAsync(firstBrowser, managed + "&limit=1&cursor=" + firstPage.Cursor);
            Assert.That(next.Ids, Is.EqualTo(orderedIds[1..]));
            Assert.That(next.Cursor, Is.Null);
            Assert.That((await ProjectReadTests.ReadPageAsync(firstBrowser, managed + "&state=archived")).Ids,
                Is.EqualTo(new[] { firstProject.Id }));
            Assert.That((await ProjectReadTests.ReadPageAsync(firstBrowser, managed + "&state=active")).Ids,
                Is.EqualTo(new[] { secondProject.Id }));
            var otherPage = await ProjectReadTests.ReadPageAsync(secondBrowser, managed + "&limit=1");
            Assert.That(otherPage.Ids, Is.EqualTo(new[] { otherProject.Id }));
            Assert.That(otherPage.Cursor, Is.Null);
            await ReportProjectReadPlansAsync(connection, firstId, expectedTime, orderedIds[0], token);
            using var restore = await firstBrowser.PostAsync(path + "/restore", null, token);
            await ProjectMutationTests.CheckDetailsAsync(restore, renamed, null, firstProject.Id, expectedTime);
            using var repeatedRestore = await firstBrowser.PostAsync(path + "/restore", null, token);
            await ProjectMutationTests.CheckDetailsAsync(repeatedRestore, renamed, null, firstProject.Id, expectedTime);
            Assert.That((await ProjectReadTests.ReadPageAsync(firstBrowser, managed + "&state=active")).Ids,
                Is.EqualTo(orderedIds));
            Assert.That((await ProjectReadTests.ReadPageAsync(firstBrowser, managed + "&state=archived")).Ids, Is.Empty);
            await using var freshScope = app.Services.CreateAsyncScope();
            var fresh = freshScope.ServiceProvider.GetRequiredService<BolaDbContext>();
            var archiveKey = firstProject.Id.ToByteArray(bigEndian: true);
            var restored = await fresh.Projects.AsNoTracking().SingleAsync(row => row.ProjectId == archiveKey, token);
            Assert.That((restored.OwnerUserId, restored.Name, restored.CreatedAt, restored.ArchivedAt),
                Is.EqualTo((firstId, renamed, expectedTime, (DateTime?)null)));

            var specifications = path + "/openapi-specifications";
            var otherSpecifications = otherCreated.Headers.Location!.OriginalString + "/openapi-specifications";
            var jsonSpec = Encoding.UTF8.GetBytes(OpenApiSpecificationTests.Json);
            var yamlSpec = Encoding.UTF8.GetBytes("\uFEFF" + OpenApiSpecificationTests.Yaml);
            using var jsonUpload = await OpenApiSpecificationTests.UploadAsync(firstBrowser, specifications, jsonSpec, "application/json", token);
            await OpenApiSpecificationTests.CheckVersionAsync(jsonUpload, HttpStatusCode.Created, firstProject.Id, 1, "json", jsonSpec);
            using var yamlUpload = await OpenApiSpecificationTests.UploadAsync(firstBrowser, specifications, yamlSpec, "application/yaml", token);
            await OpenApiSpecificationTests.CheckVersionAsync(yamlUpload, HttpStatusCode.Created, firstProject.Id, 2, "yaml", yamlSpec);
            using var sameBytes = await OpenApiSpecificationTests.UploadAsync(firstBrowser, specifications, jsonSpec, "application/json", token);
            await OpenApiSpecificationTests.CheckVersionAsync(sameBytes, HttpStatusCode.OK, firstProject.Id, 1, "json", jsonSpec);
            using var formatConflict = await OpenApiSpecificationTests.UploadAsync(firstBrowser, specifications, jsonSpec, "application/yaml", token);
            await ProjectReadTests.AssertProblemAsync(formatConflict, 409, "version_conflict");
            using var independent = await OpenApiSpecificationTests.UploadAsync(secondBrowser, otherSpecifications, jsonSpec, "application/json", token);
            await OpenApiSpecificationTests.CheckVersionAsync(independent, HttpStatusCode.Created, otherProject.Id, 1, "json", jsonSpec);
            using var foreign = await secondBrowser.GetAsync(specifications + "/1/content", token);
            await ProjectReadTests.AssertProblemAsync(foreign, 404, "project_not_found");
            using var foreignVersion = await secondBrowser.GetAsync(otherSpecifications + "/2", token);
            await ProjectReadTests.AssertProblemAsync(foreignVersion, 404, "version_not_found");
            using var specArchive = await firstBrowser.PostAsync(path + "/archive", null, token);
            Assert.That(specArchive.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var archivedUpload = await OpenApiSpecificationTests.UploadAsync(firstBrowser, specifications, jsonSpec, "application/json", token);
            await ProjectReadTests.AssertProblemAsync(archivedUpload, 409, "project_archived");
            using var yamlDownload = await firstBrowser.GetAsync(specifications + "/2/content", token);
            Assert.That(yamlDownload.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await yamlDownload.Content.ReadAsByteArrayAsync(token), Is.EqualTo(yamlSpec));
            using var specRestore = await firstBrowser.PostAsync(path + "/restore", null, token);
            Assert.That(specRestore.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var nextBytes = Encoding.UTF8.GetBytes(OpenApiSpecificationTests.Json + "\n");
            using var afterRestore = await OpenApiSpecificationTests.UploadAsync(firstBrowser, specifications, nextBytes, "application/json", token);
            await OpenApiSpecificationTests.CheckVersionAsync(afterRestore, HttpStatusCode.Created, firstProject.Id, 3, "json", nextBytes);
            using var specPage = await firstBrowser.GetAsync(specifications + "?limit=1&beforeVersion=3", token);
            Assert.That(specPage.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var page = JsonDocument.Parse(await specPage.Content.ReadAsStringAsync(token));
            Assert.That(page.RootElement.GetProperty("items")[0].GetProperty("version").GetUInt32(), Is.EqualTo(2));
            Assert.That(page.RootElement.GetProperty("nextBeforeVersion").GetUInt32(), Is.EqualTo(2));

            var modelPath = path + "/authorization-models";
            var otherModelPath = otherCreated.Headers.Location!.OriginalString + "/authorization-models";
            var modelJson = AuthorizationModelApiTests.Envelope(AuthorizationModelApiTests.Json);
            using var model = await AuthorizationModelApiTests.SubmitAsync(firstBrowser, modelPath, modelJson, token: token);
            Assert.That(model.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(model.Headers.Location?.OriginalString, Is.EqualTo(modelPath + "/1"));
            using var sameModel = await AuthorizationModelApiTests.SubmitAsync(firstBrowser, modelPath, modelJson, token: token);
            Assert.That(sameModel.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var otherModel = await AuthorizationModelApiTests.SubmitAsync(secondBrowser, otherModelPath, modelJson, token: token);
            Assert.That(otherModel.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(otherModel.Headers.Location?.OriginalString, Is.EqualTo(otherModelPath + "/1"));
            using var foreignModel = await secondBrowser.GetAsync(model.Headers.Location, token);
            await ProjectReadTests.AssertProblemAsync(foreignModel, 404, "project_not_found");
            using var modelArchive = await firstBrowser.PostAsync(path + "/archive", null, token);
            Assert.That(modelArchive.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var archivedDuplicate = await AuthorizationModelApiTests.SubmitAsync(firstBrowser, modelPath, modelJson, token: token);
            await ProjectReadTests.AssertProblemAsync(archivedDuplicate, 409, "project_archived");
            using var modelHistory = await firstBrowser.GetAsync(model.Headers.Location, token);
            Assert.That(modelHistory.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var historicalModel = JsonDocument.Parse(await modelHistory.Content.ReadAsStringAsync(token));
            Assert.That(historicalModel.RootElement.GetProperty("model").GetProperty("rules")[0].GetProperty("requireOwner").GetBoolean(), Is.True);
            using var modelRestore = await firstBrowser.PostAsync(path + "/restore", null, token);
            Assert.That(modelRestore.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var nextModel = AuthorizationModelApiTests.Envelope(
                AuthorizationModelApiTests.Json.Replace("\"member\"", "\"viewer\"", StringComparison.Ordinal));
            using var afterModelRestore = await AuthorizationModelApiTests.SubmitAsync(firstBrowser, modelPath, nextModel, token: token);
            Assert.That(afterModelRestore.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(afterModelRestore.Headers.Location?.OriginalString, Is.EqualTo(modelPath + "/2"));
            using var models = await firstBrowser.GetAsync(modelPath + "?limit=1", token);
            Assert.That(models.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var modelPage = JsonDocument.Parse(await models.Content.ReadAsStringAsync(token));
            Assert.That(modelPage.RootElement.GetProperty("nextBeforeVersion").GetUInt32(), Is.EqualTo(2));
            await VerifyConfigurationLifecycleAsync(firstBrowser, secondBrowser, path, sameName.Headers.Location!.OriginalString,
                firstProject.Id, renamed, expectedTime, token);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            byte[][] keys;
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BolaDbContext>();
                var owners = db.Users.Where(user => userNames.Contains(user.NormalizedUserName!)).Select(user => user.Id);
                keys = await db.Projects.Where(row => owners.Contains(row.OwnerUserId)).Select(row => row.ProjectId)
                    .ToArrayAsync(cleanup.Token);
            }

            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BolaDbContext>();
                var owners = db.Users.Where(user => userNames.Contains(user.NormalizedUserName!)).Select(user => user.Id);
                var ownedKeys = db.Projects.Where(row => owners.Contains(row.OwnerUserId)).Select(row => row.ProjectId);
                foreach (var key in keys)
                {
                    await db.Set<BolaDetector.Infrastructure.Persistence.DetectionConfigurationVersionEntity>()
                        .Where(row => row.ProjectId == key && ownedKeys.Contains(row.ProjectId))
                        .ExecuteDeleteAsync(cleanup.Token);
                    await db.Set<BolaDetector.Infrastructure.Persistence.OpenapiSpecificationVersionEntity>()
                        .Where(row => row.ProjectId == key && ownedKeys.Contains(row.ProjectId))
                        .ExecuteDeleteAsync(cleanup.Token);
                    await db.Set<BolaDetector.Infrastructure.Persistence.AuthorizationModelVersionEntity>()
                        .Where(row => row.ProjectId == key && ownedKeys.Contains(row.ProjectId))
                        .ExecuteDeleteAsync(cleanup.Token);
                }
            }

            await CleanupAsync(app, userNames, keys, cleanup.Token);
            Assert.That(await MySqlPersistenceTests.SnapshotDatabaseAsync(connection, cleanup.Token), Is.EqualTo(baseline));
        }
    }

    private static async Task VerifyConfigurationLifecycleAsync(HttpClient owner, HttpClient other, string project, string sibling,
        Guid id, string name, DateTime createdAt, CancellationToken token)
    {
        const string json = AuthorizationModelApiTests.Json;
        var models = project + "/authorization-models";
        var specifications = project + "/openapi-specifications";
        var configurations = project + "/detection-configurations";
        var bytes = Encoding.UTF8.GetBytes(DetectionConfigurationApiTests.Specification);
        using var uploaded = await OpenApiSpecificationTests.UploadAsync(owner, specifications, bytes, "application/json", token);
        await OpenApiSpecificationTests.CheckVersionAsync(uploaded, HttpStatusCode.Created, id, 4, "json", bytes);
        var mapped = Input(1, 4, DetectionConfigurationApiTests.Mapping);
        var direct = Input(1, null, json);
        using var dryRun = await SubmitAsync(owner, configurations + "/validate", mapped);
        Assert.That(dryRun.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await dryRun.Content.ReadAsStringAsync(token), Is.EqualTo("{\"valid\":true}"));
        using var empty = await ReadAsync(configurations);
        Assert.That(empty.RootElement.GetProperty("items").GetArrayLength(), Is.Zero);
        using var crossProject = await SubmitAsync(owner, sibling + "/detection-configurations/validate", mapped);
        await ProjectReadTests.AssertProblemAsync(crossProject, 422, "invalid_version_reference");
        using var created = await SubmitAsync(owner, configurations, mapped);
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(created.Headers.Location?.OriginalString, Is.EqualTo(configurations + "/1"));
        using var duplicate = await SubmitAsync(owner, configurations, mapped);
        Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var directCreated = await SubmitAsync(owner, configurations, direct);
        Assert.That(directCreated.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(directCreated.Headers.Location?.OriginalString, Is.EqualTo(configurations + "/2"));
        using var history = await ReadAsync(configurations + "/1");
        Assert.That(history.RootElement.GetProperty("authorizationModelVersion").GetUInt32(), Is.EqualTo(1));
        Assert.That(history.RootElement.GetProperty("openApiSpecificationVersion").GetUInt32(), Is.EqualTo(4));
        using var page = await ReadAsync(configurations + "?limit=1");
        Assert.That(page.RootElement.GetProperty("nextBeforeVersion").GetUInt32(), Is.EqualTo(2));
        Assert.That(page.RootElement.GetProperty("items")[0].TryGetProperty("configuration", out _), Is.False);
        using var continuation = await ReadAsync(configurations + "?limit=1&beforeVersion=2");
        Assert.That(continuation.RootElement.GetProperty("items")[0].GetProperty("version").GetUInt32(), Is.EqualTo(1));
        Assert.That(continuation.RootElement.GetProperty("nextBeforeVersion").ValueKind, Is.EqualTo(JsonValueKind.Null));

        using var foreignDetail = await other.GetAsync(configurations + "/1", token);
        using var foreignValidate = await SubmitAsync(other, configurations + "/validate", mapped);
        using var foreignWrite = await SubmitAsync(other, configurations, mapped);
        using var foreignRename = await other.PatchAsJsonAsync(project, new { name = "Unavailable" }, token);
        using var foreignRestore = await other.PostAsync(project + "/restore", null, token);
        using var missing = await other.GetAsync($"/api/projects/{Guid.NewGuid():D}/detection-configurations/1", token);
        foreach (var response in new[] { foreignDetail, foreignValidate, foreignWrite, foreignRename, foreignRestore, missing })
            await ProjectReadTests.AssertProblemAsync(response, 404, "project_not_found");
        Assert.That(await foreignDetail.Content.ReadAsStringAsync(token), Is.EqualTo(await missing.Content.ReadAsStringAsync(token)));

        using var archive = await owner.PostAsync(project + "/archive", null, token);
        await ProjectMutationTests.CheckDetailsAsync(archive, name, createdAt, id, createdAt);
        using var blockedConfiguration = await SubmitAsync(owner, configurations, mapped);
        using var blockedValidation = await SubmitAsync(owner, configurations + "/validate", mapped);
        using var blockedModelValidation = await SubmitAsync(owner, models + "/validate", AuthorizationModelApiTests.Envelope(json));
        foreach (var response in new[] { blockedConfiguration, blockedValidation, blockedModelValidation })
            await ProjectReadTests.AssertProblemAsync(response, 409, "project_archived");
        using var archivedHistory = await ReadAsync(configurations + "/1");
        Assert.That(archivedHistory.RootElement.GetRawText(), Is.EqualTo(history.RootElement.GetRawText()));
        using var restore = await owner.PostAsync(project + "/restore", null, token);
        await ProjectMutationTests.CheckDetailsAsync(restore, name, null, id, createdAt);

        var nextBytes = Encoding.UTF8.GetBytes(DetectionConfigurationApiTests.Specification + "\n");
        using var nextSpecification = await OpenApiSpecificationTests.UploadAsync(owner, specifications, nextBytes, "application/json", token);
        await OpenApiSpecificationTests.CheckVersionAsync(nextSpecification, HttpStatusCode.Created, id, 5, "json", nextBytes);
        var newerModel = AuthorizationModelApiTests.Envelope(json.Replace("\"member\"", "\"reader\"", StringComparison.Ordinal));
        using var nextModel = await SubmitAsync(owner, models, newerModel);
        Assert.That(nextModel.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(nextModel.Headers.Location?.OriginalString, Is.EqualTo(models + "/3"));
        using var afterRestore = await SubmitAsync(owner, configurations, Input(3, 5, DetectionConfigurationApiTests.Mapping));
        Assert.That(afterRestore.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(afterRestore.Headers.Location?.OriginalString, Is.EqualTo(configurations + "/3"));
        using var unchanged = await ReadAsync(configurations + "/1");
        Assert.That(unchanged.RootElement.GetRawText(), Is.EqualTo(history.RootElement.GetRawText()));

        Task<HttpResponseMessage> SubmitAsync(HttpClient browser, string path, string payload) =>
            AuthorizationModelApiTests.SubmitAsync(browser, path, payload, token: token);

        async Task<JsonDocument> ReadAsync(string path)
        {
            using var response = await owner.GetAsync(path, token);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        }

        static string Input(uint model, uint? specification, string configuration) =>
            JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                authorizationModelVersion = model,
                openApiSpecificationVersion = specification,
                configuration = System.Text.Json.Nodes.JsonNode.Parse(configuration)
            });
    }

    private static async Task ReportProjectReadPlansAsync(MySqlConnection connection, string owner, DateTime createdAt, Guid id,
        CancellationToken token)
    {
        foreach (var (label, predicate) in new[]
        {
            ("all", ""),
            ("active", " AND archived_at IS NULL"),
            ("archived", " AND archived_at IS NOT NULL"),
            ("continuation", " AND (created_at < @created OR (created_at = @created AND project_id < @id))")
        })
        {
            await using var explain = new MySqlCommand(
                "EXPLAIN SELECT project_id, name, created_at, archived_at FROM projects WHERE owner_user_id = @owner" +
                predicate + " ORDER BY created_at DESC, project_id DESC LIMIT 2", connection);
            explain.Parameters.AddWithValue("@owner", owner);
            if (label == "continuation")
            {
                explain.Parameters.AddWithValue("@created", createdAt);
                explain.Parameters.AddWithValue("@id", id.ToByteArray(bigEndian: true));
            }

            await using var plan = await explain.ExecuteReaderAsync(token);
            Assert.That(await plan.ReadAsync(token), Is.True);
            TestContext.Progress.WriteLine(
                $"Project plan ({label}): access={plan["type"]}, key={plan["key"]}, extra={plan["Extra"]}.");
        }
    }

    private static async Task CleanupAsync(WebApplicationFactory<Program> factory, string[] userNames, byte[][] projectKeys, CancellationToken token)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BolaDbContext>();
        var users = db.Users.Where(user => userNames.Contains(user.NormalizedUserName!));
        var ids = await users.Select(user => user.Id).ToArrayAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        foreach (var key in projectKeys)
        {
            await db.Projects.Where(project => project.ProjectId == key && ids.Contains(project.OwnerUserId)).ExecuteDeleteAsync(token);
        }
        await users.Where(user => ids.Contains(user.Id)).ExecuteDeleteAsync(token);
        await transaction.CommitAsync(token);
        await using var verified = factory.Services.CreateAsyncScope();
        var fresh = verified.ServiceProvider.GetRequiredService<BolaDbContext>();
        Assert.That(await fresh.Users.AnyAsync(user => userNames.Contains(user.NormalizedUserName!), token), Is.False);
        foreach (var key in projectKeys)
        {
            Assert.That(await fresh.Projects.AnyAsync(project => project.ProjectId == key, token), Is.False);
        }
    }

    private static async Task CheckLockoutAsync(WebApplicationFactory<Program> factory, string email, int count, bool locked)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = (await users.FindByNameAsync(email))!;
        Assert.That(await users.GetAccessFailedCountAsync(user), Is.EqualTo(count));
        Assert.That(await users.IsLockedOutAsync(user), Is.EqualTo(locked));
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory, bool handleCookies = true) =>
        factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = handleCookies });

    internal static async Task RefreshAntiforgeryAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/antiforgery");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Remove(CsrfHeader);
        client.DefaultRequestHeaders.Add(CsrfHeader, json.RootElement.GetProperty("requestToken").GetString());
    }

    private static async Task RegisterAsync(HttpClient client, string email, CancellationToken token)
    {
        await RefreshAntiforgeryAsync(client);
        using var response = await client.PostAsJsonAsync("/api/auth/register", new { email, password = Password }, token);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        Assert.That(response.Headers.Contains("Set-Cookie"), Is.False);
        using var stillAnonymous = await client.GetAsync(Projects, token);
        Assert.That(stillAnonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password, CancellationToken token) =>
        client.PostAsJsonAsync(Login, new { email, password }, token);

    private static async Task<string> VerifyCookieAsync(HttpResponseMessage response)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(await response.Content.ReadAsStringAsync(), Is.Empty);
        var cookie = response.Headers.GetValues("Set-Cookie").Single();
        Assert.That(cookie.StartsWith("__Host-Bola.Session=", StringComparison.Ordinal) &&
            cookie.Contains("secure") && cookie.Contains("httponly") && cookie.Contains("samesite=lax") &&
            cookie.Contains("path=/") && !cookie.Contains("expires=") && !cookie.Contains("max-age=") &&
            !cookie.Contains("domain="), Is.True, "Unexpected session cookie attributes.");
        return cookie.Split(';', 2)[0];
    }

    private static async Task AssertProjectAsync(HttpClient client, Guid project, CancellationToken token)
    {
        using var response = await client.GetAsync(Projects, token);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        Assert.That(json.RootElement.EnumerateArray().Select(element => element.GetProperty("id").GetGuid()), Is.EqualTo(new[] { project }));
    }

    private static async Task CheckProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.That(response.StatusCode, Is.EqualTo(status));
        Assert.That(response.Headers.Location, Is.Null);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(problem.RootElement.GetProperty("code").GetString(), Is.EqualTo(code));
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        internal void Advance(TimeSpan duration) => now += duration;
    }
}
