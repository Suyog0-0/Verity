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

    /// <summary>Answers what it is told to, always the same.</summary>
    private sealed class FakeProvider(Func<CancellationToken, Task<AiReply>> answer) : IAiProvider
    {
        public FakeProvider(string json) : this(_ => Task.FromResult(new AiReply(json, 12, 34))) { }
        public string Name { get; init; } = "fake";
        public string Model => "fake-1";
        public int Calls;
        public AiPrompt? Last;
        public Task<AiReply> CompleteAsync(AiPrompt prompt, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Last = prompt;
            return answer(ct);
        }
    }

    private sealed record Row(string Purpose, Guid? Batch, Guid Correlation, string Provider, string Model, string Version, string? Outcome, int? Duration, int? Input, int? Output);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static AiRequest Ask(string input = Secret) => new(AiPurpose.Ask, null, Guid.NewGuid(), "test-1", "Suggest a column.", input);

    private WebApplicationFactory<Program> With(IAiProvider? provider, string? enabled = "true", string environment = "Testing") => api.WithWebHostBuilder(b =>
    {
        b.UseEnvironment(environment);
        if (enabled is not null) b.UseSetting("AI_ENABLED", enabled);
        if (provider is not null) b.ConfigureTestServices(s => s.AddSingleton(provider));
    });

    private async Task<AiResult<Suggestion>> CallAsync(IAiProvider? provider, Guid user, AiRequest? request = null, string? enabled = "true")
    {
        await using var app = With(provider, enabled);
        return await app.Services.GetRequiredService<IAiGateway>().AskAsync<Suggestion>(user, request ?? Ask(), Ct);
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
        var user = Guid.NewGuid();
        Assert.Equal(new AiResult<Suggestion>(null, AiFailure.NotConfigured, null), await app.Services.GetRequiredService<IAiGateway>().AskAsync<Suggestion>(user, Ask(), Ct));
        Assert.Equal(0L, await CountAsync(user));
        Assert.True((await app.CreateClient().GetAsync("/health", Ct)).IsSuccessStatusCode); // V2 goes on
    }

    /// <summary>M1 connects no provider. The milestone that adds one changes this test on purpose.</summary>
    [Fact]
    public void The_API_contains_no_provider_and_no_AI_library()
    {
        var assembly = typeof(Program).Assembly;
        Assert.DoesNotContain(assembly.GetTypes(), t => t.IsClass && t.IsAssignableTo(typeof(IAiProvider)));
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a => System.Text.RegularExpressions.Regex.IsMatch(a.Name!, "(?i)openai|anthropic|genai|gemini|ollama|mistral|semantickernel|extensions\\.ai"));
    }

    [Fact]
    public async Task Nothing_about_AI_can_be_reached_or_seen_from_outside()
    {
        await using var app = With(new FakeProvider(Good));
        var client = app.CreateClient();
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.NotEmpty(routes);
        Assert.DoesNotContain(routes, r => r.RoutePattern.RawText!.Split('/').Contains("ai"));
        var seen = await client.GetFromJsonAsync<Dictionary<string, string>>("/api/config", Ct);
        Assert.Equal(["supabasePublishableKey", "supabaseUrl"], seen!.Keys.Order());
    }

    // ---------- Requests and replies ----------

    [Fact]
    public async Task A_good_reply_becomes_a_value_and_a_record_without_its_content()
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good));
        var request = new AiRequest(AiPurpose.CleaningPlan, await BatchAsync(user), Guid.NewGuid(), "plan-1", "Suggest a column.", Secret);
        using var web = new WebRequests();
        var result = await CallAsync(fake, user, request);
        Assert.Empty(web.Seen);
        Assert.Null(result.Failure);
        Assert.Equal(("region", Kind.CodeList, "N,S"), (result.Value!.Column, result.Value.Kind, string.Join(',', result.Value.Values)));
        Assert.Equal((request.Instructions, request.Input), (fake.Last!.Instructions, fake.Last.Input)); // kept apart
        var schema = fake.Last.Schema.ToJsonString();
        Assert.Contains("code_list", schema);
        Assert.Contains("\"additionalProperties\":false", schema);

        var row = await RowAsync(user);
        Assert.InRange(row.Duration!.Value, 0, 20_000);
        Assert.Equal(new Row("cleaning_plan", request.BatchId, request.CorrelationId, "fake", "fake-1", "plan-1", "succeeded", row.Duration, 12, 34), row);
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
        Assert.Equal(AiFailure.TooLarge, (await CallAsync(fake, user, Ask(new string('x', AiGateway.MaxCharacters)))).Failure);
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
        Assert.Equal(AiFailure.TimedOut, (await gateway.Gateway.AskAsync<Suggestion>(user, Ask(), Ct)).Failure);
        Assert.Equal("timed_out", (await RowAsync(user)).Outcome);
    }

    private static async Task<AiReply> Never(CancellationToken ct) { await Task.Delay(System.Threading.Timeout.Infinite, ct); return new(""); }

    private sealed class Impatient(Microsoft.Extensions.Configuration.IConfiguration config, TenantDb db, Microsoft.Extensions.Logging.ILogger<AiGateway> log, IAiProvider provider)
    {
        public AiGateway Gateway { get; } = new(config, db, log, provider) { Timeout = TimeSpan.FromMilliseconds(100) };
    }

    [Fact]
    public async Task A_person_who_leaves_stops_the_call_and_it_is_still_recorded()
    {
        var user = Guid.NewGuid();
        using var leave = new CancellationTokenSource();
        await using var app = With(new FakeProvider(ct => { leave.Cancel(); return Never(ct); }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.Services.GetRequiredService<IAiGateway>().AskAsync<Suggestion>(user, Ask(), leave.Token));
        Assert.Equal("cancelled", (await RowAsync(user)).Outcome);
    }

    [Fact]
    public async Task Without_a_record_there_is_no_call()
    {
        var fake = new FakeProvider(Good) { Name = "a name that is a sentence" }; // the table refuses it
        Assert.Equal(new AiResult<Suggestion>(null, AiFailure.Internal, null), await CallAsync(fake, Guid.NewGuid()));
        Assert.Equal(0, fake.Calls);
    }

    // ---------- Who may, and how often ----------

    [Fact]
    public async Task Only_a_known_person_with_an_own_batch_may_call()
    {
        var (user, fake) = (Guid.NewGuid(), new FakeProvider(Good));
        var (own, other) = (await BatchAsync(user), await BatchAsync(Guid.NewGuid()));
        Assert.Equal(AiFailure.NotAllowed, (await CallAsync(fake, Guid.Empty)).Failure);
        foreach (var (purpose, batch) in new (AiPurpose, Guid?)[] { (AiPurpose.CleaningPlan, other), (AiPurpose.CleaningPlan, Guid.NewGuid()), (AiPurpose.CleaningPlan, null), (AiPurpose.Ask, own), ((AiPurpose)9, null) })
            Assert.Equal(AiFailure.NotAllowed, (await CallAsync(fake, user, Ask() with { Purpose = purpose, BatchId = batch })).Failure);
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
        var results = await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(() => copies[i % 2].AskAsync<Suggestion>(user, Ask(), Ct))));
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

    /// <summary>Hears every request .NET's own web client begins.</summary>
    private sealed class WebRequests : EventListener
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Seen { get; } = new();
        protected override void OnEventSourceCreated(EventSource source) { if (source.Name == "System.Net.Http") EnableEvents(source, EventLevel.Informational); }
        protected override void OnEventWritten(EventWrittenEventArgs e) { if (e.EventName == "RequestStart") Seen.Enqueue(e.EventName); }
    }
}
