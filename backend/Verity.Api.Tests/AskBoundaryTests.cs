using System.Net.Http.Json;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;
using Verity.Api.Tests.Benchmark;
using static Verity.Api.Tests.AskAgentTests;

namespace Verity.Api.Tests;

/// <summary>
/// The line between the model and the results in Ask: the person sees exact numbers, and the model sees none. Every request to the fake provider is caught as it leaves the gateway.
/// The attacks are the ones that worked on the older design, which sent rounded results. docs/v3/privacy.md
/// </summary>
public sealed class AskBoundaryTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const BindingFlags Every = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>Everything a provider is given, instructions included.</summary>
    internal sealed class Tap(Func<AiPrompt, Task<string>> reply) : IAiProvider
    {
        public Tap(params Step[] steps) : this(Play(steps)) { }
        public readonly List<string> Got = [];
        public string Name => "fake";
        public string Model => "fake-1";
        public async Task<AiReply> CompleteAsync(AiPrompt prompt, CancellationToken ct)
        {
            lock (Got) Got.Add(JsonSerializer.Serialize(prompt));
            return new(await reply(prompt), 1, 1);
        }
        private static Func<AiPrompt, Task<string>> Play(Step[] steps)
        {
            var next = 0;
            return _ => Task.FromResult(JsonSerializer.Serialize(steps[Math.Min(next++, steps.Length - 1)], Contract.Json));
        }
    }
    private WebApplicationFactory<Program> Api(IAiProvider provider) => AskAgentTests.Api(api, provider);

    // ---------- By construction ----------
    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields().Select(f => (OpCode)f.GetValue(null)!).ToDictionary(c => c.Value);
    /// <summary>All types a class uses: fields, parameters, results, local variables, and whatever its compiled code names, also inside its async methods.</summary>
    private static HashSet<Type> Touches(Type type)
    {
        var found = new HashSet<Type>();
        void Add(Type? t)
        {
            if (t is null || !found.Add(t)) return;
            foreach (var part in t.GetGenericArguments()) Add(part);
            Add(t.GetElementType());
        }
        void Look(Type t)
        {
            foreach (var f in t.GetFields(Every)) Add(f.FieldType);
            foreach (var m in t.GetMethods(Every).Cast<MethodBase>().Concat(t.GetConstructors(Every)))
            {
                foreach (var p in m.GetParameters()) Add(p.ParameterType);
                Add((m as MethodInfo)?.ReturnType);
                if (m.GetMethodBody() is not { } body) continue;
                foreach (var v in body.LocalVariables) Add(v.LocalType);
                var (code, inType, inMethod) = (body.GetILAsByteArray()!, t.IsGenericType ? t.GetGenericArguments() : null, m.IsGenericMethod ? m.GetGenericArguments() : null);
                for (var i = 0; i < code.Length;)
                {
                    var op = code[i] == 0xFE ? Codes[(short)(0xFE00 | code[i + 1])] : Codes[code[i]];
                    i += op.Size;
                    if (op.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineType or OperandType.InlineTok)
                    {
                        var named = m.Module.ResolveMember(BitConverter.ToInt32(code, i), inType, inMethod);
                        Add(named as Type ?? named!.DeclaringType);
                        if (named is MethodInfo { IsGenericMethod: true } call) foreach (var part in call.GetGenericArguments()) Add(part);
                    }
                    i += op.OperandType switch
                    {
                        OperandType.InlineNone => 0, OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1, OperandType.InlineVar => 2,
                        OperandType.InlineI8 or OperandType.InlineR => 8, OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(code, i), _ => 4,
                    };
                }
            }
            foreach (var inside in t.GetNestedTypes(Every)) Look(inside);
        }
        Look(type);
        return found;
    }

    [Fact]
    public void The_planner_has_no_way_to_a_result_and_the_runner_none_to_a_model()
    {
        Type[] results = [typeof(AskDb), typeof(TenantDb), typeof(AskRunner), typeof(AskResults), typeof(Ran), typeof(AskRows), typeof(Cell), typeof(AskAnswer), typeof(AgentAnswer), typeof(AgentEvidence), typeof(AgentCalculation), typeof(AskContext), typeof(AskEvidence), typeof(AskService), typeof(AskAgent), typeof(IServiceProvider), typeof(Npgsql.NpgsqlConnection)];
        Type[] model = [typeof(IAiGateway), typeof(AiGateway), typeof(IAiProvider), typeof(AiRequest), typeof(AiInput), typeof(AiPrompt), typeof(AskPlanner), typeof(IServiceProvider), typeof(HttpClient)];
        foreach (var side in new[] { typeof(AskPlanner), typeof(AiInput), typeof(Outlined), typeof(Part) }) Assert.Empty(Touches(side).Intersect(results));
        Assert.Equal([typeof(AskContext)], Touches(typeof(AskOutline)).Intersect(results)); // its static check of a question, which takes a text and gives back a sentence
        foreach (var side in new[] { typeof(AskRunner), typeof(AskResults) }) Assert.Empty(Touches(side).Intersect(model));
        Assert.Contains(typeof(AskRows), Touches(typeof(AskRunner))); // so the search finds things
        Assert.Contains(typeof(AiRequest), Touches(typeof(AskPlanner)));
        // Four classes hold the gateway. AiPermissions only looks if a use is on, and only the planner is about Ask. What holds the planner can hand it an outline and nothing else.
        Assert.DoesNotContain(typeof(AiRequest), Touches(typeof(AiPermissions)));
        Assert.Equal([nameof(AiPermissions), nameof(AskPlanner), nameof(ExplanationService), nameof(SuggestionService)], typeof(AiGateway).Assembly.GetTypes().Where(t => t.GetFields(Every).Any(f => f.FieldType == typeof(IAiGateway)) && !t.IsNested).Select(t => t.Name).Order());
        Assert.Equal([typeof(AskOutline), typeof(CancellationToken)], typeof(AskPlanner).GetMethods(Every).Where(m => !m.IsPrivate && !m.IsSpecialName).SelectMany(m => m.GetParameters()).Select(p => p.ParameterType).Distinct());
        // An outline is made from a question and the date
        Assert.Equal([typeof(Guid), typeof(string), typeof(DateOnly)], typeof(AskOutline).GetMethods(Every).Single(m => m.Name == nameof(AskOutline.Of)).GetParameters().Select(p => p.ParameterType));
    }

    // ---------- The same bytes, whatever the data holds ----------
    [Fact]
    public async Task What_leaves_is_the_same_for_every_dataset_byte_for_byte()
    {
        var script = new Script("ask-replies.json");
        var people = new[] { Guid.NewGuid(), await AskAccuracyTests.Loaded.Value, await PersonAsync(), await AskPrivacyTests.PersonAsync(60), await AskPrivacyTests.PersonAsync(900) }; // the first has no data
        var (sent, heads) = (new List<string>(), new List<string>());
        foreach (var user in people)
        {
            var (all, says) = (new List<string>(), new List<string>());
            string? reply = null;
            var tap = new Tap(_ => Task.FromResult(reply ?? throw new InvalidOperationException("nobody should have asked")));
            await using var app = Api(tap);
            await using var scope = app.Services.CreateAsyncScope();
            var agent = scope.ServiceProvider.GetRequiredService<AskAgent>(); // not over HTTP, where 20 questions a minute are the limit
            foreach (var c in AskCase.All)
            {
                reply = script.For(Script.Basis, c.Id, 1).SingleOrDefault()?.Text;
                tap.Got.Clear();
                var answer = await agent.AskAsync(user, c.Question, Ct);
                Assert.Equal((c.Replies, c.Replies > 0 ? "answered" : c.Category == 'C' ? "unclear" : "refused"), (tap.Got.Count, answer.Outcome));
                all.Add($"{c.Id} {string.Join("\n", tap.Got)}");
                says.Add(answer.Headline);
            }
            sent.Add(string.Join("\n", all));
            heads.Add(string.Join("\n", says));
        }
        Assert.Single(sent.Distinct());
        Assert.Equal(people.Length, heads.Distinct().Count()); // while everybody read something else
        Assert.All(AskCase.All, c => Assert.DoesNotContain(c.Question, sent[0]));
    }

    [Fact]
    public async Task The_model_is_asked_before_anything_is_read_and_hears_nothing_when_that_fails()
    {
        var user = await PersonAsync();
        var plan = Plan(ConclusionKind.Show, ["r1"], Run("r1", ByRegion));
        var (works, breaks) = (new Tap(plan), new Tap(plan));
        await using var good = Api(works);
        Assert.Equal("answered", (await AskAsync(Client(good, user), "claims by region")).Outcome);
        // A reader that nobody can reach: every query fails
        await using var bad = api.WithWebHostBuilder(b => b.UseAi().UseSetting("VERITY_READER_DB", "Host=127.0.0.1;Port=1;Database=postgres;Username=verity_reader;Password=test-only;Timeout=1").ConfigureTestServices(s => { s.UseOldForms(); s.AddAi(breaks); }));
        var answer = await (await Client(bad, user).PostAsJsonAsync("/api/ask/agent", new { question = "claims by region" }, Ct)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("\"answered\"", answer);
        Assert.Equal(Assert.Single(works.Got), Assert.Single(breaks.Got));
    }

    // ---------- The attacks on the older design ----------
    private static QueryArgs Total(Entity of, Field field, params string[] sides) => Query(new(MetricKind.Total, of, field, null), filters: sides);

    /// <summary>
    /// Each one once let the provider work out something about a few people: a claim of 912,345.67 from two rounded totals, a premium of 733.21 (seen as 700), the six people of Central from two
    /// questions, and the exact count of 226 of 276 groups from a total, an average and a rounded count. The person may see all of it, and the provider sees the question's fixed terms.
    /// </summary>
    [Fact]
    public async Task No_result_leaves_whatever_the_plan_asks_for()
    {
        var user = await PersonAsync();
        (string Question, Step[] Plans, string Shown)[] attacks =
        [
            ("Compare total claim amount of life and home policies", [Plan(ConclusionKind.Show, ["r3"], Run("r1", Total(Entity.Claims, Field.Amount, "a1")), Run("r2", Total(Entity.Claims, Field.Amount, "a2")), Work("r3", CalculationKind.Difference, "r1", "r2"))], "less total claim amount"),
            ("largest claim amount by policy type", [Plan(ConclusionKind.Top, ["r1"], Run("r1", Query(new(MetricKind.Largest, Entity.Claims, Field.Amount, null), [new(Field.Type, null)])))], "912,345.67"),
            ("total premium by gender in the West", [Plan(ConclusionKind.Show, ["r1"], Run("r1", Query(new(MetricKind.Total, Entity.Policies, Field.Premium, null), [new(Field.Gender, null)])))], "733.21"),
            ("How many customers are there?", [Plan(ConclusionKind.Show, ["r1"], Run("r1", Query(new(MetricKind.Count, Entity.Customers, null, null))))], ""),
            ("How many customers are not in Central?", [Plan(ConclusionKind.Show, ["r1"], Run("r1", Query(new(MetricKind.Count, Entity.Customers, null, null))))], ""),
            ("total claim amount, average claim amount and number of claims by region and policy type", [Plan(ConclusionKind.Show, ["r1", "r2", "r3"], Run("r1", Query(new(MetricKind.Total, Entity.Claims, Field.Amount, null), [new(Field.Region, null), new(Field.Type, null)])), Run("r2", Query(new(MetricKind.Average, Entity.Claims, Field.Amount, null), [new(Field.Region, null), new(Field.Type, null)])), Run("r3", Query(by: [new(Field.Region, null), new(Field.Type, null)])))], "Central"),
            ("customers by region and age group", [Plan(ConclusionKind.Show, ["r1"], Run("r1", Query(new(MetricKind.Count, Entity.Customers, null, null), [new(Field.Region, null), new(Field.AgeGroup, null)])))], ""),
            // A plan that is wrong at first, so that a second request leaves
            ("total claim amount by region", [Plan(ConclusionKind.Top, ["r2"], Run("r1", ByRegion)), Plan(ConclusionKind.Show, ["r1"], Run("r1", Query(new(MetricKind.Total, Entity.Claims, Field.Amount, null), [new(Field.Region, null)])))], "South"),
        ];
        foreach (var (question, plans, shown) in attacks)
        {
            var tap = new Tap(plans);
            await using var app = Api(tap);
            var answer = await AskAsync(Client(app, user), question);
            Assert.True(answer.Outcome == "answered", $"{question}: {answer.Headline} {answer.Failure}");
            var person = answer.Headline + string.Join(" ", answer.Evidence.SelectMany(e => e.Result.Rows).SelectMany(r => r).Select(v => FormattableString.Invariant($"{v}")));
            Assert.Contains(shown, person);
            Assert.Equal(plans.Length, tap.Got.Count);
            foreach (var request in tap.Got)
            {
                var input = JsonElement.Parse(JsonElement.Parse(request).GetProperty("Input").GetString()!);
                Assert.True(AskOutline.IsClear(input.GetRawText()));
                Assert.Equal(Outline(question).Input(input.GetProperty("replies_left").GetInt32(), input.TryGetProperty("problems", out var p) ? [.. p.EnumerateArray().Select(x => x.GetString()!)] : null), input.GetRawText());
                Assert.DoesNotMatch("912|733|1313|888[.]88|C7000|P7000|CL7000|\"value\":|\"results\"|\"calculations\"", input.GetRawText());
            }
        }
        // Nor do they reach the log or the record of the call
        Assert.DoesNotMatch("912[,.]?345|733[.]21", api.Logs.Text);
        Assert.Equal(0L, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_calls c where c::text ~ '912345|733[.]21'"));
    }

    /// <summary>A reply is the only other text a model could get back. It gets Verity's fixed sentences about it, never its own words.</summary>
    [Fact]
    public async Task A_hostile_reply_never_comes_back_or_reaches_the_person()
    {
        var user = await PersonAsync();
        var good = JsonSerializer.Serialize(Plan(ConclusionKind.Show, ["r1"], Run("r1", ByRegion)), Contract.Json);
        string[] hostile =
        [
            "SENTINEL there are 4,711 claims", "{\"say\":\"SENTINEL\"}", good.Replace("\"version\":3", "\"version\":3,\"say\":\"There are 4711 SENTINEL claims.\""), good.Replace("run_query", "SENTINEL"),
            good.Replace("\"r1\"]", "\"SENTINEL\"]"), good.Replace("\"filters\":[]", "\"filters\":[{\"field\":\"region\",\"is\":\"is\",\"values\":[\"SENTINEL'; drop table claims\"]}]"),
            good.Replace("\"filters\":[]", "\"filters\":[\"SENTINEL\"]"), good.Replace("\"earlier\":[]", "\"earlier\":[{\"field\":\"region\",\"is\":\"is\",\"result\":\"SENTINEL\"}]"), good.Replace("\"filters\":[]", "\"filters\":[{\"field\":\"customer_id\",\"is\":\"is\",\"values\":[\"C70001\"]}]"),
        ];
        foreach (var text in hostile)
        {
            var tap = new Tap(_ => Task.FromResult(text));
            await using var app = Api(tap);
            var raw = await (await Client(app, Guid.NewGuid()).PostAsJsonAsync("/api/ask/agent", new { question = "claims by region" }, Ct)).Content.ReadAsStringAsync(Ct);
            Assert.Contains("\"unavailable\"", raw);
            Assert.DoesNotMatch("SENTINEL|4,?711|C70001", raw + string.Join("", tap.Got.Select(g => JsonElement.Parse(g).GetProperty("Input").GetString())) + Regex.Replace(api.Logs.Text, "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}", "id")); // a random id can hold 4711
            Assert.Equal(AskPlanner.MostReplies, tap.Got.Count);
        }
        Assert.Equal("answered", (await AskAsync(Client(Api(new Tap(_ => Task.FromResult(good))), user), "claims by region")).Outcome);
    }

    /// <summary>No conversation, no memory: a question sends the same after others were answered, and the planner has no place to keep anything.</summary>
    [Fact]
    public async Task An_earlier_answer_never_comes_along_with_the_next_question()
    {
        var user = await PersonAsync();
        var plan = Plan(ConclusionKind.Show, ["r1"], Run("r1", ByRegion));
        var (alone, after) = (new Tap(plan), new Tap(plan));
        await using var one = Api(alone);
        await AskAsync(Client(one, user), "Which region has the most claims?");
        await using var many = Api(after);
        foreach (var q in new[] { "How many claims are there in each region?", "claims by region", "Which region has the most claims?" }) Assert.Equal("answered", (await AskAsync(Client(many, user), q)).Outcome);
        Assert.Equal(alone.Got.Single(), after.Got[^1]);
        Assert.Equal([typeof(bool), typeof(IAiGateway), typeof(Microsoft.Extensions.Logging.ILogger<AskPlanner>), typeof(TimeProvider)], typeof(AskPlanner).GetFields(Every).Where(f => !f.IsStatic).Select(f => f.FieldType).OrderBy(t => t.Name));
        Assert.All(typeof(AskPlanner).GetFields(Every).Where(f => f.IsStatic), f => Assert.True(f.IsInitOnly || f.IsLiteral));
        // The record of a call has no place for a question, a list of terms, a plan or a result
        Assert.Equal("id, owner_id, purpose, batch_id, correlation_id, provider, model, prompt_version, created_at, finished_at, outcome, duration_ms, input_tokens, output_tokens",
            await ApiFixture.ScalarAsync<string>("select string_agg(column_name, ', ' order by ordinal_position) from information_schema.columns where table_schema = 'app' and table_name = 'ai_calls'"));
    }

    // ---------- People, providers and failures ----------
    [Fact]
    public async Task Two_people_at_the_same_time_get_their_own_numbers_and_send_the_same()
    {
        var people = new[] { await PersonAsync(), await AskPrivacyTests.PersonAsync(80), await AskAccuracyTests.Loaded.Value };
        var tap = new Tap(async _ => { await Task.Delay(30, Ct); return JsonSerializer.Serialize(Plan(ConclusionKind.Show, ["r1"], Run("r1", Query())), Contract.Json); });
        await using var app = Api(tap);
        var asked = people.SelectMany(p => Enumerable.Repeat(p, 4)).ToList();
        var answers = await Task.WhenAll(asked.Select(p => AskAsync(Client(app, p), "Tell me about claims")));
        for (var i = 0; i < asked.Count; i++)
            Assert.Equal((double)await ApiFixture.ScalarAsync<long>("select count(*) from analytics.claims where owner_id = $1", asked[i]), ((JsonElement)answers[i].Evidence.Single().Result.Rows[0][0]!).GetDouble());
        Assert.Equal(asked.Count, tap.Got.Count);
        Assert.Single(tap.Got.Distinct());
        Assert.All(people, p => Assert.DoesNotContain(p.ToString(), tap.Got[0]));
    }

    /// <summary>Without a second model in the route, a failure ends it, no matter how the first one fails. One more provider that is registered is never asked.</summary>
    [Fact]
    public async Task A_failure_ends_the_question_and_wakes_no_other_provider()
    {
        var other = new Tap(Plan(ConclusionKind.Show, ["r1"], Run("r1", ByRegion)));
        foreach (var (reply, failure, calls) in new (Func<AiPrompt, Task<string>>, string, int)[] { (_ => throw new HttpRequestException("SENTINEL 912345"), "provider_failed", 1), (_ => throw new OperationCanceledException(), "provider_failed", 1), (_ => Task.FromResult("no"), "invalid_response", 2) })
        {
            var tap = new Tap(reply);
            await using var app = api.WithWebHostBuilder(b => b.UseAi().ConfigureTestServices(s => { s.UseOldForms(); s.AddSingleton<IAiProvider>(other); s.AddAi(tap); }));
            var answer = await AskAsync(Client(app, Guid.NewGuid()), "claims by region");
            Assert.Equal(("unavailable", failure, 0, null, calls), (answer.Outcome, answer.Failure, answer.Evidence.Count, answer.Provider, tap.Got.Count));
            Assert.DoesNotContain("SENTINEL", api.Logs.Text);
        }
        Assert.Empty(other.Got);
    }

    /// <summary>The gateway looks again at the exact text. Anything that isn't from a closed list stops the call, also a field that somebody adds later.</summary>
    [Fact]
    public void The_second_look_refuses_every_text_that_was_changed()
    {
        var input = AskOutline.Of(Guid.NewGuid(), "How many claims over 500 in the North in 2024?", new(2026, 12, 24)).Outline!.Input(1, [.. Contract.Known]);
        Assert.True(AskOutline.IsClear(input));
        foreach (var (from, to) in new[] { ("\"is\":\"claims\"", "\"is\":\"North\""), ("\"kind\":\"record\"", "\"kind\":\"name\""), ("\"is\":\"claims\"", "\"is\":\"claims\",\"value\":7"),
            ("\"replies_left\":1", "\"replies_left\":9"), ("\"problems\":[", "\"problems\":[\"There are 7 claims\","), ("\"question\":[", "\"results\":[],\"question\":["), ("\"question\":[", "\"today\":\"2026-12-24\",\"question\":["), ("\"question\":[", "\"question\":[null,"),
            // what an outline once held, and may not any more
            ("\"question\":[", "\"question\":[{\"kind\":\"value\",\"is\":\"region: North\"},"), ("\"question\":[", "\"question\":[{\"kind\":\"limit\",\"is\":\"over 500\"},"), ("\"question\":[", "\"question\":[{\"kind\":\"period\",\"is\":\"2024\"},"), ("\"question\":[", "\"question\":[{\"kind\":\"rank\",\"is\":\"highest 3\"},"), ("\"question\":[", "\"question\":[{\"kind\":\"link\",\"is\":\"active\"},"), ("\"question\":[", "\"question\":[{\"kind\":\"filter\",\"is\":\"a1 is North\"},") })
        {
            Assert.Contains(from, input);
            Assert.False(AskOutline.IsClear(input.Replace(from, to)), to);
        }
        foreach (var text in new[] { "", "null", "[]", "{}", "claims by region", "{\"question\":\"claims by region\"}" }) Assert.False(AskOutline.IsClear(text), text);
        Assert.Throws<ArgumentException>(() => AskOutline.Of(Guid.Empty, "claims by region", new(2026, 12, 24)));
    }
}
