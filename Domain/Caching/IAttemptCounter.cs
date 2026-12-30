namespace Ecosystem.Domain.Core.Caching;

/// <summary>
/// Counts attempts for a while, together for every copy of a service. Whoever limits something adds the
/// attempt first and looks at the answer: this way attempts made at the same time cannot slip through.
/// </summary>
public interface IAttemptCounter
{
    /// <summary>Counts one more and returns how many there are. The time runs from the first one.</summary>
    Task<long> AddAsync(string key, TimeSpan window);

    /// <summary>How many there are, without adding any.</summary>
    Task<long> CountAsync(string key);

    /// <summary>Takes back one that should not count after all.</summary>
    Task TakeBackAsync(string key);

    Task ClearAsync(string key);
}
