using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Claims.Infrastructure.RateLimiting;

public sealed class RateLimitOptions
{
    public const string Section = "RateLimit";

    public int PermitLimit { get; set; } = 100;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

public sealed record ThrottleDecision(bool Allowed, TimeSpan RetryAfter);

public interface IRequestThrottle
{
    ValueTask<ThrottleDecision> AcquireAsync(string partition, CancellationToken cancellationToken);
}

/// <summary>Fixed window limiter for a single process. Used without Redis, and as the fallback when Redis is down.</summary>
public sealed class LocalRequestThrottle(IOptions<RateLimitOptions> options) : IRequestThrottle, IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(partition =>
        RateLimitPartition.GetFixedWindowLimiter(partition, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = options.Value.PermitLimit,
            Window = options.Value.Window,
            QueueLimit = 0,
        }));

    public ValueTask<ThrottleDecision> AcquireAsync(string partition, CancellationToken cancellationToken)
    {
        using var lease = _limiter.AttemptAcquire(partition);
        var retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : options.Value.Window;
        return ValueTask.FromResult(new ThrottleDecision(lease.IsAcquired, retryAfter));
    }

    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// Fixed window limiter shared by every pod. The built-in ASP.NET Core limiter counts per process, so its real
/// limit would grow with the replica count. A Redis outage degrades to per-process limits, not to downtime.
/// </summary>
public sealed class RedisRequestThrottle(IConnectionMultiplexer redis, LocalRequestThrottle fallback, IOptions<RateLimitOptions> options, ILogger<RedisRequestThrottle> logger)
    : IRequestThrottle
{
    /// <summary>Counts and sets the expiry in one step, so a crash cannot leave a counter that never expires.</summary>
    private const string Script = """
        local count = redis.call('INCR', KEYS[1])
        if count == 1 then redis.call('PEXPIRE', KEYS[1], ARGV[1]) end
        return { count, redis.call('PTTL', KEYS[1]) }
        """;

    public async ValueTask<ThrottleDecision> AcquireAsync(string partition, CancellationToken cancellationToken)
    {
        try
        {
            var result = (RedisResult[]?)await redis.GetDatabase().ScriptEvaluateAsync(
                Script,
                [$"claims:rate:{partition}"],
                [(long)options.Value.Window.TotalMilliseconds]);
            return new ThrottleDecision((long)result![0] <= options.Value.PermitLimit, TimeSpan.FromMilliseconds(Math.Max(0, (long)result[1])));
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            logger.LogWarning(exception, "Redis is unavailable, so rate limits are per process for now");
            return await fallback.AcquireAsync(partition, cancellationToken);
        }
    }
}
