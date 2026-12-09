using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace SnapFix.Api.Infrastructure.Web;

/// <summary>
/// Limits sign-in attempts per account (ADR 0023): <see cref="LoginRateLimitOptions.AccountPermitLimit"/> a window for each
/// normalised e-mail address, whether or not an account has it. Addresses are spread over a fixed number of buckets by a keyed
/// hash, with a key made at each start, so that any number of invented addresses holds no more than
/// <see cref="Buckets"/> limiters, and nobody can choose addresses that share another account's bucket. No address is kept.
/// </summary>
public sealed class AccountSignInLimiter : IDisposable
{
    public const int Buckets = 4096;

    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly PartitionedRateLimiter<int> _limiter;

    public AccountSignInLimiter(IOptions<LoginRateLimitOptions> options)
    {
        var limits = options.Value;
        _limiter = PartitionedRateLimiter.Create<int, int>(bucket => RateLimitPartition.GetFixedWindowLimiter(
            bucket,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.AccountPermitLimit,
                Window = TimeSpan.FromSeconds(limits.WindowSeconds),
                QueueLimit = 0,
            }));
    }

    /// <summary>Whether one more attempt for this normalised address is allowed now. It counts the attempt.</summary>
    public bool TryAcquire(string normalizedEmail)
    {
        using var lease = _limiter.AttemptAcquire(Bucket(normalizedEmail));
        return lease.IsAcquired;
    }

    internal int Bucket(string normalizedEmail)
    {
        var mac = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(normalizedEmail));
        return (int)(BinaryPrimitives.ReadUInt32LittleEndian(mac) % Buckets);
    }

    public void Dispose() => _limiter.Dispose();
}
