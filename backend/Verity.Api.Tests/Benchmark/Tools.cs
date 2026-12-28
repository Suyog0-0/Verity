using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests.Benchmark;

/// <summary>The database as the runner sees it. It counts, and it stops a query as AskDb does.</summary>
internal sealed class Tools(SimClock clock, Func<AskQuery, CancellationToken, Task<AskRows>> read)
{
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(5); // as the database's own limit in AskDb
    public int Executed { get; private set; }

    /// <summary>The way every benchmark run reads: Ask's builder, Ask's check and the login that can only read three views of one person.</summary>
    public static Func<AskQuery, CancellationToken, Task<AskRows>> From(AskDb db, Guid user) => (query, ct) =>
    {
        var (sql, values) = AskSql.Build(query);
        return db.RunAsync(user, SqlCheck.Validate(sql), ct, null, values);
    };

    public async Task<AskRows> ReadAsync(AskQuery query, CancellationToken ct)
    {
        var began = clock.Now;
        Executed++;
        var rows = await read(query, ct);
        return clock.Now - began > Longest ? throw new FaultException(Fault.OutOfTime) : rows;
    }
}
