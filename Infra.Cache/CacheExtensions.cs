using Ecosystem.Domain.Core.Caching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Ecosystem.Infra.Cache;

public static class CacheExtensions
{
    /// <summary>
    /// Registers the shared Redis-backed ICacheService.
    /// Call from each microservice's IoC: services.AddSharedCache(connectionString).
    /// </summary>
    public static IServiceCollection AddSharedCache(this IServiceCollection services, string redisConnectionString)
    {
        services.AddSingleton<IConnectionMultiplexer>(_ =>
            ConnectionMultiplexer.Connect(redisConnectionString));

        services.AddSingleton<ICacheService, RedisCacheService>();

        return services;
    }

    /// <summary>
    /// Registers the shared attempt counter. Without a connection string each copy of the service counts on
    /// its own. The service must register a TimeProvider.
    /// </summary>
    public static IServiceCollection AddAttemptCounter(this IServiceCollection services, string? redisConnectionString)
        => services.AddSingleton<IAttemptCounter>(provider =>
        {
            var clock = provider.GetRequiredService<TimeProvider>();
            var inMemory = new MemoryAttemptCounter(clock);
            return string.IsNullOrWhiteSpace(redisConnectionString)
                ? inMemory
                : new RedisAttemptCounter(redisConnectionString, inMemory, clock,
                    provider.GetRequiredService<ILogger<RedisAttemptCounter>>());
        });
}
