using System.Globalization;
using System.Text.Json;
using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests.Benchmark;

/// <summary>
/// The only two things a step can do: read through Ask's typed query, and calculate from what was read. A model's text never becomes SQL.
/// The same query runs once for a question, however often it is asked for and whichever model asks. That is apart from the calls to models,
/// which the session counts.
/// </summary>
internal sealed class Tools(SimClock clock, Func<AskQuery, CancellationToken, Task<AskRows>> read)
{
    public const string Query = "run_query", Calculate = "calculate";
    public static readonly HashSet<string> Registered = [Query, Calculate];
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(5); // as the database's own limit in AskDb

    private readonly Dictionary<string, Cell[]> _read = [];
    public Dictionary<string, Cell[]> Results { get; } = [];
    public int Asked { get; private set; }
    public int Executed { get; private set; }
    public int Late { get; private set; }

    /// <summary>The way every benchmark run reads: Ask's builder, Ask's check and the login that can only read three views of one person.</summary>
    public static Func<AskQuery, CancellationToken, Task<AskRows>> From(AskDb db, Guid user) => (query, ct) =>
    {
        var (sql, values) = AskSql.Build(query);
        return db.RunAsync(user, SqlCheck.Validate(sql), ct, null, values);
    };

    public async Task RunAsync(IEnumerable<ToolCall> calls, CancellationToken ct)
    {
        foreach (var call in calls)
        {
            Asked++;
            Results[call.Id] = call.Calculation is { } c ? [new("", Work(c))] : await ReadAsync(call.Query!, ct);
        }
    }

    private async Task<Cell[]> ReadAsync(QueryArgs args, CancellationToken ct)
    {
        var key = JsonSerializer.Serialize(args, Contract.Json);
        if (_read.TryGetValue(key, out var known)) return known;
        var began = clock.Now;
        Executed++;
        var rows = await read(Contract.ToQuery(args), ct);
        if (clock.Now - began > Longest)
        {
            Late++;
            return [new("", null)]; // it came after the limit, so nobody uses it
        }
        var groups = args.Dimensions.Length;
        return _read[key] = [.. rows.Rows.Select(r => new Cell(string.Join(", ", r.Take(groups).Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))), r[groups] as double?))];
    }

    /// <summary>Null: a part is missing, holds several numbers, or would be divided by zero. Then there is no number to show.</summary>
    private double? Work(CalculationArgs c)
    {
        double? One(string reference) => Contract.Find(Results, reference) is [{ Value: { } value }] ? value : null;
        return (One(c.Left), One(c.Right)) switch
        {
            ({ } left, { } right) => c.Kind switch
            {
                CalculationKind.Difference => left - right,
                CalculationKind.PercentChange when left != 0 => (right - left) / left * 100,
                CalculationKind.PercentOf when right != 0 => left / right * 100,
                _ => null,
            },
            _ => null,
        };
    }
}
