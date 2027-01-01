using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>Ask from the HTTP request to the real database. Nothing is faked.</summary>
public class AskTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A new user with approved data: customers aged 20 to 79, one policy each, two claims per policy.</summary>
    private static async Task<Guid> UserWithData(int customers, int factor = 1)
    {
        var user = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString("supabase_admin"));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"""
            set session_replication_role = replica; -- skips the links to a load record, which these tests don't need
            insert into analytics.customers select '{user}', 'C' || lpad(i::text, 5, '0'), 20 + i % 60, 'female', 'North', '2024-01-01', gen_random_uuid(), i from generate_series(1, {customers}) i;
            insert into analytics.policies select '{user}', 'P' || lpad(i::text, 6, '0'), 'C' || lpad(i::text, 5, '0'), 'motor', 100, '2024-01-01', '2025-01-01', gen_random_uuid(), i from generate_series(1, {customers}) i;
            insert into analytics.claims select '{user}', 'CL' || lpad(i::text, 6, '0'), 'P' || lpad((1 + i % {customers})::text, 6, '0'), '2024-06-01', i * {factor} + 0.25, 'paid', gen_random_uuid(), i from generate_series(1, {customers * 2}) i;
            """, connection);
        await command.ExecuteNonQueryAsync(Ct);
        return user;
    }

    private async Task<HttpResponseMessage> Ask(Guid user, string question = "What is the average claim amount by age group?") =>
        await api.ClientFor(user).PostAsJsonAsync("/api/ask", new { question }, Ct);

    [Fact]
    public async Task A_follow_up_changes_the_question_before_it_and_says_what_was_asked()
    {
        var client = api.ClientFor(await UserWithData(60));
        async Task<HttpResponseMessage> Next(string question, string? after) => await client.PostAsJsonAsync("/api/ask", new { question, after }, Ct);

        var answer = await Answer(await Next("and for motor policies?", "Number of claims by region"));
        Assert.Equal(("Number of claims with policy type motor by region", true), (answer.Question, answer.Answered));
        Assert.Equal(120.0, answer.Rows.Sum(r => ((JsonElement)r[1]!).GetDouble()));
        Assert.False((await Answer(await Next("and for motor policies?", null))).Answered);
        await Refused(400, "question_refused", await Next("and by gender?", "Claims of C00001")); // the question before is checked like any other
    }

    private static async Task<AskAnswer> Answer(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AskAnswer>(Ct))!;
    }

    private static async Task Refused(int status, string code, HttpResponseMessage response)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Average_claim_by_age_group_matches_a_separate_query_and_only_counts_my_rows()
    {
        var (mine, other) = (await UserWithData(120), await UserWithData(60, factor: 1000));
        var answer = await Answer(await Ask(mine));

        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString("supabase_admin"));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand( // written by hand, on the tables themselves
            $"""
            select x.decade, round(sum(x.amount) / count(*), 2)::float8 from (
              select (select (c.age / 10) * 10 from analytics.policies p, analytics.customers c where p.owner_id = cl.owner_id and p.policy_id = cl.policy_id
                      and c.owner_id = p.owner_id and c.customer_id = p.customer_id) as decade, cl.amount from analytics.claims cl where cl.owner_id = '{mine}') x
            group by x.decade order by x.decade
            """, connection);
        var expected = new List<(string, double)>();
        await using (var reader = await command.ExecuteReaderAsync(Ct))
            while (await reader.ReadAsync(Ct)) expected.Add((reader.GetInt32(0) switch { 20 => "18-29", 70 => "70+", var d => $"{d}-{d + 9}" }, reader.GetDouble(1)));

        Assert.Equal(6, expected.Count);
        Assert.Equal(expected, answer.Rows.Select(r => (((JsonElement)r[0]!).GetString()!, ((JsonElement)r[1]!).GetDouble())));
        Assert.Equal("bar", answer.Chart);
        Assert.Equal(expected.Max(e => e.Item2), answer.KeyNumbers[0].Value);
        Assert.NotEqual(mine, other);
    }

    [Theory]
    [InlineData("select count(*) as n from ask.claims", 20)]
    [InlineData("select sum(amount) as n from ask.claims", 215)]
    [InlineData("select count(*) as n from ask.claims c join ask.policies p on p.policy_id = c.policy_id join ask.customers u on u.customer_id = p.customer_id", 20)]
    [InlineData("select count(*) as n from ask.customers where customer_id in (select customer_id from ask.policies)", 10)]
    [InlineData("with mine as (select policy_id, count(*) as k from ask.claims group by policy_id) select sum(k) as n from mine", 20)]
    public async Task Two_users_with_the_same_ids_each_get_only_their_own_totals(string sql, double expected)
    {
        var (a, b, nobody) = (await UserWithData(10), await UserWithData(10, factor: 3), Guid.NewGuid());
        var db = api.Services.GetService(typeof(AskDb)) as AskDb;
        Assert.Equal(expected, (await db!.RunAsync(a, SqlCheck.Validate(sql), Ct)).Rows[0][0]);
        Assert.Equal(sql.Contains("sum(amount)") ? 635.0 : expected, (await db.RunAsync(b, sql, Ct)).Rows[0][0]);
        Assert.Contains((await db.RunAsync(nobody, sql, Ct)).Rows[0][0], new object?[] { null, 0.0 });
        Assert.Equal(0L, await ApiFixture.ScalarAsync<long>("select count(*) from app.ask_context")); // rolled back, every time
    }

    // The checker is skipped here on purpose: what would the database do with SQL that got past it?
    [Theory]
    [InlineData("select 1) q; delete from analytics.claims; select * from (select 1")] // more than one statement
    [InlineData("select * from analytics.claims")]
    [InlineData("select * from app.ask_context")]
    [InlineData("select ask.set_tenant('00000000-0000-0000-0000-000000000001')")]
    [InlineData("select analytics.current_tenant()")]
    [InlineData("select set_config('transaction_read_only', 'off', true), ask.set_tenant('00000000-0000-0000-0000-000000000001')")]
    [InlineData("select relname from pg_catalog.pg_class")]
    [InlineData("select * from generate_series(1, 10)")]
    [InlineData("select 5000 as total_claims")] // a number the model made up
    [InlineData("select 5000 as total_claims, 'paid' as status from ask.claims limit 1")]
    [InlineData("select repeat('x', 2000000) as x, claim_id from ask.claims")] // more text than the API should hold
    [InlineData("select 1 from ask.claims a cross join ask.claims b cross join ask.claims c cross join ask.claims d cross join ask.claims e order by a.amount + b.amount")]
    public async Task Hostile_sql_that_skips_the_checker_is_still_refused(string sql)
    {
        var user = await UserWithData(60);
        await using var db = Reader();
        await Assert.ThrowsAsync<QueryRejected>(() => db.RunAsync(user, sql, Ct));
        Assert.Equal(120L, await ApiFixture.ScalarAsync<long>("select count(*) from analytics.claims where owner_id = $1", user));
        Assert.Equal(1.0, (await db.RunAsync(user, "select count(*) / 120 as n from ask.claims", Ct)).Rows[0][0]); // the pooled connection is clean again
    }

    private static AskDb Reader(string options = "") => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["VERITY_READER_DB"] = ApiFixture.ConnectionString("verity_reader") + options }).Build());

    /// <summary>Makes the database think that every row is very expensive to read, so that it refuses every plan.</summary>
    private const string Costly = ";Options=-c cpu_tuple_cost=1000000";

    [Fact]
    public async Task Slow_queries_stop_after_five_seconds_and_long_results_after_1000_rows()
    {
        var user = await UserWithData(1100);
        await using var db = Reader();
        var slow = Assert.ThrowsAsync<QueryRejected>(() => db.RunAsync(user, "select pg_catalog.pg_sleep(20)", Ct));
        var many = await db.RunAsync(user, "select customer_id from ask.customers", Ct);
        Assert.True(many.Truncated);
        Assert.Equal(AskDb.MaxRows, many.Rows.Count);
        Assert.Contains("5 seconds", (await slow).Message);
    }

    /// <summary>"c.name" on a whole row calls the function of that name, so the checker must know every function that takes a row.</summary>
    [Fact]
    public async Task No_function_can_be_called_on_a_row_by_giving_its_name_to_a_column()
    {
        var names = (await ApiFixture.ScalarAsync<string[]>(
            """
            select array_agg(distinct proname::text) from pg_proc where pronamespace = 'pg_catalog'::regnamespace and pronargs - pronargdefaults <= 1 and pronargs >= 1
               and proargtypes[0]::regtype::text in ('record', 'anyelement', '"any"', 'anycompatible', 'anynonarray', 'anycompatiblenonarray') and has_function_privilege('verity_reader', oid, 'execute')
            """)).Except(["count", "lag", "lead", "rank", "dense_rank", "percent_rank", "cume_dist", "first_value", "last_value", "mode", "concat"]).ToArray(); // counting and ranking: harmless, and good column names
        Assert.Contains("to_json", names);
        Assert.All(names, name => Assert.Throws<QueryRejected>(() => SqlCheck.Validate($"select c.{name} as a, 1 as {name} from ask.customers c")));
    }

    [Fact]
    public async Task The_reader_has_no_tenant_by_default_and_cannot_change_it_once_set()
    {
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString("verity_reader"));
        await connection.OpenAsync(Ct);
        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => new NpgsqlCommand(sql, connection).ExecuteNonQueryAsync(Ct))).SqlState;
        Assert.Equal("P0001", await Fails("select * from ask.claims"));                                 // no tenant: an error, not everyone's rows
        Assert.Equal("25006", await Fails($"select ask.set_tenant('{Guid.NewGuid()}')"));               // read-only unless the API says otherwise
        Assert.Equal("P0001", await Fails($"begin read write; select ask.set_tenant('{Guid.NewGuid()}'); select ask.set_tenant('{Guid.NewGuid()}'); select * from ask.claims"));
        await new NpgsqlCommand("rollback", connection).ExecuteNonQueryAsync(Ct);
        await new NpgsqlCommand($"begin read write; select ask.set_tenant('{Guid.NewGuid()}'); set transaction read only; select count(*) from ask.claims", connection).ExecuteNonQueryAsync(Ct);
        Assert.Equal("25001", await Fails("select set_config('transaction_read_only', 'off', true)"));   // can't be switched back
        await new NpgsqlCommand("rollback", connection).ExecuteNonQueryAsync(Ct);
        foreach (var table in new[] { "analytics.customers", "analytics.load_log", "app.batches", "app.approvers", "app.ask_context" })
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Fails($"select * from {table}"));
        Assert.Equal(3L, await ApiFixture.ScalarAsync<long>( // every table and view the reader may read, outside Postgres's own
            """
            select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.relkind in ('r', 'v', 'm', 'p') and n.nspname in ('ask', 'app', 'analytics', 'worker_api', 'public', 'storage', 'auth')
              and has_schema_privilege('verity_reader', n.oid, 'usage') and has_table_privilege('verity_reader', c.oid, 'select')
            """));
        Assert.Equal(0L, await ApiFixture.ScalarAsync<long>("select count(*) from unnest(array['insert', 'update', 'delete', 'truncate']) p, unnest(array['customers', 'policies', 'claims']) t where has_table_privilege('verity_reader', 'ask.' || t, p) or has_table_privilege('verity_ask_owner', 'analytics.' || t, p)"));
    }

    private async Task<List<(string Type, JsonElement Data)>> Follow(Guid user, string question = "How many claims are there?")
    {
        using var response = await api.ClientFor(user).PostAsJsonAsync("/api/ask/stream", new { question }, Ct);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
        return await SseParser.Create(await response.Content.ReadAsStreamAsync(Ct), (type, data) => (type, JsonDocument.Parse(data.ToArray()).RootElement)).EnumerateAsync(Ct).Select(e => e.Data).ToListAsync(Ct);
    }

    private static string Steps(IEnumerable<(string Type, JsonElement Data)> events) => string.Join(", ", events.Where(e => e.Type == "step").Select(e =>
        $"{e.Data.GetProperty("stage")} {e.Data.GetProperty("state")}"));

    [Fact]
    public async Task The_stream_tells_each_real_step_then_the_same_answer()
    {
        var user = await UserWithData(10);
        var events = await Follow(user);
        Assert.Equal("read active, read done, check active, check done, plan active, plan done, run active, run done", Steps(events));
        Assert.Equal("answer", events[^1].Type);
        Assert.Equal(JsonSerializer.Serialize(await Answer(await Ask(user, "How many claims are there?")), JsonSerializerOptions.Web), events[^1].Data.GetRawText());
        Assert.All(["select", "How many", "claims"], secret => Assert.DoesNotContain(secret, string.Concat(events[..^1].Select(e => e.Data.GetRawText()))));

        Assert.Equal("read active, read done", Steps(await Follow(user, "Average premium in 2024"))); // unclear, so no query ran
        Assert.Equal("invalid_question", Assert.Single(await Follow(user, " ")).Data.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().PostAsJsonAsync("/api/ask/stream", new { question = "How many claims?" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task An_unclear_question_gets_choices_that_work_and_an_unknown_one_a_reason_without_a_number()
    {
        var user = await UserWithData(10);
        var unclear = await Answer(await Ask(user, "Average premium in 2024"));
        Assert.True(unclear is { Answered: false, Unclear: true, Sql: null, Rows.Count: 0, KeyNumbers.Count: 0, FollowUps.Count: 3 });
        Assert.All(await Task.WhenAll(unclear.FollowUps.Select(async choice => await Answer(await Ask(user, choice)))), a => Assert.True(a.Answered));

        var unknown = await Answer(await Ask(user, "Which agent sold most?"));
        Assert.True(unknown is { Answered: false, Unclear: false, Sql: null, Rows.Count: 0 });
        Assert.Equal("The loaded data has no agents, brokers or branches.", unknown.Headline);
    }

    [Theory]
    [InlineData("Show customer C99042")]
    [InlineData("Claims of zebulon@example.com")]
    [InlineData("Claims on 14 March 2025")]
    [InlineData("What did Zebulon claim?")]
    [InlineData("Average premium of women aged 47 in 2024")]
    [InlineData("How many women aged 47 have a life policy?")]
    public async Task No_question_reaches_a_log(string question)
    {
        await Ask(Guid.NewGuid(), question);
        await Follow(Guid.NewGuid(), question);
        Assert.All([question, "Zebulon", "zebulon", "C99042", "47", "female"], part => Assert.DoesNotMatch($@"(?<![\w-]){part}(?![\w-])", api.Logs.Text));
    }

    [Theory]
    [InlineData("Show customer C99042")]
    [InlineData("Claims of zebulon@example.com")]
    [InlineData("Claims on 14 March 2025")]
    public async Task An_id_a_contact_detail_or_an_exact_day_is_refused_without_repeating_it(string question)
    {
        var response = await Ask(Guid.NewGuid(), question);
        var body = await response.Content.ReadAsStringAsync(Ct);
        await Refused(400, "question_refused", response);
        Assert.Equal("problem", Assert.Single(await Follow(Guid.NewGuid(), question)).Type); // no step either: nothing was started
        Assert.All([question, "zebulon", "C99042"], part => Assert.DoesNotContain(part, body));
    }

    /// <summary>Every connection this process opens, whatever library opens it, with the address it goes to.</summary>
    private sealed class Connections : EventListener
    {
        public ConcurrentBag<string> Opened { get; } = [];
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name is "System.Net.Sockets" or "System.Net.Http" or "System.Net.NameResolution") EnableEvents(source, EventLevel.Informational);
        }
        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName is "ConnectStart" or "RequestStart" or "ResolutionStart") Opened.Add($"{e.EventSource.Name} {string.Join(" ", e.Payload ?? new([]))}");
        }
    }

    [Fact]
    public async Task Ask_connects_to_nothing_but_the_database_whatever_happens()
    {
        var user = await UserWithData(10);
        using var connections = new Connections();
        using (var probe = new System.Net.Sockets.TcpClient()) // proof that the listener sees a connection at all
            await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(() => probe.ConnectAsync(IPAddress.Loopback, 1, Ct).AsTask());
        Assert.Contains(connections.Opened, c => c.Contains("System.Net.Sockets"));
        connections.Opened.Clear();

        await using var fresh = Reader(); // a pool of its own, so that at least one new connection has to be made
        var log = new Microsoft.Extensions.Logging.Abstractions.NullLogger<AskService>();
        var ask = new AskService(fresh, TimeProvider.System, log);
        Assert.True((await ask.AskAsync(user, "How many claims are there?", Ct)).Answered);                        // supported
        Assert.True((await ask.AskAsync(user, "Average premium in 2024", Ct)).Unclear);                            // ambiguous
        Assert.False((await ask.AskAsync(user, "Which agent sold most?", Ct)).Answered);                           // not in the data
        Assert.False((await ask.AskAsync(user, "What did Zebulon claim?", Ct)).Answered);                          // not understood
        await Assert.ThrowsAsync<Verity.Api.Domain.ApiException>(() => ask.AskAsync(user, "Show customer C99042", Ct)); // refused
        await using var costly = Reader(Costly);
        await Assert.ThrowsAsync<Verity.Api.Domain.ApiException>(() => new AskService(costly, TimeProvider.System, log).AskAsync(user, "Claims by region", Ct)); // a query that fails
        await Answer(await Ask(user, "Claims by region"));                                                         // and once over HTTP

        var port = ApiFixture.ConnectionString("x").Split("Port=")[1].Split(';')[0];
        Assert.NotEmpty(connections.Opened);
        Assert.All(connections.Opened, c => Assert.True(c.StartsWith("System.Net.Http http localhost 80 /") /* the test client, in memory */ || c.StartsWith("System.Net.Sockets") && Digits(c).Contains(port), c));
        // The address arrives as text with the socket's bytes: "InterNetworkV6:28:{213,49,...}", the first two of which are the port.
        static string Digits(string text) => text.Split('{') is [_, var bytes, ..] && bytes.Split(',') is [var high, var low, ..] ? $"{int.Parse(high) * 256 + int.Parse(low)}" : text;
    }

    [Fact]
    public void The_api_has_no_client_for_other_servers_but_the_two_adapters_that_nothing_connects() // so there is nothing to fall back to, in Ask or anywhere else. AiGatewayTests: no route to them is registered
    {
        var all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        Type[] clients = [typeof(HttpClient), typeof(HttpMessageHandler), typeof(IHttpClientFactory)];
        Assert.Equal(["ChatProvider", "CloudflareProvider", "GroqProvider"], typeof(AskService).Assembly.GetTypes().Where(t => t.GetFields(all).Select(f => f.FieldType).Concat(t.GetConstructors(all).SelectMany(c => c.GetParameters()).Select(p => p.ParameterType)).Any(used => clients.Any(c => c.IsAssignableFrom(used)))).Select(t => t.Name).Order());
    }

    [Fact]
    public async Task A_refused_plan_and_a_timeout_end_with_a_plain_reason_and_without_a_second_try()
    {
        var log = new Microsoft.Extensions.Logging.Abstractions.NullLogger<AskService>();
        List<string> steps = [];
        await using var costly = Reader(Costly);
        var refused = await Assert.ThrowsAsync<Verity.Api.Domain.ApiException>(() => new AskService(costly, TimeProvider.System, log).AskAsync(Guid.NewGuid(), "Claims by region", Ct, s => steps.Add($"{s.Stage} {s.State}")));
        Assert.Equal((422, "no_valid_query"), (refused.Status, refused.Code));
        Assert.DoesNotContain("select", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["read active", "read done", "check active", "check done", "plan active", "plan failed"], steps);

        await using var reader = Reader();
        var late = await Assert.ThrowsAsync<Verity.Api.Domain.ApiException>(() => new AskService(reader, new Hurried(), log).AskAsync(Guid.NewGuid(), "Claims by region", Ct, _ => Thread.Sleep(100)));
        Assert.Equal((504, "ask_timeout"), (late.Status, late.Code));
    }

    /// <summary>A clock on which every wait is over at once.</summary>
    private sealed class Hurried : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => base.CreateTimer(callback, state, TimeSpan.FromMilliseconds(1), period);
    }

    [Fact]
    public async Task Only_a_signed_in_user_can_ask_and_the_body_cannot_name_another_user()
    {
        var question = new { question = "How many claims?" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().PostAsJsonAsync("/api/ask", question, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.ClientWith(ApiFixture.Token(Guid.NewGuid(), role: "anon")).PostAsJsonAsync("/api/ask", question, Ct)).StatusCode);
        await Refused(400, "invalid_question", await Ask(Guid.NewGuid(), " "));
        await Refused(400, "invalid_question", await Ask(Guid.NewGuid(), new string('a', AskService.MaxQuestion + 1)));

        var victim = await UserWithData(10);
        var spoofed = await api.ClientFor(Guid.NewGuid()).PostAsJsonAsync($"/api/ask?user={victim}&owner_id={victim}", new { question = "How many claims?", userId = victim, ownerId = victim, sub = victim }, Ct);
        Assert.Equal("Number of claims: 0", (await Answer(spoofed)).Headline);
    }

    [Fact]
    public async Task Twenty_questions_a_minute_per_user()
    {
        var (busy, calm) = (Guid.NewGuid(), Guid.NewGuid());
        for (var i = 0; i < 20; i++) await Refused(400, "invalid_question", await Ask(busy, ""));
        await Refused(429, "too_many_questions", await Ask(busy, ""));
        await Refused(429, "too_many_questions", await api.ClientFor(busy).PostAsJsonAsync("/api/ask/stream", new { question = "How many claims?" }, Ct)); // one count for both
        await Refused(400, "invalid_question", await Ask(calm, ""));
    }
}
