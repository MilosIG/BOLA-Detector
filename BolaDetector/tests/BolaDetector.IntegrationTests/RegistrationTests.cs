using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BolaDetector.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MySqlConnector;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

[TestFixture]
public sealed class RegistrationTests
{
    private const string Register = "/api/auth/register";
    private const string ValidEmail = "test@example.invalid";
    private const string Passphrase = "  synthetic registration phrase  ";
    private const string NoDatabase = "Server=127.0.0.1;Port=1;Database=bola;User ID=unavailable;Connection Timeout=1";

    [TestCase("", 400, "invalid_body")]
    [TestCase("{", 400, "invalid_body")]
    [TestCase("null", 400, "invalid_body")]
    [TestCase("{\"password\":\"synthetic registration phrase\"}", 400, "invalid_email")]
    [TestCase("{\"email\":null,\"password\":\"synthetic registration phrase\"}", 400, "invalid_email")]
    [TestCase("{\"email\":\"  \",\"password\":\"synthetic registration phrase\"}", 400, "invalid_email")]
    [TestCase("{\"email\":\"not-an-email\",\"password\":\"synthetic registration phrase\"}", 400, "invalid_email")]
    [TestCase("{\"email\":\"test@example.invalid\"}", 400, "invalid_password")]
    [TestCase("{\"email\":\"test@example.invalid\",\"password\":null}", 400, "invalid_password")]
    [TestCase("{\"email\":\"test@example.invalid\",\"password\":\"\"}", 400, "invalid_password")]
    [TestCase("{\"email\":\"test@example.invalid\",\"password\":\"too short\"}", 400, "invalid_password")]
    [TestCase("{\"email\":\"test@example.invalid\",\"password\":\"passwordpassword\"}", 400, "invalid_password")]
    [TestCase("{\"email\":\"test@example.invalid\",\"password\":\"synthetic registration phrase\",\"role\":\"admin\"}", 400, "invalid_body")]
    [TestCase("{\"email\":\"test@example.invalid\",\"password\":\"synthetic registration phrase\",\"ownerUserId\":\"someone\"}", 400, "invalid_body")]
    public async Task InvalidInputNeverNeedsAnIdentityStore(string json, int status, string code)
    {
        await using var factory = CreateFactory(NoDatabase);
        using var client = await CreateBrowserAsync(factory);
        using var response = await client.PostAsync(Register, new StringContent(json, Encoding.UTF8, "application/json"));
        await AssertProblemAsync(response, status, code);
    }

    [Test]
    public async Task RejectsOversizeWrongContentTypeAndMissingAntiforgery()
    {
        await using var factory = CreateFactory(NoDatabase);
        using var client = await CreateBrowserAsync(factory);
        using var email = await client.PostAsJsonAsync(Register, new { email = new string('a', 250) + "@example.invalid", password = Passphrase });
        await AssertProblemAsync(email, 400, "invalid_email");
        using var password = await client.PostAsJsonAsync(Register, new { email = ValidEmail, password = new string('z', 129) });
        await AssertProblemAsync(password, 400, "invalid_password");
        using var content = await client.PostAsync(Register, new StringContent("{}", Encoding.UTF8, "text/plain"));
        await AssertProblemAsync(content, 415, "unsupported_media_type");
        using var large = await client.PostAsync(Register, new StringContent(new string('x', 4097), Encoding.UTF8, "application/json"));
        await AssertProblemAsync(large, 413, "body_too_large");
        using var noToken = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        using var noCsrf = await noToken.PostAsJsonAsync(Register, new { email = ValidEmail, password = Passphrase });
        await AssertProblemAsync(noCsrf, 400, "invalid_antiforgery");
        using var cleartext = factory.CreateClient(new() { BaseAddress = new Uri("http://localhost"), AllowAutoRedirect = false });
        using var insecure = await cleartext.PostAsJsonAsync(Register, new { email = ValidEmail, password = Passphrase });
        await AssertProblemAsync(insecure, 400, "https_required");
    }

    [Test]
    public async Task LegacyRoutesAreAbsentAndTestIdentityCannotAuthenticate()
    {
        await using var factory = CreateFactory(NoDatabase);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        foreach (var path in new[] { "/auth/register", "/auth/login", "/auth/refresh", "/auth/manage/info", "/auth/manage/2fa",
            "/auth/resetPassword", "/auth/forgotPassword", "/auth/resendConfirmationEmail" })
        {
            using var response = await client.PostAsJsonAsync(path, new { email = ValidEmail, password = Passphrase });
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), path);
        }

        foreach (var path in new[] { "/auth/confirmEmail", "/auth/manage/info" })
        {
            using var response = await client.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), path);
        }

        client.DefaultRequestHeaders.Add("X-Test-User", "synthetic");
        using var projects = await client.GetAsync("/api/projects");
        Assert.That(projects.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task RegistrationIsDisabledWithoutOptIn()
    {
        await using var factory = CreateFactory(NoDatabase, enabled: false);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        using var register = await client.PostAsJsonAsync(Register, new { email = ValidEmail, password = Passphrase });
        using var antiforgery = await client.GetAsync("/api/auth/antiforgery");
        Assert.That(register.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(antiforgery.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task AddressLimiterRejectsRequestsBeforeAccountCreation()
    {
        await using var factory = CreateFactory(NoDatabase);
        using var client = await CreateBrowserAsync(factory);
        for (var index = 0; index < 20; index++)
        {
            using var rejected = await client.PostAsJsonAsync(Register, new { email = ValidEmail, password = "" });
            Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        using var limited = await client.PostAsJsonAsync(Register, new { email = ValidEmail, password = Passphrase });
        await AssertProblemAsync(limited, 429, "registration_throttled");
        Assert.That(limited.Headers.RetryAfter, Is.Not.Null);
    }

    [Test]
    public async Task LiveMySqlCommitsOneAccountPerNormalizedEmailIncludingConcurrentRequests()
    {
        var supplied = Environment.GetEnvironmentVariable("BOLA_PERSISTENCE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied))
        {
            Assert.Ignore("Set BOLA_PERSISTENCE_TEST_CONNECTION for local registration write verification.");
        }

        var settings = new MySqlConnectionStringBuilder(supplied);
        Assert.That(settings.Server, Is.EqualTo("127.0.0.1"));
        Assert.That(settings.Port, Is.EqualTo(3310));
        Assert.That(settings.Database, Is.EqualTo("bola"));
        Assert.That(settings.UserID, Is.EqualTo("bola"));
        var email = $"registration-{Guid.NewGuid():N}@example.invalid";
        var concurrentEmail = $"registration-{Guid.NewGuid():N}@example.invalid";
        var names = new[] { email.ToUpperInvariant(), concurrentEmail.ToUpperInvariant() };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(timeout.Token);
        Assert.That(connection.ServerVersion, Does.StartWith("8.4.13"));
        var baseline = await MySqlPersistenceTests.SnapshotDatabaseAsync(connection, timeout.Token);

        var barrier = new ConcurrentRegistrationValidator(concurrentEmail);
        await using var factory = CreateFactory(settings.ConnectionString, barrier);
        await using (var preflight = factory.Services.CreateAsyncScope())
        {
            var context = preflight.ServiceProvider.GetRequiredService<BolaDbContext>();
            Assert.That(await context.Users.AnyAsync(user => names.Contains(user.NormalizedUserName!) ||
                names.Contains(user.NormalizedEmail!), timeout.Token), Is.False);
            var divergent = await context.Users.CountAsync(user =>
                user.NormalizedEmail == null || user.NormalizedUserName == null ||
                user.NormalizedEmail != user.NormalizedUserName, timeout.Token);
            TestContext.Progress.WriteLine($"Legacy Identity rows outside the normalized email-as-username invariant: {divergent}.");
        }

        try
        {
            using var first = await CreateBrowserAsync(factory);
            using var second = await CreateBrowserAsync(factory);
            using var rejected = await first.PostAsJsonAsync(Register, new { email, password = "short" }, timeout.Token);
            Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            await using (var read = factory.Services.CreateAsyncScope())
            {
                var context = read.ServiceProvider.GetRequiredService<BolaDbContext>();
                Assert.That(await context.Users.AnyAsync(user => names.Contains(user.NormalizedUserName!), timeout.Token), Is.False);
            }

            using var created = await first.PostAsJsonAsync(Register, new { email = $" {email} ", password = Passphrase }, timeout.Token);
            using var duplicate = await first.PostAsJsonAsync(Register, new { email, password = Passphrase }, timeout.Token);
            using var caseVariant = await second.PostAsJsonAsync(Register, new { email = email.ToUpperInvariant(), password = Passphrase }, timeout.Token);
            var concurrent = await Task.WhenAll(
                first.PostAsJsonAsync(Register, new { email = concurrentEmail, password = Passphrase }, timeout.Token),
                second.PostAsJsonAsync(Register, new { email = concurrentEmail.ToUpperInvariant(), password = Passphrase }, timeout.Token));
            using var raceFirst = concurrent[0];
            using var raceSecond = concurrent[1];
            foreach (var response in new[] { created, duplicate, caseVariant, raceFirst, raceSecond })
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
                Assert.That(response.Headers.Contains("Set-Cookie"), Is.False);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                Assert.That(json.RootElement.EnumerateObject().Select(property => property.Name), Is.EqualTo(new[] { "message" }));
                Assert.That(json.RootElement.GetProperty("message").GetString(), Is.EqualTo("Registration request accepted."));
            }

            await using var verified = factory.Services.CreateAsyncScope();
            var database = verified.ServiceProvider.GetRequiredService<BolaDbContext>();
            var users = verified.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var rows = await database.Users.AsNoTracking()
                .Where(user => names.Contains(user.NormalizedUserName!)).ToListAsync(timeout.Token);
            Assert.That(rows.Select(user => user.NormalizedUserName), Is.EquivalentTo(names));
            Assert.That(rows.Single(user => user.NormalizedUserName == names[0]).Email, Is.EqualTo(email));
            foreach (var user in rows)
            {
                Assert.That(user.Email, Is.EqualTo(user.UserName));
                Assert.That(user.NormalizedEmail, Is.EqualTo(user.NormalizedUserName));
                Assert.That(user.EmailConfirmed, Is.False);
                Assert.That(user.SecurityStamp, Is.Not.Null.And.Not.Empty);
                Assert.That(user.PasswordHash, Is.Not.Null.And.Not.Empty.And.Not.EqualTo(Passphrase));
                Assert.That(await users.CheckPasswordAsync(user, Passphrase), Is.True);
                Assert.That(await users.CheckPasswordAsync(user, Passphrase.Trim()), Is.False);
                Assert.That(await users.GetClaimsAsync(user), Is.Empty);
                Assert.That(await database.Set<IdentityUserRole<string>>().AnyAsync(role => role.UserId == user.Id, timeout.Token), Is.False);
            }

            TestContext.Progress.WriteLine("Live MySQL verified committed registration, standard password verification and one account after the synchronized duplicate insert race.");
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<BolaDbContext>();
            var candidates = database.Users.Where(user => names.Contains(user.NormalizedUserName!));
            var ids = await candidates.Select(user => user.Id).ToArrayAsync(cleanup.Token);
            foreach (var id in ids)
            {
                await candidates.Where(user => user.Id == id).ExecuteDeleteAsync(cleanup.Token);
            }

            Assert.That(await database.Users.AnyAsync(user => names.Contains(user.NormalizedUserName!) ||
                names.Contains(user.NormalizedEmail!), cleanup.Token), Is.False, "Synthetic account cleanup failed.");
            Assert.That(await MySqlPersistenceTests.SnapshotDatabaseAsync(connection, cleanup.Token), Is.EqualTo(baseline));
            TestContext.Progress.WriteLine("Registration fixtures removed. All 19 table definitions and row counts match the baseline.");
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(string connection, ConcurrentRegistrationValidator? barrier = null,
        bool enabled = true) => CreatePlatformFactory(connection, enabled, configure: barrier is null
            ? null : services => services.AddSingleton<IUserValidator<IdentityUser>>(barrier));

    internal static WebApplicationFactory<Program> CreatePlatformFactory(string connection, bool enabled = true,
        string? keyRing = null, bool allowUnconfirmed = false, Action<IServiceCollection>? configure = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = connection,
                // Test hosts must not require permission to write to the machine's Windows Event Log.
                ["Logging:EventLog:LogLevel:Default"] = "None",
                ["Registration:Enabled"] = enabled.ToString(),
                ["Session:KeyRingPath"] = keyRing,
                ["Session:AllowUnconfirmedDevelopmentAccounts"] = allowUnconfirmed.ToString()
            }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<BolaDbContext>>();
                services.RemoveAll<DbContextOptions>();
                services.RemoveAll<IDbContextFactory<BolaDbContext>>();
                services.RemoveAll<BolaDbContext>();
                services.AddDbContextFactory<BolaDbContext>(options =>
                    options.UseMySql(connection, new MySqlServerVersion(new Version(8, 4, 13))), ServiceLifetime.Scoped);
                if (keyRing is null)
                {
                    services.AddDataProtection().UseEphemeralDataProtectionProvider();
                }

                configure?.Invoke(services);
            });
        });

    private static async Task<HttpClient> CreateBrowserAsync(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        using var response = await client.GetAsync("/api/auth/antiforgery");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Headers.GetValues("Set-Cookie").Single(), Does.StartWith("__Host-Bola.Antiforgery=")
            .And.Contain("secure").And.Contain("httponly").And.Contain("samesite=strict").And.Contain("path=/"));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", json.RootElement.GetProperty("requestToken").GetString());
        return client;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, int status, string code)
    {
        Assert.That((int)response.StatusCode, Is.EqualTo(status));
        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("application/problem+json"));
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);
        Assert.That(json.RootElement.GetProperty("code").GetString(), Is.EqualTo(code));
        Assert.That(text, Does.Not.Contain(Passphrase).And.Not.Contain("Exception"));
    }

    private sealed class ConcurrentRegistrationValidator(string email) : IUserValidator<IdentityUser>
    {
        private readonly TaskCompletionSource _bothValidated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public async Task<IdentityResult> ValidateAsync(UserManager<IdentityUser> manager, IdentityUser user)
        {
            if (string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase))
            {
                if (Interlocked.Increment(ref _arrivals) == 2)
                {
                    _bothValidated.TrySetResult();
                }

                await _bothValidated.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }

            return IdentityResult.Success;
        }
    }
}
