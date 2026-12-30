using System.Collections.Concurrent;
using Ecosystem.Domain.Core.Caching;

namespace Ecosystem.Infra.Cache;

/// <summary>Counts only what reaches this copy of the service.</summary>
public sealed class MemoryAttemptCounter(TimeProvider clock) : IAttemptCounter
{
    private const int EntriesBeforeCleaning = 10_000;
    private static readonly TimeSpan CleaningInterval = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Entry> _entries = new();
    private long _lastCleaning;

    public Task<long> AddAsync(string key, TimeSpan window)
    {
        var now = clock.GetUtcNow();
        var entry = _entries.AddOrUpdate(key, _ => new Entry(1, now + window), (_, current) =>
            current.ExpiresAt > now ? current with { Count = current.Count + 1 } : new Entry(1, now + window));
        RemoveExpired(now);
        return Task.FromResult(entry.Count);
    }

    public Task<long> CountAsync(string key)
        => Task.FromResult(
            _entries.TryGetValue(key, out var entry) && entry.ExpiresAt > clock.GetUtcNow() ? entry.Count : 0);

    public Task TakeBackAsync(string key)
    {
        while (_entries.TryGetValue(key, out var current) && current.Count > 0
               && !_entries.TryUpdate(key, current with { Count = current.Count - 1 }, current))
        {
            // Someone else changed it in the meantime.
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync(string key)
    {
        _entries.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        var last = Interlocked.Read(ref _lastCleaning);
        if (_entries.Count < EntriesBeforeCleaning || now.UtcTicks - last < CleaningInterval.Ticks
            || Interlocked.CompareExchange(ref _lastCleaning, now.UtcTicks, last) != last) return;
        foreach (var entry in _entries.Where(entry => entry.Value.ExpiresAt <= now))
            _entries.TryRemove(entry);
    }

    private readonly record struct Entry(long Count, DateTimeOffset ExpiresAt);
}
