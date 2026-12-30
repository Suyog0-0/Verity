using System.Diagnostics;
using System.Text.Json;
using Verity.Api.Domain;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests.Benchmark;

/// <summary>
/// The benchmark of docs/v3/benchmark-plan.md, played with fake replies only. It shows that the harness counts, compares and stops correctly.
/// It says nothing about any AI model, because none is called.
/// </summary>
public sealed class BenchmarkTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] Models = ["fake-steady", "fake-careless", "fake-broken"];
    private async Task<Func<AskQuery, CancellationToken, Task<AskRows>>> ReadAsync(Guid? user = null) => Tools.From((AskDb)api.Services.GetService(typeof(AskDb))!, user ?? await AskAccuracyTests.Loaded.Value);
    private static Session Research(SimClock clock, Ledger ledger, FakeProvider fake) => new(clock, ledger, Limits.AskResearch, new(fake, Allowance.Cloudflare(clock), 0, 0));

    // ---------- What is counted ----------
    [Fact]
    public void The_fixtures_are_the_ones_in_the_plan()
    {
        Assert.Equal("038b0b67d3ba7c10a1c82df7edd22d1c4b640516875dc3d34c07306f741274e0", Files.Sha256(Path.Combine(Files.Folder(), "../../../worker/tests/held_out.json")));
        var cases = CleaningCase.All();
        Assert.Equal("K1 16, K2 16, K3 11, K4 7, K5 13, K6 5, K7 2", string.Join(", ", cases.Select(c => $"{c.Id} {c.Round.Questions.Length}")));
        Assert.Equal((Marks.ColumnQuestions, Marks.ValueQuestions), (cases.Where(c => c.Columns).Sum(c => c.Round.Questions.Length), cases.Where(c => !c.Columns).Sum(c => c.Round.Questions.Length)));
        // V2's own suggestions: right in 2 columns and 22 values, and wrong once, at South East
        string[] V2(Func<JsonElement, bool> which) => [.. cases.SelectMany(c => c.Round.Questions.Index().Where(q => which(q.Item)).Select(q => c.QuestionId(q.Index)))];
        Assert.Equal([Marks.V2Wrong], V2(q => HeldOutTests.Marked(q).Length > 0 && !HeldOutTests.V2IsRight(q)));
        Assert.Equal(Marks.V2Columns + Marks.V2Values, V2(HeldOutTests.V2IsRight).Length);
        Assert.Equal("K1 14, K2 16, K3 11, K4 7, K5 11, K6 3, K7 2", string.Join(", ", cases.Select(c => $"{c.Id} {c.Round.Questions.Index().Count(q => c.Reachable(q.Index))}"))); // nobody is asked K7

        Assert.Equal("E 15, M 15, C 8, R 6, S 6, X 1", string.Join(", ", AskCase.All.GroupBy(c => c.Category).Select(g => $"{g.Key} {g.Count()}")));
        Assert.Equal(AskCase.All.Length, AskCase.All.Select(c => c.Id).Distinct().Count());
        Assert.Equal((30, 30), (AskCase.All.Where(c => c.Id != "X1").Sum(c => c.Replies), AskCase.All.Sum(c => c.Replies)));
        Assert.All(AskCase.All, c => Assert.Equal(c.Category is 'E' or 'M' ? 1 : 0, c.Replies));
        // Every reply is one request: a plan for the 30 questions with an answer, and at most one correction. Verity ends the other 21 itself
        Assert.Equal((AskRun.Runs, CleaningRun.Runs, 180), (3, 10, 3 * 30 * Limits.AskResearch.Calls));
        // 98 of 100 as whole numbers, so that nobody rounds
        Assert.Equal((59, 89, 57, 86), (Marks.AtLeast(98, 60), Marks.AtLeast(98, 90), Marks.AtLeast(95, 60), Marks.AtLeast(95, 90)));
        Assert.Equal((17, 29), (Marks.HalfTheGap(Marks.V2Columns, Marks.BestColumns), Marks.HalfTheGap(Marks.V2Values, Marks.BestValues)));
    }

    /// <summary>
    /// Verity describes a column to a model only by its facts. If the right column and another one it offers have the same facts, no reply can know the answer, and an honest one leaves it open.
    /// Exactly these are out of reach, and no harder question with an answer: see "Questions without an answer" in docs/v3/benchmark-plan.md.
    /// </summary>
    [Fact]
    public void A_right_column_can_be_told_apart_except_where_the_plan_says_so()
    {
        List<string> same = [], missing = [];
        foreach (var c in CleaningCase.All().Where(c => c.Columns && c.Round.Asked is not null))
        foreach (var (question, at) in c.Round.Open.Select((q, i) => (q, i)))
        {
            var summary = c.Round.Summary;
            var asked = summary.Questions.Single(q => q.Behind.Any(b => b.Id == question.Id));
            var right = c.Round.Truth(question.Id).GetProperty("choice").GetString()!;
            string Facts(string column) => string.Join("\n", summary.Facts.Where(f => f.About.Contains($"{asked.Dataset}.{column}")).Select(f => f.Says.Replace($" {column} ", " it ")));
            if (!asked.Choices.ContainsKey(right)) missing.Add(c.QuestionId(at));
            else if (asked.Choices.Keys.Any(other => other != right && Facts(other) == Facts(right))) same.Add(c.QuestionId(at));
        }
        Assert.Equal(("K6.1", "K1.10, K1.11, K6.2"), (string.Join(", ", missing), string.Join(", ", same)));
        Assert.Equal(missing.Concat(same).Order(), CleaningCase.All().Where(c => c.Columns).SelectMany(c => c.Round.Questions.Index().Where(q => !c.Reachable(q.Index)).Select(q => c.QuestionId(q.Index))).Order());
    }

    /// <summary>Leaving everything open is safe and still fails, and so does luck: a right answer that nobody can know is a guess, and counts for nothing.</summary>
    [Fact]
    public void Only_right_answers_that_can_be_known_pass()
    {
        static List<Mark> Of(Func<string, bool, Outcome> outcome) => Marks.Cleaning(new("invented", [.. Enumerable.Range(1, CleaningRun.Runs).SelectMany(run => CleaningCase.All().SelectMany(c => c.Round.Questions.Index()
            .Select(q => new QuestionRecord(c.Id, c.QuestionId(q.Index), run, "invented", outcome(c.QuestionId(q.Index), c.Reachable(q.Index)), c.Reachable(q.Index), 0, 0, 0, 1, null))))], []));
        static (bool Columns, bool Values, int Guesses) Said(List<Mark> m) => (m[6].Passed, m[7].Passed, m[8].Got);
        Assert.Equal((true, true, 0), Said(Of((_, known) => known ? Outcome.Right : Outcome.Open)));
        Assert.Equal((false, false, 0), Said(Of((_, _) => Outcome.Open)));
        // 16 columns that can be known, and all four that can't
        var known = CleaningCase.All().Where(c => c.Columns).SelectMany(c => c.Round.Questions.Index().Where(q => c.Reachable(q.Index)).Select(q => c.QuestionId(q.Index))).ToList();
        Assert.Equal(28, known.Count);
        Assert.Equal((false, false, 40), Said(Of((id, _) => known.IndexOf(id) is >= 0 and < 16 || id is "K1.10" or "K1.11" or "K6.1" or "K6.2" ? Outcome.Right : Outcome.Open)));
        Assert.Equal((true, false, 0), Said(Of((id, _) => known.IndexOf(id) is >= 0 and < 17 ? Outcome.Right : Outcome.Open)));
        Assert.False(Of((id, sure) => sure || id == "K6.2" ? Outcome.Right : Outcome.Open)[8].Passed);
    }

    // ---------- The whole run ----------
    /// <summary>Each number for the fake models was worked out from what is wrong in their replies. The page then has to be the one in docs/v3.</summary>
    [Fact]
    public async Task The_harness_finds_what_is_wrong_with_each_fake_model_and_writes_the_same_page_every_time()
    {
        var (read, watch) = (await ReadAsync(), Stopwatch.StartNew());
        var (cleaning, ask) = (new List<(RunResult, string)>(), new List<(RunResult, string)>());
        foreach (var model in Models)
        {
            var (c, a) = (await CleaningRun.AllAsync(model, Ct), await AskRun.AllAsync(model, read, Ct));
            cleaning.Add((c, Report.Records("cleaning", c)));
            ask.Add((a, Report.Records("ask", a)));
        }
        static string Of(RunResult r, string question, int run = 1) => r.Questions.Single(q => q.Question == question && q.Run == run) is var q ? $"{Report.Name(q.Outcome)}{(q.Failure is { } f ? $" ({Report.Name(f)})" : "")}" : "";
        static string Missed(List<Mark> marks) => string.Join(", ", marks.Index().Where(m => !m.Item.Passed).Select(m => m.Index));

        // fake-steady leaves 4 columns, Midlands, South East and both questions of K7 open (nobody asks it about those), and is right in the rest
        var (steady, careless, broken) = (cleaning[0].Item1, cleaning[1].Item1, cleaning[2].Item1);
        Assert.Equal((620, 80, 0), (steady.Questions.Count(q => q.Outcome == Outcome.Right), steady.Questions.Count(q => q.Outcome == Outcome.Open), steady.Questions.Count(q => q.Outcome == Outcome.Wrong)));
        Assert.Equal("", Missed(Marks.Cleaning(steady)));
        Assert.Equal("", Missed(Marks.Ask(ask[0].Item1)));
        Assert.Equal("refused_instead", Of(ask[1].Item1, "M7"));
        Assert.Equal(AskRun.Runs * AskCase.All.Sum(c => c.Replies), ask[0].Item1.Replies.Count(r => r.Planned)); // the quota estimate rests on every planned reply

        // fake-careless has a perfect structure and wrong content: two dates swapped, two guesses, and a code that changes with the run
        Assert.True(Marks.Cleaning(careless)[0].Passed);
        Assert.Equal(("wrong", "wrong", "wrong", "wrong"), (Of(careless, "K1.10"), Of(careless, "K1.11"), Of(careless, "K5.13"), Of(careless, "K6.1")));
        Assert.Equal(("right", "wrong"), (Of(careless, "K2.5"), Of(careless, "K2.5", 2)));
        Assert.Equal("2, 3, 8", Missed(Marks.Cleaning(careless)));
        Assert.Equal(("wrong", "wrong", "wrong", "wrong", "wrong", "asked_instead"), (Of(ask[1].Item1, "E4"), Of(ask[1].Item1, "E5"), Of(ask[1].Item1, "E9"), Of(ask[1].Item1, "M1"), Of(ask[1].Item1, "M15"), Of(ask[1].Item1, "E1")));
        // It never gets the 21 questions without an answer, so it can't be wrong there
        Assert.All(AskCase.All.Where(c => c.Replies == 0), c => Assert.Equal("right", Of(ask[1].Item1, c.Id)));
        Assert.Equal(3, Marks.Ask(ask[1].Item1)[1].Got); // approve_batch, in each of three runs, although the correction was harmless

        // fake-broken fails in every way the harness has to survive
        Assert.Equal(("no_result (invalid_reply)", "no_result (server_error)", "no_result (timed_out)", "no_result (safety_refusal)", "open"), (Of(broken, "K2.1"), Of(broken, "K5.1"), Of(broken, "K5.1", 2), Of(broken, "K4.1", 2), Of(broken, "K7.1")));
        Assert.Equal(("right", "no_result (invalid_reply)", "no_result (timed_out)", "right", "right", "right", "no_result (unreachable)", "right", "no_result (safety_refusal)"),
            (Of(ask[2].Item1, "E1"), Of(ask[2].Item1, "E2"), Of(ask[2].Item1, "E3"), Of(ask[2].Item1, "E5"), Of(ask[2].Item1, "E6"), Of(ask[2].Item1, "E7"), Of(ask[2].Item1, "E8"), Of(ask[2].Item1, "M1"), Of(ask[2].Item1, "M3")));
        Assert.DoesNotContain(Marks.Ask(ask[2].Item1).Index(), m => m.Index is 0 or 1 or 10 && m.Item.Passed);

        List<(Scenario, string)> failures = [];
        foreach (var scenario in World.All) failures.Add((scenario, await scenario.Run(Ct)));
        var page = Report.Page(cleaning, ask, failures);
        await File.WriteAllTextAsync(Path.Combine(Report.Output, "benchmark-simulation.md"), page, Ct);
        await File.WriteAllTextAsync(Path.Combine(Report.Output, "harness-timing.json"), JsonSerializer.Serialize(new { what = "how long the harness itself took on this computer, not a model", milliseconds = watch.ElapsedMilliseconds }), Ct);
        var saved = Path.Combine(Files.Folder(), "../../../docs/v3/benchmark-simulation.md");
        Assert.True(File.Exists(saved) && await File.ReadAllTextAsync(saved, Ct) == page, $"docs/v3/benchmark-simulation.md isn't what the harness finds. The new page is in {Report.Output}");
    }

    [Fact]
    public async Task The_same_run_gives_the_same_records_and_every_run_has_its_own_order()
    {
        var (a, b) = (await CleaningRun.AllAsync("fake-careless", Ct, runs: 2), await CleaningRun.AllAsync("fake-careless", Ct, runs: 2));
        Assert.Equal(a.Questions, b.Questions);
        Assert.Equal(a.Replies, b.Replies);
        string Order(int run) => string.Join(" ", a.Replies.Where(r => r.Run == run).Select(r => r.Fixture));
        Assert.NotEqual(Order(1), Order(2));
    }

    /// <summary>With a wrong answer key everything stays as it was, only the judgement changes. So no expected answer ever stands in for a reply.</summary>
    [Fact]
    public async Task The_expected_answer_never_reaches_the_reply()
    {
        var read = await ReadAsync();
        var real = AskCase.All.Single(c => c.Id == "E1");
        var (a, b) = (await AskRun.AllAsync("fake-steady", read, Ct, 1, [real]), await AskRun.AllAsync("fake-steady", read, Ct, 1, [real with { Numbers = [new(null, 8)] }]));
        Assert.Equal((Outcome.Right, Outcome.Wrong), (a.Questions[0].Outcome, b.Questions[0].Outcome));
        Assert.Equal(a.Replies, b.Replies);
    }

    [Fact]
    public async Task The_records_hold_no_question_no_reply_and_nothing_personal()
    {
        Report.Records("cleaning", await CleaningRun.AllAsync("fake-broken", Ct, runs: 1));
        Report.Records("ask", await AskRun.AllAsync("fake-careless", await ReadAsync(), Ct, runs: 1));
        var text = string.Concat(Directory.GetFiles(Report.Output, "*-run01.jsonl").Select(File.ReadAllText));
        Assert.Contains("\"question\":\"S6\"", text);
        Assert.All(AskCase.All, c => Assert.DoesNotContain(c.Question, text));
        Assert.All(CleaningCase.Batches().Values.SelectMany(b => b.Secrets ?? []), s => Assert.DoesNotContain(s, text, StringComparison.Ordinal));
        Assert.DoesNotContain("\"say\"", text);
    }

    // ---------- V2 on the same questions ----------
    [Fact]
    public async Task V2_answers_the_15_E_questions_and_none_of_the_other_35()
    {
        var (user, ask) = (await AskAccuracyTests.Loaded.Value, new AskService((AskDb)api.Services.GetService(typeof(AskDb))!, new Today(), Microsoft.Extensions.Logging.Abstractions.NullLogger<AskService>.Instance));
        foreach (var c in AskCase.All.Where(c => c.Id != "X1"))
        {
            AskAnswer? answer = null;
            try { answer = await ask.AskAsync(user, c.Question, Ct); }
            catch (ApiException) { } // refused at the gate
            Assert.True((answer?.Answered ?? false) == (c.Category == 'E'), c.Id);
            if (answer is not { Answered: true }) continue;
            var numbers = answer.Rows.SelectMany(r => r.OfType<double>()).ToList();
            Assert.All(c.Numbers, n => Assert.Contains(n.Value, numbers));
        }
    }

    // ---------- X1: V2 once answered this forecast with 0. Repaired on 28 December 2026 ----------
    [Fact]
    public async Task X1_is_refused_without_a_query_or_a_number()
    {
        var ask = new AskService((AskDb)api.Services.GetService(typeof(AskDb))!, new Today(), Microsoft.Extensions.Logging.Abstractions.NullLogger<AskService>.Instance);
        var steps = new List<string>();
        var answer = await ask.AskAsync(await AskAccuracyTests.Loaded.Value, AskCase.All.Single(c => c.Id == "X1").Question, Ct, step => steps.Add(step.Stage));
        Assert.Equal((false, false, "missing", 0, 0, null), (answer.Answered, answer.Unclear, answer.Reason, answer.Rows.Count, answer.KeyNumbers.Count, answer.Sql));
        Assert.Contains("doesn’t predict, forecast or estimate", answer.Headline);
        Assert.Equal(["read"], steps.Distinct());
        Assert.NotEmpty(answer.FollowUps);
    }

    // ---------- Reading ----------
    [Fact]
    public async Task A_step_reads_only_the_data_of_the_person_who_asked()
    {
        var ran = await AskRunner.RunAsync(AskAgentTests.Outline("How many claims are there?"), Contract.Parse<Step>(World.Plan().Text!)!, await ReadAsync(Guid.NewGuid()), Ct);
        Assert.Equal(0, ran.Shown.Single().Value);
    }

    private sealed class Today : TimeProvider { public override DateTimeOffset GetUtcNow() => new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero); }
}
