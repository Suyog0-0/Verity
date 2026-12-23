using Npgsql;

namespace Verity.Api.Infrastructure;

/// <summary>
/// The only way the API reaches the database. Every call is one transaction that first tells Postgres who the
/// user is, so row-level security hides everyone else's rows even if a query forgets to filter.
/// </summary>
public sealed class TenantDb(NpgsqlDataSource source)
{
    public const int MaxConnections = 5; // the login allows 15: two copies of the API during a deploy, plus one on a laptop

    public async Task<T> RunAsync<T>(Guid userId, Func<NpgsqlConnection, Task<T>> work, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // true = this transaction only, so the pooled connection never carries a user to the next request
        await connection.ExecuteAsync("select set_config('app.user_id', $1, true)", ct, userId.ToString());
        var result = await work(connection);
        await transaction.CommitAsync(ct);
        return result; // an exception above skips the commit, which rolls everything back
    }
}

public static class NpgsqlExtensions
{
    public static async Task<int> ExecuteAsync(this NpgsqlConnection connection, string sql, CancellationToken ct, params object?[] args)
    {
        await using var command = Command(connection, sql, args);
        return await command.ExecuteNonQueryAsync(ct);
    }

    public static async Task<List<T>> QueryAsync<T>(this NpgsqlConnection connection, string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args)
    {
        await using var command = Command(connection, sql, args);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(ct)) rows.Add(map(reader));
        return rows;
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql, object?[] args)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var arg in args) command.Parameters.Add(arg as NpgsqlParameter ?? new NpgsqlParameter { Value = arg ?? DBNull.Value });
        return command;
    }
}
