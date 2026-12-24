using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>Ask from the HTTP request to the real database. Only the model's reply is faked.</summary>
public class AskTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string ByAge =
        """
        select c.age_group, round(avg(cl.amount), 2) as average_claim_amount from ask.claims cl
        join ask.policies p on p.policy_id = cl.policy_id join ask.customers c on c.customer_id = p.customer_id group by c.age_group order by c.age_group
        """;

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
        api.Models.Reply(ByAge);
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
        Assert.Equal("gemini-test-1", answer.Model);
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

    private static AskDb Reader() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["VERITY_READER_DB"] = ApiFixture.ConnectionString("verity_reader") }).Build());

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

    [Fact]
    public async Task A_refused_query_goes_back_to_the_model_with_the_reason_and_three_retries_is_the_end()
    {
        var user = await UserWithData(10);
        api.Models.Reply("select * from analytics.claims");
        api.Models.Reply("select nothing_like_this from ask.claims");
        api.Models.Reply("select upper(amount) as x from ask.claims"); // passes the checker, fails in Postgres
        api.Models.Reply("select count(*) as claims from ask.claims");
        Assert.Equal("Claims: 20", (await Answer(await Ask(user))).Headline);
        Assert.Contains("Read only from ask.customers", api.Models.Prompts[^3]);
        Assert.Contains("nothing_like_this", api.Models.Prompts[^2]);
        Assert.Contains("upper(numeric)", api.Models.Prompts[^1]);

        var before = api.Models.Prompts.Count;
        for (var i = 0; i < 5; i++) api.Models.Reply("drop table ask.claims");
        await Refused(422, "no_valid_query", await Ask(user));
        Assert.Equal(before + 4, api.Models.Prompts.Count);
        api.Models.Clear();
    }

    [Fact]
    public async Task Models_fall_back_in_order_and_a_total_failure_is_said_plainly()
    {
        var user = await UserWithData(10);
        const string count = "select count(*) as claims from ask.claims";
        api.Models.Fail(HttpStatusCode.TooManyRequests);
        api.Models.Reply(count);
        Assert.Equal("gemini-test-2", (await Answer(await Ask(user))).Model);

        api.Models.Raw("not json"); // one corrective call on the same model
        api.Models.Reply(count);
        Assert.Equal("gemini-test-1", (await Answer(await Ask(user))).Model);
        Assert.Contains("matches the schema exactly", api.Models.Prompts[^1]);

        api.Models.Fail(HttpStatusCode.ServiceUnavailable);
        api.Models.Fail(HttpStatusCode.InternalServerError);
        await Refused(503, "models_unavailable", await Ask(user));

        var before = api.Models.Prompts.Count;
        api.Models.Fail(HttpStatusCode.Forbidden); // the models share the key, so the second isn't tried
        await Refused(503, "models_unavailable", await Ask(user));
        Assert.Equal(before + 1, api.Models.Prompts.Count);
        Assert.DoesNotContain("test-gemini-key", api.Logs.Text);
    }

    private async Task<List<(string Type, JsonElement Data)>> Follow(Guid user, string question = "How many claims are there?")
    {
        using var response = await api.ClientFor(user).PostAsJsonAsync("/api/ask/stream", new { question }, Ct);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
        return await SseParser.Create(await response.Content.ReadAsStreamAsync(Ct), (type, data) => (type, JsonDocument.Parse(data.ToArray()).RootElement)).EnumerateAsync(Ct).Select(e => e.Data).ToListAsync(Ct);
    }

    private static string Steps(IEnumerable<(string Type, JsonElement Data)> events) => string.Join(", ", events.Where(e => e.Type == "step").Select(e =>
        $"{e.Data.GetProperty("stage")} {e.Data.GetProperty("state")}{(e.Data.GetProperty("model").GetString() is { } model ? $" {model}" : "")}"));

    [Fact]
    public async Task The_stream_tells_each_real_step_then_the_same_answer()
    {
        var user = await UserWithData(10);
        api.Models.Fail(HttpStatusCode.ServiceUnavailable);
        api.Models.Reply("select * from analytics.claims"); // refused by the check
        api.Models.Reply("select upper(amount) as x from ask.claims"); // refused by the database, before it runs
        api.Models.Reply("select count(*) as claims from ask.claims");
        var events = await Follow(user);
        Assert.Equal(
            "model active gemini-test-1, model failed gemini-test-1, model active gemini-test-2, model done gemini-test-2, check active, check failed, " +
            "model active gemini-test-1, model done gemini-test-1, check active, check done, plan active, plan failed, " +
            "model active gemini-test-1, model done gemini-test-1, check active, check done, plan active, plan done, run active, run done", Steps(events));
        Assert.Equal("was overloaded", events[1].Data.GetProperty("note").GetString());
        Assert.Equal("Gemini", events[1].Data.GetProperty("provider").GetString());
        Assert.Equal("answer", events[^1].Type);
        api.Models.Reply("select count(*) as claims from ask.claims");
        Assert.Equal(JsonSerializer.Serialize(await Answer(await Ask(user, "How many claims are there?")), JsonSerializerOptions.Web), events[^1].Data.GetRawText());
        var steps = string.Concat(events[..^1].Select(e => e.Data.GetRawText()));
        Assert.All(["analytics", "upper", "select", "test-gemini-key", "How many"], secret => Assert.DoesNotContain(secret, steps));
    }

    [Fact]
    public async Task A_stream_that_fails_ends_with_the_same_refusal_and_never_names_a_model_it_did_not_call()
    {
        var user = await UserWithData(10);
        api.Models.Fail(HttpStatusCode.TooManyRequests);
        api.Models.Fail(HttpStatusCode.InternalServerError);
        var events = await Follow(user);
        Assert.Equal("model active gemini-test-1, model failed gemini-test-1, model active gemini-test-2, model failed gemini-test-2", Steps(events)); // the local model isn't set up
        Assert.Equal(("problem", 503, "models_unavailable"), (events[^1].Type, events[^1].Data.GetProperty("status").GetInt32(), events[^1].Data.GetProperty("code").GetString()));

        Assert.Equal("invalid_question", Assert.Single(await Follow(user, " ")).Data.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().PostAsJsonAsync("/api/ask/stream", new { question = "How many claims?" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Steps_arrive_while_the_model_works_and_leaving_stops_it()
    {
        api.Models.Hang();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ask/stream") { Content = JsonContent.Create(new { question = "How many claims?" }) };
        using (var response = await api.ClientFor(Guid.NewGuid()).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct))
        {
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
            Assert.Equal("event: step", await reader.ReadLineAsync(Ct));
            Assert.Contains("\"active\"", await reader.ReadLineAsync(Ct));
            Assert.False(api.Models.GivenUp.Task.IsCompleted);
        }
        await api.Models.GivenUp.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public async Task A_question_the_data_cannot_answer_gets_a_reason_and_no_number()
    {
        api.Models.Unanswerable("The data has no agents.");
        var answer = await Answer(await Ask(Guid.NewGuid(), "Which agent sold most?"));
        Assert.False(answer.Answered);
        Assert.Equal("The data has no agents.", answer.Headline);
        Assert.Empty(answer.Rows);
        api.Models.Unanswerable("Agents sold 1,204 policies.");
        Assert.Equal("The loaded data can’t answer that question.", (await Answer(await Ask(Guid.NewGuid(), "Which agent sold most?"))).Headline);
    }

    [Theory]
    [InlineData("What did Zebulon claim?")]
    [InlineData("What did rose claim?")]
    [InlineData("Show customer C99042")]
    [InlineData("Claims of zebulon@example.com")]
    [InlineData("Claims on 14 March 2025")]
    public async Task A_question_the_gate_refuses_reaches_no_model_and_no_log(string question)
    {
        var before = api.Models.Prompts.Count; // nothing is queued either, so a call would fail the test
        var response = await Ask(Guid.NewGuid(), question);
        var body = await response.Content.ReadAsStringAsync(Ct);
        await Refused(400, "question_not_sent", response);
        var only = Assert.Single(await Follow(Guid.NewGuid(), question)); // no step either: nothing was started
        Assert.Equal(("problem", "question_not_sent"), (only.Type, only.Data.GetProperty("code").GetString()));
        Assert.Equal(before, api.Models.Prompts.Count);
        foreach (var part in new[] { question, "Zebulon", "zebulon", "C99042" })
            Assert.All([body, only.Data.GetRawText(), api.Logs.Text], text => Assert.DoesNotContain(part, text));
        Assert.Contains("refused before any model was called", api.Logs.Text);
    }

    [Fact]
    public async Task No_result_goes_back_to_a_model_and_only_safe_follow_ups_are_offered()
    {
        var user = await UserWithData(10);
        var first = api.Models.Prompts.Count;
        api.Models.Reply("select claim_id, amount / 0 as x from ask.claims"); // fails while it runs
        api.Models.Raw(JsonSerializer.Serialize(new { answerable = true, reason = "", sql = "select claim_id, amount from ask.claims order by amount", explanation = "", followUps = new[] { "How many claims are pending?", "What did Zebulon claim?" } }));
        var answer = await Answer(await Ask(user));
        Assert.Equal("CL000001", answer.Rows[0][0]?.ToString());
        Assert.Equal(["How many claims are pending?"], answer.FollowUps);
        api.Models.Reply("select count(*) as claims from ask.claims");
        await Answer(await Ask(user, answer.FollowUps[0]));
        var sent = api.Models.Prompts[first..];
        Assert.Equal(3, sent.Count);
        Assert.All(sent, prompt => Assert.DoesNotContain("CL0", prompt));
        Assert.All(sent, prompt => Assert.DoesNotContain("20.25", prompt)); // the largest amount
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
        api.Models.Reply("select count(*) as claims from ask.claims");
        var spoofed = await api.ClientFor(Guid.NewGuid()).PostAsJsonAsync($"/api/ask?user={victim}&owner_id={victim}", new { question = "How many claims?", userId = victim, ownerId = victim, sub = victim }, Ct);
        Assert.Equal("Claims: 0", (await Answer(spoofed)).Headline);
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
