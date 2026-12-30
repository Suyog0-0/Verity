using System.Diagnostics.Tracing;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>The AI gateway of V3 with a fake model: no network, no key. The fake exists only in this project.</summary>
public sealed class AiGatewayTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private const string Secret = "Rose Miller, C00017, key-very-secret";
    private const string Good = """{"column":"region","kind":"code_list","values":["N","S"]}""";
    private const int DailyLimit = 50;

    public enum Kind { CodeList, Date }
    public sealed record Suggestion(string Column, Kind Kind, string[] Values, string? Note = null);

    private sealed record Row(string Purpose, Guid? Batch, Guid Correlation, string Provider, string Model, string Version, string? Outcome, int? Duration, int? Input, int? Output);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static AiRequest Ask(Guid user, string input = Secret) => new(AiPurpose.Ask, null, Guid.NewGuid(), Inputs.Raw(input, owner: user));

    private WebApplicationFactory<Program> With(IAiProvider? provider, string? enabled = "true", string environment = "Testing") => api.WithWebHostBuilder(b =>
    {
        b.UseEnvironment(environment);
        if (enabled is not null) b.UseAi(enabled);
        if (provider is not null) b.ConfigureTestServices(s => s.AddAi(provider));
    });

    private async Task<AiResult<Suggestion>> CallAsync(IAiProvider? provider, Guid user, AiRequest? request = null, string? enabled = "true")
    {
        await using var app = With(provider, enabled);
        return await app.Services.GetRequiredService<IAiGateway>().AskAsync<Suggestion>(user, request ?? Ask(user), Ct);
    }

    private static Task<long> CountAsync(Guid user) => ApiFixture.ScalarAsync<long>("select count(*) from app.ai_calls where owner_id = $1", user);
    private static async Task<Row> RowAsync(Guid user) => JsonSerializer.Deserialize<Row>(await ApiFixture.ScalarAsync<string>(
        """
        select json_build_object('purpose', purpose, 'batch', batch_id, 'correlation', correlation_id, 'provider', provider, 'model', model, 'version', prompt_version,
                                 'outcome', outcome, 'duration', duration_ms, 'input', input_tokens, 'output', output_tokens)::text from app.ai_calls where owner_id = $1
        """, user), JsonSerializerOptions.Web)!;
    private static Task<Guid> BatchAsync(Guid owner) =>
        ApiFixture.ScalarAsync<Guid>("insert into app.batches (id, owner_id, expected_datasets) values (gen_random_uuid(), $1, array['customers']) returning id", owner);
    private static Task<long> FillAsync(Guid user, int calls, string when = "now()") => ApiFixture.ScalarAsync<long>(
        $"with n as (insert into app.ai_calls (id, owner_id, purpose, correlation_id, provider, model, prompt_version, created_at) select gen_random_uuid(), $1, 'ask', gen_random_uuid(), 'fake', 'fake-1', 'test-1', {when} from generate_series(1, $2) returning 1) select count(*) from n", user, calls);

    // ---------- The switch ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("false")]
    [InlineData("1")]
    [InlineData("yes")]
    public async Task AI_is_off_unless_the_setting_says_true(string? setting)
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good));
        Assert.Equal(new AiResult<Suggestion>(null, AiFailure.Disabled, null), await CallAsync(fake, user, enabled: setting));
        Assert.Equal((0, 0L), (fake.Calls, await CountAsync(user)));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task Switched_on_without_a_provider_it_stays_off_and_nothing_stands_in(string environment)
    {
        await using var app = With(null, environment: environment);
        Assert.Null(app.Services.GetService<IAiProvider>());
        Assert.Empty(app.Services.GetServices<AiRoute>());
        var user = Guid.NewGuid();
        Assert.Equal(new AiResult<Suggestion>(null, AiFailure.NotConfigured, null), await app.Services.GetRequiredService<IAiGateway>().AskAsync<Suggestion>(user, Ask(user), Ct));
        Assert.Equal(0L, await CountAsync(user));
        Assert.True((await app.CreateClient().GetAsync("/health", Ct)).IsSuccessStatusCode); // V2 goes on
    }

    /// <summary>The two adapters are the only ones, and they take no address of a provider. The step that connects one changes this test on purpose.</summary>
    [Fact]
    public void The_API_contains_only_the_two_adapters_and_no_AI_library()
    {
        var assembly = typeof(Program).Assembly;
        Assert.Equal(["ChatProvider", "CloudflareProvider", "GroqProvider"], assembly.GetTypes().Where(t => t.IsClass && t.IsAssignableTo(typeof(IAiProvider))).Select(t => t.Name).Order());
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a => System.Text.RegularExpressions.Regex.IsMatch(a.Name!, "(?i)openai|anthropic|genai|gemini|ollama|mistral|semantickernel|extensions\\.ai"));
    }

    [Fact]
    public async Task Nothing_about_AI_can_be_reached_or_seen_from_outside()
    {
        await using var app = With(new FakeProvider(Good));
        var client = app.CreateClient();
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.NotEmpty(routes);
        Assert.Equal(["/api/ai/permissions/", "/api/ai/permissions/{notice}", "/api/ai/permissions/{purpose}"], routes.Select(r => r.RoutePattern.RawText!).Where(r => r.Split('/').Contains("ai")).Order()); // a person's yes, and no way to a model
        var seen = await client.GetFromJsonAsync<Dictionary<string, string>>("/api/config", Ct);
        Assert.Equal(["supabasePublishableKey", "supabaseUrl"], seen!.Keys.Order());
    }

    // ---------- Requests and replies ----------

    [Fact]
    public async Task A_good_reply_becomes_a_value_and_a_record_without_its_content()
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good));
        var request = new AiRequest(AiPurpose.CleaningPlan, await BatchAsync(user), Guid.NewGuid(), Inputs.Raw(Secret, AiPurpose.CleaningPlan));
        using var web = new WebRequests();
        var result = await CallAsync(fake, user, request);
        Assert.Empty(web.Seen);
        using (var client = api.CreateClient()) await Task.Run(() => client.GetAsync("/health", TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.Single(web.Seen); // so it does hear, also in the background
        Assert.Null(result.Failure);
        Assert.Equal(("region", Kind.CodeList, "N,S"), (result.Value!.Column, result.Value.Kind, string.Join(',', result.Value.Values)));
        Assert.Equal((SuggestionService.Prompt, request.Input.Text), (fake.Last!.Instructions, fake.Last.Input)); // kept apart
        var schema = fake.Last.Schema.ToJsonString();
        Assert.Contains("code_list", schema);
        Assert.Contains("\"additionalProperties\":false", schema);

        var row = await RowAsync(user);
        Assert.InRange(row.Duration!.Value, 0, 20_000);
        Assert.Equal(new Row("cleaning_plan", request.BatchId, request.CorrelationId, "fake", "fake-1", SuggestionService.PromptVersion, "succeeded", row.Duration, 12, 34), row);
        Assert.Equal(1L, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_calls where id = $1", result.CallId!));
        await NothingLeakedAsync(user);
    }

    [Theory]
    [InlineData("Sure! Here it is")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"column":"region","kind":"code_list","values":["N"]""")] // cut off
    [InlineData("""{"column":"region","kind":"code_list"}""")] // a field is missing
    [InlineData("""{"column":null,"kind":"code_list","values":[]}""")]
    [InlineData("""{"column":"region","kind":"run_python","values":[]}""")] // not on the list
    [InlineData("""{"column":"region","kind":1,"values":[]}""")]
    [InlineData("""{"column":"region","kind":"date","values":[],"approve":true}""")] // a field nobody asked for
    [InlineData("""{"column":"region","column":"age","kind":"date","values":[]}""")]
    public async Task A_reply_with_another_structure_is_refused(string json)
    {
        var user = Guid.NewGuid();
        var result = await CallAsync(new FakeProvider(json), user);
        Assert.Equal((null, AiFailure.InvalidResponse), (result.Value, result.Failure));
        var row = await RowAsync(user);
        Assert.Equal(("invalid_response", 12), (row.Outcome, row.Input)); // the tokens were used all the same
    }

    [Fact]
    public async Task Too_much_text_is_refused_in_both_directions()
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good));
        Assert.Equal(AiFailure.TooLarge, (await CallAsync(fake, user, Ask(user, new string('x', AiGateway.MaxCharacters)))).Failure);
        Assert.Equal((0, 0L), (fake.Calls, await CountAsync(user)));
        Assert.Equal(AiFailure.InvalidResponse, (await CallAsync(new FakeProvider(Good.Replace("region", new string('x', AiGateway.MaxCharacters))), user)).Failure);
    }

    // ---------- Failures ----------

    [Fact]
    public async Task A_provider_that_fails_gives_a_reason_and_never_its_own_words()
    {
        var user = Guid.NewGuid();
        var result = await CallAsync(new FakeProvider(_ => throw new HttpRequestException(Secret)), user);
        Assert.Equal((null, AiFailure.ProviderFailed), (result.Value, result.Failure));
        Assert.Equal("provider_failed", (await RowAsync(user)).Outcome);
        Assert.Contains("HttpRequestException", api.Logs.Text);
        await NothingLeakedAsync(user);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // a provider that ignores the token
    public async Task A_provider_that_does_not_answer_is_given_up(bool listens)
    {
        var user = Guid.NewGuid();
        await using var app = With(null);
        var gateway = ActivatorUtilities.CreateInstance<Impatient>(app.Services, new FakeProvider(ct => Never(listens ? ct : default)));
        Assert.Equal(AiFailure.TimedOut, (await gateway.Gateway.AskAsync<Suggestion>(user, Ask(user), Ct)).Failure);
        Assert.Equal("timed_out", (await RowAsync(user)).Outcome);
    }

    private static async Task<AiReply> Never(CancellationToken ct) { await Task.Delay(System.Threading.Timeout.Infinite, ct); return new(""); }

    private sealed class Impatient(Microsoft.Extensions.Configuration.IConfiguration config, TenantDb db, Microsoft.Extensions.Logging.ILogger<AiGateway> log, IAiProvider provider)
    {
        private readonly AiRoute[] _routes = TestAi.Routes(provider);
        public IAiGateway Gateway => new AiGateway(config, db, log, _routes) { Timeout = TimeSpan.FromMilliseconds(100) }.SayingYes(_routes);
    }

    [Fact]
    public async Task A_person_who_leaves_stops_the_call_and_it_is_still_recorded()
    {
        var user = Guid.NewGuid();
        using var leave = new CancellationTokenSource();
        await using var app = With(new FakeProvider(ct => { leave.Cancel(); return Never(ct); }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.Services.GetRequiredService<IAiGateway>().AskAsync<Suggestion>(user, Ask(user), leave.Token));
        Assert.Equal("cancelled", (await RowAsync(user)).Outcome);
    }

    [Fact]
    public async Task Without_a_record_there_is_no_call()
    {
        var fake = new FakeProvider(Good) { Name = "a name that is a sentence" }; // the tables refuse it, so nobody can have allowed it. QuotaTests has the case of a database that fails
        Assert.Equal(new AiResult<Suggestion>(null, AiFailure.NoPermission, null), await CallAsync(fake, Guid.NewGuid()));
        Assert.Equal(0, fake.Calls);
    }

    /// <summary>Refused before it is recorded or counted, and nothing of it is logged.</summary>
    [Fact]
    public async Task Input_that_did_not_pass_the_filter_is_never_sent()
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good));
        foreach (var input in new[] { null, Inputs.Raw(Secret, cleared: false, owner: user), Inputs.Raw(Secret, AiPurpose.CleaningPlan, owner: user), Inputs.Raw(Secret), Inputs.Raw(Secret, owner: Guid.NewGuid()) }) // none, refused, filtered for something else, nobody's, and another person's
            Assert.Equal(new AiResult<Suggestion>(null, AiFailure.NotCleared, null), await CallAsync(fake, user, Ask(user) with { Input = input! }));
        Assert.Equal((0, 0L), (fake.Calls, await CountAsync(user)));
        Assert.Contains("didn't pass the privacy check", api.Logs.Text);
        Assert.DoesNotContain("Rose", api.Logs.Text);
    }

    // ---------- The names in the record ----------

    /// <summary>The first three are the candidates of docs/v3/benchmark-plan.md. A fake provider carries the names, and nobody is asked.</summary>
    [Theory]
    [InlineData("@cf/google/gemma-4-26b-a4b-it")]
    [InlineData("@cf/zai-org/glm-4.7-flash")]
    [InlineData("openai/gpt-oss-120b")]
    [InlineData("fake-1")] [InlineData("qwen3.5:9b")] [InlineData("models/Some_Model.v2")] // allowed since M1
    [InlineData("a2345678901234567890123456789012345678901234567890123456789012345678901234567890")] // 80
    public async Task A_model_is_recorded_under_its_exact_name(string model)
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good) { Model = model });
        using var web = new WebRequests();
        var result = await CallAsync(fake, user);
        Assert.Empty(web.Seen);
        Assert.Null(result.Failure);
        Assert.Equal(("fake", model, "succeeded"), await RowAsync(user) is var row ? (row.Provider, row.Model, row.Outcome) : default);
        Assert.Equal(model, await AsApiAsync("select model from app.ai_calls", user));
        Assert.Equal(false, await AsApiAsync($"select app.finish_ai_call('{result.CallId}', 'provider_failed', 1, 1, 1)", user)); // ended once and for all
    }

    [Theory]
    [InlineData("")] [InlineData(" ")] [InlineData("a b")] [InlineData(" a")] [InlineData("a ")] [InlineData("a\n")] [InlineData("a\nb")] [InlineData("a\tb")] [InlineData("a\u0000")] [InlineData("a\u0001")] [InlineData("a\u00a0b")] [InlineData("a\u200bb")]
    [InlineData("a23456789012345678901234567890123456789012345678901234567890123456789012345678901")] // 81
    [InlineData("@")] [InlineData("@cf")] [InlineData("@/a")] [InlineData("@cf/")] [InlineData("@@cf/a")] [InlineData("cf@/a")] [InlineData("a/@cf/b")] [InlineData("a@b")] [InlineData("@-cf/a")]
    [InlineData("/a")] [InlineData("a/")] [InlineData("a//b")] [InlineData("@cf//a")] [InlineData("../a")] [InlineData("a/../b")] [InlineData("a..b")] [InlineData("-a")] [InlineData("a-")] [InlineData("a/.b")] [InlineData("a\\b")]
    [InlineData("modèle")] [InlineData("https://example.com/a")] [InlineData("a?b=c")] [InlineData("a%20b")] [InlineData("a'; drop table app.ai_calls; --")] [InlineData("Rose Miller, C00017")]
    public async Task A_model_with_a_malformed_name_is_never_asked(string model)
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good) { Model = model });
        var result = await CallAsync(fake, user);
        Assert.Equal((null, null), (result.Value, result.CallId));
        Assert.Contains(result.Failure, (AiFailure?[])[AiFailure.NoPermission, AiFailure.Internal]); // nobody can allow such a name, and the database can't even read one with a zero in it
        Assert.Equal((0, 0L), (fake.Calls, await CountAsync(user)));
        Assert.DoesNotContain("Rose Miller", api.Logs.Text); // a name that isn't one may be something else
    }

    [Theory]
    [InlineData("@cf")] [InlineData("@cf/google")] [InlineData("cloudflare/google")]
    public async Task A_provider_is_not_named_like_a_model(string provider)
    {
        var fake = new FakeProvider(Good) { Name = provider };
        Assert.Equal(AiFailure.NoPermission, (await CallAsync(fake, Guid.NewGuid())).Failure);
        Assert.Equal(0, fake.Calls);
    }

    /// <summary>From the rule of M1, with its rows, to the new one. All in a transaction that is never saved.</summary>
    [Fact]
    public async Task The_migration_for_model_names_keeps_every_row_and_changes_nothing_else()
    {
        const string Everything = """
            select jsonb_build_object(
              'rows',     (select jsonb_agg(c order by id) from app.ai_calls c where owner_id = $1),
              'table',    (select jsonb_build_array(relrowsecurity, relforcerowsecurity, relacl::text, relowner) from pg_class where oid = 'app.ai_calls'::regclass),
              'columns',  (select jsonb_agg(jsonb_build_array(attname, atttypid, attnotnull, attacl::text) order by attnum) from pg_attribute where attrelid = 'app.ai_calls'::regclass),
              'policies', (select jsonb_agg(p order by policyname) from pg_policies p where schemaname = 'app' and tablename = 'ai_calls'),
              'rules',    (select jsonb_agg(jsonb_build_array(conname, pg_get_constraintdef(oid)) order by conname) from pg_constraint where conrelid = 'app.ai_calls'::regclass and conname <> 'ai_calls_model_check'),
              'indexes',  (select jsonb_agg(indexdef order by indexname) from pg_indexes where schemaname = 'app' and tablename = 'ai_calls'),
              'triggers', (select jsonb_agg(pg_get_triggerdef(oid) order by oid) from pg_trigger where tgrelid = 'app.ai_calls'::regclass),
              'functions',(select jsonb_agg(jsonb_build_array(pg_get_functiondef(oid), proacl::text, proowner) order by proname) from pg_proc where pronamespace = 'app'::regnamespace and proname like '%ai_call'))::text
            """;
        var user = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString("supabase_admin"));
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct); // never commits
        async Task<object?> Run(string sql, params object[] values)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            foreach (var v in values) command.Parameters.Add(new() { Value = v });
            return await command.ExecuteScalarAsync(Ct);
        }
        Task Add(string model) => Run("insert into app.ai_calls (id, owner_id, purpose, correlation_id, provider, model, prompt_version) values (gen_random_uuid(), $1, 'ask', gen_random_uuid(), 'fake', $2, 'test-1')", user, model);

        await Run("lock table app.ai_calls in access exclusive mode");
        // Other tests' rows may carry an "@". They are out of the way only inside this transaction.
        await Run("delete from app.ai_calls where model like '@%'");
        await Run("alter table app.ai_calls drop constraint ai_calls_model_check, add constraint ai_calls_model_check check (model ~ '^[A-Za-z0-9._:/-]{1,80}$')"); // also the way back
        foreach (var model in new[] { "fake-1", "qwen3.5:9b", "openai/gpt-oss-120b" }) await Add(model);
        await Run("update app.ai_calls set finished_at = now(), outcome = 'succeeded', duration_ms = 5 where owner_id = $1 and model = 'fake-1'", user);
        await Run("savepoint m1");
        Assert.Equal("ai_calls_model_check", (await Assert.ThrowsAsync<PostgresException>(() => Add("@cf/zai-org/glm-4.7-flash"))).ConstraintName); // what was wrong
        await Run("rollback to savepoint m1");

        var before = await Run(Everything, user);
        await Run(await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(Here())!, "../../supabase/migrations/20261231090000_ai_model_names.sql"), Ct));
        Assert.Equal(before, await Run(Everything, user));
        await Add("@cf/zai-org/glm-4.7-flash");
        Assert.Equal(4L, await Run("select count(*) from app.ai_calls where owner_id = $1", user));
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    // ---------- Who may, and how often ----------

    [Fact]
    public async Task Only_a_known_person_with_an_own_batch_may_call()
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good));
        var (own, other) = (await BatchAsync(user), await BatchAsync(Guid.NewGuid()));
        Assert.Equal(AiFailure.NotAllowed, (await CallAsync(fake, Guid.Empty)).Failure);
        foreach (var (purpose, batch) in new (AiPurpose, Guid?)[] { (AiPurpose.CleaningPlan, other), (AiPurpose.CleaningPlan, Guid.NewGuid()), (AiPurpose.CleaningPlan, null), (AiPurpose.Ask, own), ((AiPurpose)9, null) })
            Assert.Equal(AiFailure.NotAllowed, (await CallAsync(fake, user, Ask(user) with { Purpose = purpose, BatchId = batch, Input = Inputs.Raw(Secret, purpose, owner: user) })).Failure);
        Assert.Equal((0, 0L), (fake.Calls, await CountAsync(user)));
    }

    [Fact]
    public async Task The_daily_limit_holds_for_each_person_and_starts_again_the_next_day()
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good));
        await FillAsync(user, DailyLimit, "date_trunc('day', now(), 'UTC') - interval '1 second'"); // yesterday
        Assert.Null((await CallAsync(fake, user)).Failure);
        await FillAsync(user, DailyLimit - 1);
        Assert.Equal(AiFailure.LimitReached, (await CallAsync(fake, user)).Failure);
        Assert.Null((await CallAsync(fake, Guid.NewGuid())).Failure);
        Assert.Equal(2, fake.Calls);
    }

    [Fact]
    public async Task Calls_at_the_same_moment_cannot_pass_the_limit()
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good));
        await FillAsync(user, DailyLimit - 3);
        await using var one = With(fake);
        await using var two = With(fake); // two copies of the API, as during a deployment
        IAiGateway[] copies = [one.Services.GetRequiredService<IAiGateway>(), two.Services.GetRequiredService<IAiGateway>()]; // started before the rush
        var results = await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(() => copies[i % 2].AskAsync<Suggestion>(user, Ask(user), Ct))));
        Assert.Equal((3, 21), (results.Count(r => r.Failure is null), results.Count(r => r.Failure == AiFailure.LimitReached)));
        Assert.Equal((3, (long)DailyLimit), (fake.Calls, await CountAsync(user)));
    }

    // ---------- The table by itself ----------

    [Fact]
    public async Task A_person_reads_only_their_own_calls_and_ends_only_their_own_once()
    {
        var (user, other) = (Guid.NewGuid(), Guid.NewGuid());
        var id = (await CallAsync(new FakeProvider(Good), user)).CallId!.Value;
        var open = await ApiFixture.ScalarAsync<Guid>("insert into app.ai_calls (id, owner_id, purpose, correlation_id, provider, model, prompt_version) values (gen_random_uuid(), $1, 'ask', gen_random_uuid(), 'fake', 'fake-1', 'test-1') returning id", user);
        Assert.Equal(2L, await AsApiAsync("select count(*) from app.ai_calls", user));
        Assert.Equal(0L, await AsApiAsync("select count(*) from app.ai_calls", other));
        Assert.Equal(0L, await AsApiAsync("select count(*) from app.ai_calls", null));
        Assert.Equal(false, await AsApiAsync($"select app.finish_ai_call('{open}', 'succeeded', 1, 1, 1)", other));
        Assert.Equal(true, await AsApiAsync($"select app.finish_ai_call('{open}', 'succeeded', 1, 1, 1)", user));
        Assert.Equal(false, await AsApiAsync($"select app.finish_ai_call('{id}', 'provider_failed', 1, 1, 1)", user)); // already ended
        Assert.Equal("not_allowed", await AsApiAsync("select app.start_ai_call(gen_random_uuid(), 'ask', null, gen_random_uuid(), 'fake', 'fake-1', 'test-1')", null));
    }

    [Theory]
    [InlineData("verity_api", "insert into app.ai_calls default values")]
    [InlineData("verity_api", "update app.ai_calls set outcome = null")]
    [InlineData("verity_api", "delete from app.ai_calls")]
    [InlineData("verity_worker", "select * from app.ai_calls")]
    [InlineData("verity_reader", "select * from app.ai_calls")]
    [InlineData("verity_worker", "select app.start_ai_call(gen_random_uuid(), 'ask', null, gen_random_uuid(), 'x', 'x', 'x')")]
    [InlineData("verity_reader", "select app.finish_ai_call(gen_random_uuid(), 'succeeded', 1, 1, 1)")]
    public async Task Nobody_writes_the_record_directly_and_workers_have_no_part_in_it(string role, string sql) =>
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => AsApiAsync(sql, Guid.NewGuid(), role))).SqlState);

    private static async Task<object?> AsApiAsync(string sql, Guid? user, string role = "verity_api")
    {
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString(role));
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct); // never commits
        if (user is not null) await connection.ExecuteAsync("select set_config('app.user_id', $1, true)", Ct, user.ToString());
        return await new NpgsqlCommand(sql, connection).ExecuteScalarAsync(Ct);
    }

    private async Task NothingLeakedAsync(Guid user)
    {
        var row = await ApiFixture.ScalarAsync<string>("select string_agg(c::text, ' ') from app.ai_calls c where owner_id = $1", user);
        Assert.All(["Rose", "C00017", "very-secret", "Suggest a column", "region"], word => { Assert.DoesNotContain(word, row); });
        Assert.All(["Rose", "C00017", "very-secret", "Suggest a column"], word => { Assert.DoesNotContain(word, api.Logs.Text); });
    }

    /// <summary>Hears every request .NET's own web client begins, also in the background, if it comes from the test that made this. Other tests run at the same time.</summary>
    internal sealed class WebRequests : EventListener
    {
        private static readonly AsyncLocal<WebRequests?> Here = new();
        public WebRequests() => Here.Value = this;
        public System.Collections.Concurrent.ConcurrentQueue<string> Seen { get; } = new();
        protected override void OnEventSourceCreated(EventSource source) { if (source.Name == "System.Net.Http") EnableEvents(source, EventLevel.Informational); }
        protected override void OnEventWritten(EventWrittenEventArgs e) { if (e.EventName == "RequestStart" && Here.Value == this) Seen.Enqueue(e.Payload![1]!.ToString()!); /* the host */ }
    }
}
