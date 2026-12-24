using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using Verity.Api.Application;

namespace Verity.Api.Infrastructure;

/// <summary>A result column. <c>Type</c> is "number", "date" or "text". Decimals and unit say how its numbers are written.</summary>
public sealed record AskColumn(string Name, string Type, int Decimals = 0, string Unit = "");
public sealed record AskRows(IReadOnlyList<AskColumn> Columns, IReadOnlyList<object?[]> Rows, bool Truncated);

/// <summary>
/// Runs one checked question as verity_reader, a login that can read three views and nothing else. Every question is
/// one transaction that is always rolled back.
/// </summary>
public sealed partial class AskDb(IConfiguration config) : IAsyncDisposable
{
    public const int MaxConnections = 2; // the login allows 5, and two copies of the API run during a deploy
    public const int MaxRows = 1000;
    public const int MaxCharacters = 1_000_000; // of one answer: far above 1,000 ordinary rows, far below what the server can hold
    // shortcut: a fixed planner cost, far above any sensible question on ~20,000 rows. Raise it when the data grows about tenfold.
    private const double MaxCost = 100_000;
    private static readonly HashSet<string> Tables = ["customers", "policies", "claims"];

    // Lazy: without VERITY_READER_DB the rest of the API still works.
    private readonly Lazy<NpgsqlDataSource> _source = new(() =>
        NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(config.Required("VERITY_READER_DB")) { MaxPoolSize = MaxConnections }));

    /// <summary><c>begin</c> hears "plan" and "run" as each one starts. <c>values</c> are the query's own parameters, $1 onwards.</summary>
    public async Task<AskRows> RunAsync(Guid user, string checkedSql, CancellationToken ct, Action<string>? begin = null, IReadOnlyList<object>? values = null)
    {
        begin?.Invoke("plan");
        await using var connection = await _source.Value.OpenConnectionAsync(ct);
        await connection.ExecuteAsync("begin read write", ct);
        try
        {
            await connection.ExecuteAsync("select ask.set_tenant($1)", ct, user); // the verified token's subject
            await connection.ExecuteAsync("set transaction read only", ct);       // nothing after this can write, or choose another user
            await connection.ExecuteAsync("set local statement_timeout = '5s'", ct);
            try
            {
                // The parameter matters: with one Npgsql sends the text as it is, and Postgres refuses more than one statement.
                object[] args = [.. values ?? [], MaxRows + 1L];
                var limited = $"select * from (\n{checkedSql}\n) q limit ${args.Length}";
                CheckPlan((await connection.QueryAsync($"explain (verbose, format json) {limited}", r => r.GetString(0), ct, args))[0]);
                begin?.Invoke("run");
                return await ReadAsync(connection, limited, args, ct);
            }
            catch (PostgresException e) when (Reason(e) is { } reason)
            {
                throw new QueryRejected(reason);
            }
        }
        finally
        {
            await connection.ExecuteAsync("rollback", CancellationToken.None);
        }
    }

    private static async Task<AskRows> ReadAsync(NpgsqlConnection connection, string sql, object[] args, CancellationToken ct)
    {
        // As text: an average can have more digits than a .NET decimal holds.
        await using var command = new NpgsqlCommand(sql, connection) { AllResultTypesAreUnknown = true };
        foreach (var arg in args) command.Parameters.Add(new() { Value = arg });
        await using var reader = await command.ExecuteReaderAsync(ct);
        var columns = Enumerable.Range(0, reader.FieldCount).Select(i => new AskColumn(reader.GetName(i), reader.GetDataTypeName(i) switch
        {
            "integer" or "bigint" or "smallint" or "real" or "double precision" => "number",
            var type when type.StartsWith("numeric", StringComparison.Ordinal) => "number",
            var type when type == "date" || type.StartsWith("timestamp", StringComparison.Ordinal) => "date",
            _ => "text",
        })).ToList();
        var rows = new List<object?[]>();
        var characters = 0;
        while (await reader.ReadAsync(ct))
        {
            for (var i = 0; i < columns.Count; i++) characters += reader.IsDBNull(i) ? 0 : reader.GetString(i).Length;
            if (characters > MaxCharacters) throw new QueryRejected("The result has too much text. Return fewer or shorter texts.");
            rows.Add([.. columns.Select((column, i) => reader.IsDBNull(i) ? null : column.Type == "number" ? Number(reader.GetString(i)) : (object)reader.GetString(i))]);
        }
        var truncated = rows.Count > MaxRows;
        return new(columns, truncated ? rows[..MaxRows] : rows, truncated);
    }

    private static object? Number(string text) => double.Parse(text, CultureInfo.InvariantCulture) is var value && double.IsFinite(value) ? value : null;

    /// <summary>Asks Postgres what it is about to do, and refuses anything but reading the three business tables at a sensible cost.</summary>
    public static void CheckPlan(string json)
    {
        using var document = JsonDocument.Parse(json);
        var plan = document.RootElement[0].GetProperty("Plan");
        if (plan.GetProperty("Total Cost").GetDouble() > MaxCost) throw new QueryRejected("The query would read too much. Join on the id columns and group the result.");
        // Not proof that a number is right, but an answer made only of values written in the query can't come from the data.
        if (plan.GetProperty("Output").EnumerateArray().All(o => Constant.IsMatch(o.GetString()!))) throw new QueryRejected("The result must come from the views, not from values written in the query.");
        Visit(plan);

        static void Visit(JsonElement node)
        {
            if (node.GetProperty("Node Type").GetString() is "ModifyTable" or "LockRows" or "Function Scan" or "Table Function Scan")
                throw new QueryRejected("The query may only read the views.");
            if (node.TryGetProperty("Relation Name", out var table)
                && !(node.TryGetProperty("Schema", out var schema) && schema.GetString() == "analytics" && Tables.Contains(table.GetString()!)))
                throw new QueryRejected("The query may only read the views.");
            if (node.TryGetProperty("Plans", out var children))
                foreach (var child in children.EnumerateArray()) Visit(child);
        }
    }

    [GeneratedRegex(@"^\(*(?:-?[0-9.]+|'(?:[^']|'')*'|NULL|true|false)\)*(?:::[a-z ]+)?\)*$")]
    private static partial Regex Constant { get; }

    // What may be logged about a failure. Only class 42 (unknown column, wrong types, bad grammar) is quoted: those
    // messages are about the query. Others can repeat a value from the data. Null: not the query's fault.
    private static string? Reason(PostgresException e) => e.SqlState switch
    {
        PostgresErrorCodes.QueryCanceled => "The query took longer than 5 seconds. Make it simpler.",
        PostgresErrorCodes.DivisionByZero => "Division by zero. Use nullif on the divisor.",
        ['4', '2', ..] => e.MessageText,
        ['2', '1' or '2', ..] => $"The query failed on some values (code {e.SqlState}).",
        ['2', '5', ..] => "The query may only read.",
        _ => null,
    };

    public ValueTask DisposeAsync() => _source.IsValueCreated ? _source.Value.DisposeAsync() : ValueTask.CompletedTask;
}
