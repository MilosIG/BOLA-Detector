using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;

namespace BolaDetector.Api.Registration;

internal static class RegistrationServices
{
    internal const string AntiforgeryHeader = "X-CSRF-TOKEN";

    internal static void AddPlatformRegistration(this IServiceCollection services)
    {
        services.AddAntiforgery(options =>
        {
            options.HeaderName = AntiforgeryHeader;
            options.Cookie.Name = "__Host-Bola.Antiforgery";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });
        services.Configure<IdentityOptions>(options =>
        {
            // The registration boundary counts Unicode code points and enforces the upper limit.
            options.Password.RequiredLength = 15;
            options.Password.RequiredUniqueChars = 1;
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
        });
        services.AddSingleton<RegistrationLimits>();
    }
}

internal sealed class RegistrationLimits : IDisposable
{
    private readonly PartitionedRateLimiter<IPAddress?> _addresses = PartitionedRateLimiter.Create<IPAddress?, int>(
        address => Window(address is null ? 0 : Bucket(address.ToString()), 20, TimeSpan.FromMinutes(1)));
    private readonly PartitionedRateLimiter<string> _identifiers = PartitionedRateLimiter.Create<string, int>(
        identifier => Window(Bucket(identifier), 5, TimeSpan.FromMinutes(10)));

    // Fixed-size buckets bound the number of retained partitions even for random inputs.
    internal RateLimitLease AcquireAddress(IPAddress? address) => _addresses.AttemptAcquire(address);
    internal RateLimitLease AcquireIdentifier(string identifier) => _identifiers.AttemptAcquire(identifier);

    public void Dispose()
    {
        _addresses.Dispose();
        _identifiers.Dispose();
    }

    private static int Bucket(string value)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return (digest[0] << 4) | (digest[1] >> 4);
    }

    private static RateLimitPartition<int> Window(int key, int permits, TimeSpan duration) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            QueueLimit = 0,
            Window = duration
        });
}
