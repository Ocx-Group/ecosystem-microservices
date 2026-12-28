using Ecosystem.WalletService.Domain.Interfaces;
using Npgsql;

namespace Ecosystem.WalletService.Data.Locking;

/// <summary>
/// Kept in the database because the service runs in several replicas. The lock belongs to a transaction of
/// its own, so PostgreSQL releases it even if the replica dies halfway.
/// </summary>
public sealed class PostgresOperationLock : IOperationLock, IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    private readonly NpgsqlDataSource _dataSource;

    public PostgresOperationLock(string connectionString)
    {
        // Connections apart from those of the queries: whoever holds a turn still needs one of those.
        _dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = "wallet-operation-lock",
            MinPoolSize = 0,
            MaxPoolSize = 5,
            ConnectionIdleLifetime = 30,
        });
    }

    public async Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + Patience;

        while (true)
        {
            // Nobody waits holding a connection, so a burst over one account does not stop the others.
            if (await TryAcquireAsync(key, cancellationToken) is { } turn) return turn;
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Hay otra operación en curso. Inténtalo de nuevo en unos segundos.");

            await Task.Delay(Pause, cancellationToken);
        }
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    private async Task<IAsyncDisposable?> TryAcquireAsync(string key, CancellationToken cancellationToken)
    {
        var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        try
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                "SELECT pg_try_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction);
            command.Parameters.AddWithValue("key", key);

            if (await command.ExecuteScalarAsync(cancellationToken) is true) return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }
}
