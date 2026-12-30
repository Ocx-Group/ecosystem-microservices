using System.Diagnostics;
using Ecosystem.Domain.Core.Caching;
using Ecosystem.Infra.Cache;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ecosystem.AccountService.AuthenticationTests;

/// <summary>
/// Set REDIS_TEST_CONNECTION to run them against a real Redis too. Otherwise they check that the count goes on
/// without it.
/// </summary>
public sealed class AttemptCounterTests : IAsyncLifetime
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(30);
    private static readonly string? Redis = Environment.GetEnvironmentVariable("REDIS_TEST_CONNECTION");

    private readonly List<RedisAttemptCounter> _opened = [];
    private readonly string _key = Guid.NewGuid().ToString("N");

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var counter in _opened) await counter.DisposeAsync();
    }

    public static TheoryData<string> Kinds => Redis is null ? new() { "memory", "unavailable" } : new() { "memory", "unavailable", "redis" };

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Counts_TakesBackAndClears(string kind)
    {
        var counter = Create(kind);

        Assert.Equal(1, await counter.AddAsync(_key, Window));
        Assert.Equal(2, await counter.AddAsync(_key, Window));
        await counter.TakeBackAsync(_key);
        Assert.Equal(2, await counter.AddAsync(_key, Window));
        await counter.ClearAsync(_key);
        Assert.Equal(1, await counter.AddAsync(_key, Window));
        Assert.Equal(1, await counter.AddAsync(_key + "-other", Window));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Looking_AddsNothing(string kind)
    {
        var counter = Create(kind);

        Assert.Equal(0, await counter.CountAsync(_key));
        await counter.AddAsync(_key, Window);
        await counter.AddAsync(_key, Window);

        Assert.Equal(2, await counter.CountAsync(_key));
        Assert.Equal(2, await counter.CountAsync(_key));
        await counter.ClearAsync(_key);
        Assert.Equal(0, await counter.CountAsync(_key));
    }

    /// <summary>Otherwise whoever succeeds more often than they fail would earn attempts.</summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task NeverGoesBelowZero(string kind)
    {
        var counter = Create(kind);

        for (var i = 0; i < 3; i++) await counter.TakeBackAsync(_key);
        Assert.Equal(1, await counter.AddAsync(_key, Window));
        for (var i = 0; i < 3; i++) await counter.TakeBackAsync(_key);

        Assert.Equal(1, await counter.AddAsync(_key, Window));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task AttemptsAtTheSameTime_AreAllCounted(string kind)
    {
        IAttemptCounter[] copies = kind == "redis" ? [Create(kind), Create(kind)] : [Create(kind)];

        var counts = await Task.WhenAll(Enumerable.Range(0, 200)
            .Select(i => Task.Run(() => copies[i % copies.Length].AddAsync(_key, Window))));

        Assert.Equal(Enumerable.Range(1, 200).Select(i => (long)i), counts.Order());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task StartsOver_WhenTheTimeSinceTheFirstOneIsUp(string kind)
    {
        var counter = Create(kind, TimeProvider.System);
        var window = TimeSpan.FromMilliseconds(600);

        await counter.AddAsync(_key, window);
        await Task.Delay(300);
        Assert.Equal(2, await counter.AddAsync(_key, window));
        await Task.Delay(400);

        Assert.Equal(0, await counter.CountAsync(_key));
        Assert.Equal(1, await counter.AddAsync(_key, window));
    }

    /// <summary>Signing in must not become slow because of it.</summary>
    [Fact]
    public async Task WithoutRedis_NobodyWaitsAndItIsLoggedOnce()
    {
        var log = new Recorder();
        var counter = Create("unavailable", logger: log);
        await counter.AddAsync(_key, Window);

        var time = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++) await counter.AddAsync(_key, Window);

        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        Assert.Equal(102, await counter.AddAsync(_key, Window));
        Assert.Single(log.Messages);
    }

    [Fact]
    public async Task ConnectionStringThatIsWrong_DoesNotStopTheCount()
    {
        var counter = new RedisAttemptCounter(
            "host:1,nonsense=1", new MemoryAttemptCounter(new Clock()), new Clock(), NullLogger<RedisAttemptCounter>.Instance);
        _opened.Add(counter);

        Assert.Equal(1, await counter.AddAsync(_key, Window));
        Assert.Equal(2, await counter.AddAsync(_key, Window));
    }

    private IAttemptCounter Create(string kind, TimeProvider? clock = null, ILogger<RedisAttemptCounter>? logger = null)
    {
        clock ??= new Clock();
        var memory = new MemoryAttemptCounter(clock);
        if (kind == "memory") return memory;

        var counter = new RedisAttemptCounter(
            kind == "redis" ? Redis! : "127.0.0.1:1", memory, clock, logger ?? NullLogger<RedisAttemptCounter>.Instance);
        _opened.Add(counter);
        return counter;
    }

    private sealed class Recorder : ILogger<RedisAttemptCounter>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }
}
