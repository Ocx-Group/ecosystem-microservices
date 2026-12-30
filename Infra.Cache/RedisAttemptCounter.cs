using Ecosystem.Domain.Core.Caching;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Ecosystem.Infra.Cache;

/// <summary>
/// Counts in Redis, where every copy of the service sees the same. Nobody is kept from signing in because
/// Redis is down: until it is back, each copy counts on its own.
/// </summary>
public sealed class RedisAttemptCounter : IAttemptCounter, IAsyncDisposable
{
    /// <summary>The services share one Redis and their keys have no other prefix.</summary>
    private const string Prefix = "attempts:";

    private const string Add =
        "local count = redis.call('INCR', KEYS[1]) " +
        "if count == 1 then redis.call('PEXPIRE', KEYS[1], ARGV[1]) end " +
        "return count";

    private const string TakeBack =
        "if tonumber(redis.call('GET', KEYS[1]) or '0') > 0 then redis.call('DECR', KEYS[1]) end";

    private static readonly TimeSpan WarningInterval = TimeSpan.FromMinutes(1);

    private readonly Lazy<Task<ConnectionMultiplexer>> _connection;
    private readonly IAttemptCounter _fallback;
    private readonly TimeProvider _clock;
    private readonly ILogger<RedisAttemptCounter> _logger;
    private long _lastWarning;

    public RedisAttemptCounter(
        string connectionString, IAttemptCounter fallback, TimeProvider clock, ILogger<RedisAttemptCounter> logger)
    {
        _connection = new Lazy<Task<ConnectionMultiplexer>>(() => ConnectAsync(connectionString));
        _fallback = fallback;
        _clock = clock;
        _logger = logger;
    }

    public Task<long> AddAsync(string key, TimeSpan window)
        => TryAsync(
            async database => (long)await database.ScriptEvaluateAsync(
                Add, [Prefix + key], [(long)window.TotalMilliseconds]),
            () => _fallback.AddAsync(key, window));

    public Task<long> CountAsync(string key)
        => TryAsync(
            async database => (long?)await database.StringGetAsync(Prefix + key) ?? 0,
            () => _fallback.CountAsync(key));

    public Task TakeBackAsync(string key)
        => TryAsync(
            async database => !(await database.ScriptEvaluateAsync(TakeBack, [Prefix + key])).IsNull,
            async () =>
            {
                await _fallback.TakeBackAsync(key);
                return true;
            });

    public Task ClearAsync(string key)
        => TryAsync(
            database => database.KeyDeleteAsync(Prefix + key),
            async () =>
            {
                await _fallback.ClearAsync(key);
                return true;
            });

    public async ValueTask DisposeAsync()
    {
        if (_connection is { IsValueCreated: true, Value.IsCompletedSuccessfully: true })
            await (await _connection.Value).DisposeAsync();
    }

    private async Task<T> TryAsync<T>(Func<IDatabase, Task<T>> inRedis, Func<Task<T>> inMemory)
    {
        try
        {
            return await inRedis((await _connection.Value).GetDatabase());
        }
        catch (Exception ex)
        {
            Warn(ex);
            return await inMemory();
        }
    }

    /// <summary>
    /// It keeps trying to connect in the background. Meanwhile each operation fails at once, instead of
    /// making whoever is signing in wait.
    /// </summary>
    private static async Task<ConnectionMultiplexer> ConnectAsync(string connectionString)
    {
        var options = ConfigurationOptions.Parse(connectionString);
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = 2_000;
        options.AsyncTimeout = 1_000;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        return await ConnectionMultiplexer.ConnectAsync(options);
    }

    private void Warn(Exception ex)
    {
        var (now, last) = (_clock.GetUtcNow().UtcTicks, Interlocked.Read(ref _lastWarning));
        if (now - last < WarningInterval.Ticks
            || Interlocked.CompareExchange(ref _lastWarning, now, last) != last) return;
        _logger.LogWarning(ex, "Redis is not available: attempts are being counted by each copy of the service");
    }
}
