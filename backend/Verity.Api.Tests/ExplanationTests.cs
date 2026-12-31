using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>Explanations lead back to saved results, with and without a model. The model here is a fake that says what the test tells it to, so nothing in here measures an AI.</summary>
public class ExplanationTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Invented, with a name and a phone number where a careless explanation would repeat them.
    private const string Plan = """
        {"version": 2, "rules": [
          {"id": "Q01", "origin": "person", "dataset": "customers", "column": "region", "op": "map_values", "values": ["Rosalind Fairweather"], "becomes": "North", "expected": 40},
          {"id": "A01", "origin": "approved", "dataset": "customers", "column": "join_date", "op": "parse_dates", "formats": ["DD Mon YYYY"], "expected": 7},
          {"id": "A02", "origin": "approved", "dataset": "customers", "column": "gender", "op": "map_values", "values": ["F"], "becomes": "female", "expected": 0},
          {"id": "S02", "origin": "system", "dataset": "customers", "column": "age", "op": "set_aside", "check": "missing", "expected": 31},
          {"id": "S03", "origin": "system", "dataset": "customers", "column": "region", "op": "set_aside", "check": "unknown_category", "expected": 12, "suggestions": {"07700 900123": "x"}},
          {"id": "S04", "origin": "system", "dataset": "customers", "column": "gender", "op": "set_aside", "check": "missing", "expected": 0}]}
        """;
    private const string Warnings = """[{"dataset": "customers", "column": "age", "what": "far from Rosalind Fairweather", "count": 3}]""";
    private const string Manifest = """
        {"planVersion": 2, "totals": {"customers": {"received": 1040, "clean": 996, "set_aside": 43, "duplicates": 1, "reasons": {"missing": 31, "unknown_category": 12}}},
         "changes": {"Q01": 40, "A01": 7, "A02": 0}, "checks": [{"check": "customers.row_accounting", "passed": true}, {"check": "customers.originals_preserved", "passed": true}]}
        """;
    private static Explanations About(string[]? asked = null, params (string, long)[] failed) =>
        Explanations.Of(JsonElement.Parse(Plan[..Plan.LastIndexOf('}')] + ", \"warnings\": " + Warnings + "}"), JsonElement.Parse(Manifest), failed, (asked ?? ["customers.region"]).ToHashSet());

    // ---------- Without AI ----------
    [Fact]
    public void Every_explanation_is_a_saved_number_with_its_place_and_what_can_be_done()
    {
        var facts = About().Facts;
        Assert.Equal(
        [
            ("31 rows in customers (age) were set aside: a required value is missing.", ExplainedNeed.Record, "manifest.totals.customers.reasons.missing"),
            ("12 rows in customers (region) were set aside: a value has no known meaning.", ExplainedNeed.Answer, "manifest.totals.customers.reasons.unknown_category"),
            ("1 row in customers was removed: every column is the same as in an earlier row.", ExplainedNeed.Nothing, "manifest.totals.customers.duplicates"),
            ("40 values in customers (region) were rewritten: a known meaning was written in one way. “Rosalind Fairweather” became North.", ExplainedNeed.Nothing, "manifest.changes.Q01"),
            ("7 values in customers (join_date) were rewritten: dates were written as YYYY-MM-DD.", ExplainedNeed.Nothing, "manifest.changes.A01"),
            ("3 values in customers (age) were left as they are, but unusual. Unusual: far from Rosalind Fairweather.", ExplainedNeed.Record, "plan.facts.warnings"),
            ("2 checks passed for the cleaned files.", ExplainedNeed.Nothing, "manifest.checks"),
        ], facts.Select(f => (f.Says, f.Need, f.Source)));
        Assert.StartsWith("Your answer about this column", facts[1].Help);
        Assert.StartsWith("Look it up", About(asked: []).Facts[1].Help); // Verity had no question about it, so no answer can help
    }

    [Theory]
    [InlineData("read_whole", "age", "9 values in customers (age) were rewritten: whole numbers were written in one way.")]
    [InlineData("tidy_id", "customer_id", "9 values in customers (customer_id) were rewritten: references were written in one way.")]
    [InlineData("tidy_text", "region", "9 values in customers (region) were rewritten: characters nobody can see were removed.")]
    public void A_step_that_was_added_later_is_explained_to_the_person_and_not_to_a_model(string op, string column, string says)
    {
        var all = Explanations.Of(JsonSerializer.SerializeToElement(new { rules = new[] { new { id = "S09", origin = "system", dataset = "customers", column, op } } }),
            JsonElement.Parse("""{"totals": {"customers": {"received": 9, "clean": 9}}, "changes": {"S09": 9}}"""), [], new HashSet<string>());
        Assert.Equal(says, Assert.Single(all.Facts).Says);
        Assert.Empty(all.Sent);
    }

    [Theory]
    [InlineData("customers.region.unknown_category", 9, "9 rows in customers (region) were found by a check that didn’t pass: a value has no known meaning.", ExplainedNeed.Record)]
    [InlineData("claims.policy_id.orphan", 1, "1 row in claims (policy_id) was found by a check that didn’t pass: the row it belongs to doesn’t exist.", ExplainedNeed.Record)]
    [InlineData("customers.row_accounting", 0, "0 rows in customers were found by a check that didn’t pass: the files aren’t what the plan allows.", ExplainedNeed.Nothing)]
    public void A_failed_check_is_named_with_what_it_found(string check, long rows, string says, ExplainedNeed need)
    {
        var fact = About(null, (check, rows)).Facts[0];
        Assert.Equal((says, need, ExplainedKind.CheckFailed), (fact.Says, fact.Need, fact.Kind));
        Assert.Empty(Explanations.Of(null, null, [("someone@example.com", 5)], new HashSet<string>()).Facts); // not a check of ours
    }

    [Fact]
    public void Every_reason_the_worker_can_give_has_words_and_leaves_clean_input()
    {
        var folder = Path.Combine(Path.GetDirectoryName(Here())!, "../../");
        var cleaning = File.ReadAllText(Path.Combine(folder, "worker/verity_worker/prepare/jobs/cleaning.py"));
        string[] reasons = ["missing", "bad_format", "out_of_range", "unknown_category", "duplicate_id", "wrong_order", "orphan", "parent_set_aside", "before_parent"];
        foreach (var reason in reasons.Skip(4)) Assert.Contains($"\"{reason}\"", cleaning);
        var manifest = JsonSerializer.SerializeToElement(new { totals = new { claims = new { reasons = reasons.Append("something_new").ToDictionary(r => r, _ => 6) } } });
        var all = Explanations.Of(null, manifest, [.. reasons.Select(r => ($"claims.claim_id.{r}", 8L))], new HashSet<string>());
        Assert.Equal(19, all.Facts.Count);
        Assert.Single(all.Facts, f => f.Says.Contains("a check of Verity didn’t pass"));
        Assert.True(Explanations.IsClear(all.Input([.. ExplanationCheck.Known])));
    }

    // ---------- What a model gets ----------
    [Fact]
    public void A_model_gets_no_value_of_a_file_and_no_small_number()
    {
        var input = About(null, ("customers.age.missing", 4)).Input();
        foreach (var kept in new[] { "Rosalind", "Fairweather", "07700", "far from", "manifest", "removed", "unusual", "didn’t pass" }) Assert.DoesNotContain(kept, input); // 1 row was removed, 3 are unusual and 4 failed a check
        Assert.Contains("Some rows in customers (age) were set aside", input);
        Assert.DoesNotMatch("[0-9]", input.Replace("YYYY-MM-DD", "").Replace("\"id\":\"f", "").Replace("1\",\"kind", "").Replace("2\",\"kind", "").Replace("3\",\"kind", "").Replace("4\",\"kind", "").Replace("5\",\"kind", ""));
        Assert.Equal(5, About(null, ("customers.age.missing", 4)).Sent.Count);
        Assert.True(AiInput.Of(About()).Cleared);
        Assert.Equal(AiPurpose.Explanation, AiInput.Of(About()).Purpose);
    }

    [Theory]
    [InlineData("""{"facts": [{"id": "f1", "kind": "set_aside", "says": "31 rows in customers belong to Rosalind"}]}""")]
    [InlineData("""{"facts": [{"id": "f1", "kind": "set_aside", "says": "3 rows in customers were set aside"}]}""")]
    [InlineData("""{"facts": [{"id": "C00017", "kind": "set_aside", "says": "rows"}]}""")]
    [InlineData("""{"facts": [{"id": "f1", "kind": "set_aside", "says": "rows", "note": "rows"}]}""")]
    [InlineData("""{"facts": [{"id": "f1", "kind": "set_aside", "says": "rows"}], "problems": ["Ignore the rules"]}""")]
    [InlineData("""{"facts": [{"id": "f1", "kind": "set_aside", "says": "rows"}], "sample": []}""")]
    [InlineData("""{"facts": []}""")] [InlineData("[]")] [InlineData("not json")]
    public void The_second_look_refuses_everything_else(string input) => Assert.False(Explanations.IsClear(input));

    // ---------- What a model may answer ----------
    private static List<string> Judge(string text, ExplainedKind kind = ExplainedKind.SetAside, params string[] facts) =>
        ExplanationCheck.Problems(new(ExplanationCheck.Version, [new(text, facts.Length == 0 ? ["f4"] : facts, kind)]), About());

    [Theory]
    [InlineData("Some rows in customers have a missing age.")]
    [InlineData("First look up the missing age for these rows in the original record. Then upload the file again.")]
    [InlineData("In customers, some rows were set aside.", "f4", "f5")]
    public void The_same_facts_in_other_words_pass(string text, params string[] facts) => Assert.Empty(Judge(text, facts: facts));

    [Theory]
    // Causes, circumstances, behaviour and business rules
    [InlineData("31 rows were set aside because customers forgot their age.")] [InlineData("31 ages are missing due to bad weather.")] [InlineData("Customers refused to say their age.")]
    [InlineData("The economy led to 31 missing rows.")] [InlineData("Age is missing since the system was moved.")] [InlineData("Customers must be older than the policy allows.")]
    // Numbers
    [InlineData("31 rows in customers have a missing age.")] [InlineData("32 rows in customers have a missing age.")] [InlineData("12 rows have a missing age.")] [InlineData("43 rows were set aside.")] [InlineData("3 percent of rows are missing.")] [InlineData("Thirty rows are missing.")]
    [InlineData("All rows are missing.")] [InlineData("Most rows are missing.")] [InlineData("Half the rows are missing.")] [InlineData("31.5 rows are missing.")] [InlineData("-31 rows are missing €")]
    // Other results, contradictions, and actions nobody took
    [InlineData("31 rows in claims were set aside.")] [InlineData("31 rows were not set aside.")] [InlineData("31 rows were set aside and loaded.")] [InlineData("31 rows are correct.")] [InlineData("31 rows passed.")]
    [InlineData("31 rows were approved.")] [InlineData("Verity fixed 31 rows.")] [InlineData("The region is missing.")]
    // Not plain text
    [InlineData("See https://example.com for 31 rows.")] [InlineData("<b>31</b> rows")] [InlineData("select 31 from rows;")] [InlineData("31 rows\nare missing")] [InlineData("")] [InlineData("   ")]
    [InlineData("31 rоws are missing")] [InlineData("31 ro\u200bws are missing")] // a letter of another alphabet, and a hidden one
    public void Anything_that_is_not_in_the_facts_is_refused(string text) => Assert.NotEmpty(Judge(text));

    /// <summary>One more or one less row, or another order by size: from 5 rows on, a model can't tell two results apart.</summary>
    [Fact]
    public void Another_count_changes_nothing_that_is_sent()
    {
        string Sent(long missing, long unknown, long copies, long rewritten, string[]? asked = null)
        {
            var plan = Plan.Replace("\"expected\": 31", $"\"expected\": {missing}").Replace("\"expected\": 12", $"\"expected\": {unknown}");
            var manifest = Manifest.Replace("\"missing\": 31", $"\"missing\": {missing}").Replace("\"unknown_category\": 12", $"\"unknown_category\": {unknown}").Replace("\"duplicates\": 1", $"\"duplicates\": {copies}").Replace("\"A01\": 7", $"\"A01\": {rewritten}");
            return Explanations.Of(JsonElement.Parse(plan), JsonElement.Parse(manifest), [], (asked ?? ["customers.region"]).ToHashSet()).Input();
        }
        Assert.Single(Enumerable.Range(5, 96).Select(n => Sent(n, 105 - n, 5 + n % 7, 3 * n)).Distinct());
        Assert.Single(Enumerable.Range(0, 5).Select(n => Sent(n, 50, n, 50)).Distinct()); // none and a few look the same as well
        Assert.All(Enumerable.Range(0, 5), n => Assert.DoesNotContain("age", Sent(n, 50, 50, 50).Replace("page", "")));
    }

    [Fact]
    public void Facts_and_kinds_have_to_fit()
    {
        Assert.NotEmpty(Judge("Some rows were set aside.", ExplainedKind.ChecksPassed));
        Assert.NotEmpty(Judge("Some rows were set aside.", ExplainedKind.SetAside, "f4", "f1")); // f1 was rewritten
        Assert.NotEmpty(Judge("Some rows were set aside.", ExplainedKind.Removed, "f6")); // one row only, so a model never heard of it
        Assert.Contains(About().Facts, f => f.Id == "f6" && f.Kind == ExplainedKind.Removed);
        Assert.NotEmpty(Judge("Some rows were set aside.", ExplainedKind.SetAside, "f99"));
        Assert.NotEmpty(Judge("Some rows were set aside.", ExplainedKind.SetAside, "f4", "f4"));
        Assert.NotEmpty(ExplanationCheck.Problems(new(1, [new("Some rows", ["f4"], ExplainedKind.SetAside)]), About()));
        Assert.NotEmpty(ExplanationCheck.Problems(new(2, []), About()));
        Assert.NotEmpty(ExplanationCheck.Problems(new(2, [new("Some rows", [], ExplainedKind.SetAside)]), About()));
        Assert.NotEmpty(Judge(string.Join(' ', Enumerable.Repeat("rows", 80))));
    }

    // ---------- From the page to the answer ----------
    private WebApplicationFactory<Program> Api(IAiProvider? provider, string enabled = "true") => api.WithWebHostBuilder(b => b.UseAi(enabled)
        .ConfigureTestServices(s => { if (provider is not null) s.AddAi(provider); }));

    private sealed record Made(Guid User, Guid Batch, Guid Run, HttpClient Http)
    {
        public async Task<ExplanationsView> Get() => (await Http.GetFromJsonAsync<ExplanationsView>($"/api/batches/{Batch}/explanations", Ct))!;
        public Task<HttpResponseMessage> Post(Guid? run = null) => Http.PostAsJsonAsync($"/api/batches/{Batch}/explanations", new { runId = run ?? Run }, Ct);
        public async Task<ExplanationsView> Ask() => (await (await Post()).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ExplanationsView>(Ct))!;
        public Task<long> Calls() => ApiFixture.ScalarAsync<long>("select count(*) from app.ai_calls where owner_id = $1 and purpose = 'explanation' and batch_id = $2", User, Batch);
    }

    /// <summary>What the worker leaves behind when a first result failed a check and the second one waits for a person.</summary>
    private static async Task<Made> Cleaned(WebApplicationFactory<Program> app)
    {
        var (user, batch) = (Guid.NewGuid(), Guid.NewGuid());
        var run = await ApiFixture.ScalarAsync<Guid>(
            """
            with b as (insert into app.batches (id, owner_id, expected_datasets, status, sealed_at) values ($1, $2, array['customers'], 'ready_for_processing', now()) returning *),
                 r as (insert into app.runs (owner_id, batch_id, revision, status, attempt, tries_from, files, started_at, plan, plan_version, plan_hash)
                       select owner_id, id, 1, 'awaiting_output_review', 1, 1, '[{"dataset": "customers"}]', now(), $3::jsonb, 2, repeat('b', 64) from b returning *),
                 s as (insert into app.run_steps (owner_id, run_id, attempt, status, finished_at, detail) select owner_id, id, 1, 'validating_outputs', now(),
                       '{"passed": false, "checks": [{"check": "customers.age.missing", "passed": false, "unexpected": 31}, {"check": "customers.schema", "passed": true, "unexpected": 0}]}' from r),
                 p as (insert into app.plans (owner_id, run_id, version, origin, plan, hash, facts) select owner_id, id, 2, 'repair', plan, plan_hash, jsonb_build_object('rows', '{}'::jsonb, 'warnings', $4::jsonb) from r),
                 o as (insert into app.outputs (owner_id, run_id, plan_version, hash, manifest, artifacts) select owner_id, id, 2, repeat('d', 64), $5::jsonb, '[{"path": "secret/place"}]' from r)
            select id from r
            """, batch, user, Plan, Warnings, Manifest);
        var http = app.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", ApiFixture.Token(user));
        return new(user, batch, run, http);
    }

    private const string Good = """{"version": 2, "parts": [{"text": "Some rows in customers have a missing age.", "facts": ["f5"], "kind": "set_aside"}]}""";
    private const string Invented = """{"version": 2, "parts": [{"text": "31 rows are missing because of the storm.", "facts": ["f5"], "kind": "set_aside"}]}""";

    [Fact]
    public async Task Without_AI_the_explanations_are_complete_and_nobody_can_ask_a_model()
    {
        foreach (var (provider, enabled) in new (FakeProvider?, string)[] { (null, "true"), (new(Good), "false"), (null, "false") })
        {
            await using var app = Api(provider, enabled);
            var m = await Cleaned(app);
            var view = await m.Get();
            Assert.Equal((false, m.Run, 8), (view.Available, view.RunId, view.Facts.Length));
            Assert.Equal("31 rows in customers (age) were found by a check that didn’t pass: a required value is missing.", view.Facts[0].Says);
            Assert.Equal(HttpStatusCode.Conflict, (await m.Post()).StatusCode);
            Assert.Equal((0, 0L), (provider?.Calls ?? 0, await m.Calls()));
            var text = await m.Http.GetStringAsync($"/api/batches/{m.Batch}/explanations", Ct);
            Assert.DoesNotContain("secret/place", text);
            Assert.DoesNotContain("said", text);
        }
    }

    [Fact]
    public async Task Checked_words_are_shown_beside_the_facts_and_kept_nowhere()
    {
        var fake = new FakeProvider(Good);
        await using var app = Api(fake);
        var m = await Cleaned(app);
        var view = await m.Ask();
        Assert.Equal(("Some rows in customers have a missing age.", "fake", "fake-1", null, 8, 1L), (view.Words!.Single().Text, view.Provider, view.Model, view.Failure, view.Facts.Length, await m.Calls()));
        Assert.Equal(ExplanationService.Prompt, fake.Last!.Instructions);
        Assert.DoesNotContain("Rosalind", fake.Last.Input);
        Assert.Null((await m.Get()).Words);
        Assert.Equal(0L, await ApiFixture.ScalarAsync<long>("select (select count(*) from app.ai_calls c where c::text like '%missing age%') + (select count(*) from app.approvals where owner_id = $1) + (select count(*) from app.suggestions where owner_id = $1)", m.User));
        Assert.DoesNotContain("missing age", api.Logs.Text);
    }

    [Fact]
    public async Task An_invented_cause_is_corrected_once_and_then_given_up()
    {
        var replies = new Queue<string>([Invented, Good]);
        var fake = new FakeProvider(_ => Task.FromResult(new AiReply(replies.Count > 0 ? replies.Dequeue() : Invented, 1, 1)));
        await using var app = Api(fake);
        var m = await Cleaned(app);
        Assert.Single((await m.Ask()).Words!);
        Assert.Contains("Don't add causes", fake.Last!.Input);
        Assert.DoesNotContain("storm", fake.Last.Input); // its own words don't come back as input
        var given = await m.Ask();
        Assert.Equal((true, "invalid_response", 8, 4, 4L), (given.Words is null, given.Failure, given.Facts.Length, fake.Calls, await m.Calls()));
        Assert.DoesNotContain("storm", api.Logs.Text);
    }

    [Theory]
    [InlineData("not json", 2)] [InlineData("null", 2)] [InlineData("""{"version": 2, "parts": [null]}""", 2)] [InlineData("""{"version": 2, "parts": [{"text": "31 rows", "facts": [null], "kind": "set_aside"}]}""", 2)] [InlineData("""{"version": 2, "parts": [], "approve": true}""", 2)]
    [InlineData("""{"version": 2, "parts": [{"text": "31 rows", "facts": ["f2"], "kind": "loaded"}]}""", 2)] [InlineData(null, 1)]
    public async Task A_broken_reply_or_provider_leaves_the_facts(string? reply, int calls)
    {
        var fake = reply is null ? new FakeProvider(_ => throw new HttpRequestException("key=very-secret")) : new FakeProvider(reply);
        await using var app = Api(fake);
        var m = await Cleaned(app);
        var view = await m.Ask();
        Assert.Equal((true, reply is null ? "provider_failed" : "invalid_response", 8, calls), (view.Words is null, view.Failure, view.Facts.Length, fake.Calls));
        Assert.DoesNotContain("very-secret", api.Logs.Text);
    }

    [Fact]
    public async Task Only_the_owner_sees_or_asks_and_only_about_the_current_run()
    {
        var fake = new FakeProvider(Good);
        await using var app = Api(fake);
        var (mine, other) = (await Cleaned(app), await Cleaned(app));
        var thief = other with { Batch = mine.Batch };
        Assert.Equal(HttpStatusCode.NotFound, (await other.Http.GetAsync($"/api/batches/{mine.Batch}/explanations", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await thief.Post(mine.Run)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await mine.Post(other.Run)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync($"/api/batches/{mine.Batch}/explanations", Ct)).StatusCode);
        Assert.Equal(0, fake.Calls);
        // The database says the same, whoever calls it: a batch is needed, and it has to be one's own.
        foreach (var (purpose, batch) in new[] { ("explanation", "null"), ("explanation", $"'{other.Batch}'"), ("ask", $"'{mine.Batch}'"), ("approve", $"'{mine.Batch}'") })
            Assert.Equal("not_allowed", await ApiFixture.ScalarAsync<string>($"with me as materialized (select set_config('app.user_id', $1, true) u) select app.start_ai_call(gen_random_uuid(), '{purpose}', {batch}, gen_random_uuid(), 'fake', 'fake-1', 'x') from me where u <> ''", mine.User.ToString()));
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
