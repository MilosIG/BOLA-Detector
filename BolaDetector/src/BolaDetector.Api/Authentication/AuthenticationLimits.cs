using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;

namespace BolaDetector.Api.Authentication;

internal abstract class AuthenticationLimits(int addressPermits, int identifierPermits) : IDisposable
{
    private readonly PartitionedRateLimiter<IPAddress?> _addresses = PartitionedRateLimiter.Create<IPAddress?, int>(
        address => Window(address is null ? 0 : Bucket(address.ToString()), addressPermits, TimeSpan.FromMinutes(1)));
    private readonly PartitionedRateLimiter<string> _identifiers = PartitionedRateLimiter.Create<string, int>(
        identifier => Window(Bucket(identifier), identifierPermits, TimeSpan.FromMinutes(10)));

    internal RateLimitLease AcquireAddress(IPAddress? address) => _addresses.AttemptAcquire(address);
    internal RateLimitLease AcquireIdentifier(string identifier) => _identifiers.AttemptAcquire(identifier);

    public void Dispose()
    {
        _addresses.Dispose();
        _identifiers.Dispose();
    }

    // Fixed-size buckets bound the number of partitions retained for random inputs.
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
