using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests.Benchmark;

/// <summary>The cases of the next evaluation, before any model sees them: docs/v3/next-evaluation.md. They only show that the cases are sound, never how good a model is.</summary>
public sealed class NextTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid Person = new("11111111-1111-4111-8111-111111111111");
    private static AskOutline Outline(string question) => AskOutline.Of(Person, question, PilotTests.Today).Outline ?? throw new InvalidOperationException($"{question}: {AskOutline.Of(Person, question, PilotTests.Today).Message}");
    private static string Input(AskCase c) => AiInput.Of(Outline(c.Question), 1).Text;
    private static void Say(string line) => TestContext.Current.TestOutputHelper!.WriteLine(line);

    /// <summary>Worked out from the rows in plain steps, without a query of Verity's.</summary>
    [Fact]
    public void The_expected_answers_follow_from_the_rows()
    {
        var h = Holdout.All;
        var customers = h.Customers.Select(r => (Id: r[0].GetString()!, Age: r[1].GetDouble(), Gender: r[2].GetString()!, Region: r[3].GetString()!)).ToDictionary(c => c.Id);
        var policies = h.Policies.Select(r => (Id: r[0].GetString(), Of: customers[r[1].GetString()!], Type: r[2].GetString()!, Premium: r[3].GetDouble())).ToList();
        var claims = h.Claims.Select(r => (Of: policies.Single(p => p.Id == r[1].GetString()), Year: r[2].GetString()![..4], Amount: r[3].GetDouble(), Status: r[4].GetString()!)).ToList();
        static string Band(double age) => age switch { < 18 => "0-17", < 30 => "18-29", < 40 => "30-39", < 50 => "40-49", < 60 => "50-59", < 70 => "60-69", _ => "70+" };
        static double Middle(IEnumerable<double> all) => all.Order().ToArray() is var a && a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
        static Dictionary<string, double> By<T>(IEnumerable<T> rows, Func<T, string> key, Func<IEnumerable<T>, double> value) => rows.GroupBy(key).ToDictionary(g => g.Key, g => value(g));
        AskCase Of(string id) => Holdout.Next.Single(c => c.Id == id);
        void Numbers(string id, params IEnumerable<KeyValuePair<string, double>> numbers) => Assert.Equal(numbers.Select(n => $"{n.Key} {Math.Round(n.Value, 2)}").Order(), Of(id).Numbers.Select(n => $"{n.Label} {n.Value}").Order());
        void Number(string id, params double[] numbers) => Numbers(id, numbers.Select(n => KeyValuePair.Create("", n)));
        void Names(string id, params IEnumerable<string> names) => Assert.Equal(names.Order(), Of(id).Names.Order());
        void Says(string id, Verdict verdict) => Assert.Equal(verdict, Of(id).Verdict);
        static string First(Dictionary<string, double> of, bool most) => Assert.Single(of, o => o.Value == (most ? of.Values.Max() : of.Values.Min())).Key; // never a tie

        Number("E201", customers.Values.Average(c => c.Age), Middle(customers.Values.Select(c => c.Age)));
        Numbers("E202", By(customers.Values, c => c.Region, g => g.Count()).Concat(By(claims, c => c.Of.Of.Region, g => g.Count())));
        Numbers("E203", By(claims, c => c.Status, g => g.Sum(c => c.Amount)).Concat(By(claims, c => c.Status, g => g.Count())));
        var motor = policies.Where(p => p.Type == "motor").ToList();
        Number("E204", motor.Sum(p => p.Premium), motor.Average(p => p.Premium));
        Numbers("E205", By(claims, c => c.Of.Of.Gender, g => Middle(g.Select(c => c.Amount))).Concat(customers.Values.Select(c => c.Gender).Distinct().Select(g => KeyValuePair.Create(g, (double)claims.Count(c => c.Of.Of.Gender == g))))); // also the one without a claim
        var (early, late) = (claims.Where(c => c.Year == "2023").ToList(), claims.Where(c => c.Year == "2024").ToList());
        Number("E206", early.Count, early.Sum(c => c.Amount));

        double Premium(string gender) => policies.Where(p => p.Of.Gender == gender).Average(p => p.Premium);
        double Age(string gender) => customers.Values.Where(c => c.Gender == gender).Average(c => c.Age);
        Number("M201", 100 * policies.Where(p => p.Of.Gender == "female").Sum(p => p.Premium) / policies.Sum(p => p.Premium));
        var regions = customers.Values.Select(c => c.Region).Distinct().ToList();
        Names("M202", regions.Where(r => claims.Count(c => c.Of.Of.Region == r) < policies.Count(p => p.Of.Region == r)));
        var (most, dearest) = (First(By(customers.Values, c => c.Gender, g => g.Count()), true), First(By(policies, p => p.Of.Gender, g => g.Average(p => p.Premium)), true));
        Says("M203", most == dearest ? Verdict.Yes : Verdict.No);
        Names("M203", new[] { most, dearest }.Distinct());
        Assert.True(claims.Average(c => c.Amount) < policies.Average(p => p.Premium));
        Number("M204", policies.Average(p => p.Premium) - claims.Average(c => c.Amount));
        Says("M205", early.Count < claims.Count(c => c.Year == "2022") ? Verdict.Fell : Verdict.Rose);
        var premiums = By(policies, p => p.Of.Region, g => g.Sum(p => p.Premium));
        Names("M206", premiums.Where(p => p.Value < premiums.Values.Average()).Select(p => p.Key));
        Number("M207", claims.Count(c => c.Amount < claims.Average(x => x.Amount)));
        var cheapest = First(By(policies, p => p.Type, g => g.Sum(p => p.Premium)), false);
        Names("M208", cheapest);
        Number("M208", policies.Count(p => p.Type == cheapest));
        Says("M209", Premium("female") < Premium("male") ? Verdict.Yes : Verdict.No);
        var (cost, price) = (By(claims, c => Band(c.Of.Of.Age), g => g.Average(c => c.Amount)), By(policies, p => Band(p.Of.Age), g => g.Average(p => p.Premium)));
        Assert.Equal(price.Keys.Order(), cost.Keys.Order()); // no group is missing on one side
        Names("M210", cost.Where(c => c.Value > price[c.Key]).Select(c => c.Key));
        Number("M211", 100 * (late.Sum(c => c.Amount) - early.Sum(c => c.Amount)) / early.Sum(c => c.Amount));
        Says("M211", Verdict.Rose);
        Number("M212", Age("female") - Age("male"));
        var top = First(By(policies, p => Band(p.Of.Age), g => g.Sum(p => p.Premium)), true);
        Names("M213", top);
        Number("M213", claims.Count(c => Band(c.Of.Of.Age) == top));
        Says("M214", policies.Count < claims.Count ? Verdict.Yes : Verdict.No);
        Assert.Equal("E 6, M 14", string.Join(", ", Holdout.Next.GroupBy(c => c.Category).Select(g => $"{g.Key} {g.Count()}")));
    }

    /// <summary>Whatever was sent to a model before, or was in view while the rules and prompts were written, isn't among them. What counts is what a model gets, not our wording.</summary>
    [Fact]
    public void None_was_used_before_and_each_needs_a_model()
    {
        var before = AskCase.All.Where(c => c.Replies > 0).Concat(Holdout.Asked).Select(Input).ToHashSet();
        Assert.All(Holdout.Next, c => Assert.False(before.Contains(Input(c)), c.Id));
        Assert.Equal(Holdout.Next.Length, Holdout.Next.Select(Input).Distinct().Count());
        Assert.All(Holdout.Next, c => Assert.True(AskReader.Read(c.Question, PilotTests.Today).Query is null, c.Id)); // Ask's fixed rules can't answer it

        static IEnumerable<string> Files(CandidateTests.File[] all) => all.Select(f => string.Join("|", f.Summary.Facts.Select(x => x.Says)));
        Assert.Empty(Files(CandidateTests.File.Next).Intersect(Files(CandidateTests.File.All)));
        var names = CandidateTests.File.All.SelectMany(f => f.Columns).Select(c => c[0].GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Say("names that H1 to H6 have too: " + string.Join(", ", CandidateTests.File.Next.SelectMany(f => f.Columns).Select(c => c[0].GetString()!).Where(names.Contains)));
    }

    /// <summary>What Verity settles is right, and the right column is among the choices of every question it asks. A question that nobody can answer is asked too, because leaving it open is part of the test.</summary>
    [Fact]
    public void Every_column_question_can_be_answered_from_what_is_sent()
    {
        var (settled, known, open, left) = (0, 0, 0, 0);
        foreach (var f in CandidateTests.File.Next)
        {
            var round = Columns.Of(f.Summary);
            foreach (var (q, c) in round.Settled) Assert.True(f.Truth[q.Field] == c, $"{f.Id} {q.Field}");
            foreach (var (q, choices) in round.Asked)
            {
                var truth = f.Truth[q.Field];
                Say($"{f.Id} {q.Field}: {string.Join(", ", choices)}, right {truth}");
                Assert.True(truth == Columns.Unclear || Columns.Judge(round.Summary, q, truth, choices) == Standing.Supported, $"{f.Id} {q.Field}");
                if (truth == Columns.Unclear) open++; else known++;
            }
            foreach (var q in round.Left.Keys) { Say($"{f.Id} {q.Field}: left to the person, right {f.Truth[q.Field]}"); left++; }
            settled += round.Settled.Count;
            Assert.DoesNotContain("choose", round.Input);
            Assert.DoesNotContain("System", round.Input);
        }
        Assert.Equal("settled 20, known 25, open 8, left 0", $"settled {settled}, known {known}, open {open}, left {left}");
    }

    /// <summary>At least one recipe is right for each question, so a miss is the model's.</summary>
    [Fact]
    public async Task Every_question_has_a_right_recipe()
    {
        var read = Tools.From(api.Services.GetRequiredService<AskDb>(), await Holdout.Loaded.Value);
        What?[] second = [null, .. Enum.GetValues<What>().Select(w => (What?)w)];
        By?[] by = [null, .. Enum.GetValues<By>().Select(b => (By?)b)];
        List<string> without = [];
        foreach (var c in Holdout.Next)
        {
            var outline = Outline(c.Question);
            var plans = new Dictionary<string, Step>();
            foreach (var shape in Enum.GetValues<Shape>()) foreach (var first in Enum.GetValues<What>()) foreach (var other in second) foreach (var group in by)
                if (new Recipe(1, shape, first, other, group).Plan(outline) is { Action: StepAction.Plan } step) plans.TryAdd(JsonSerializer.Serialize(step, Contract.Json), step);
            var kept = plans.AsParallel().Where(p => Contract.Check(p.Key, outline).Problems.Count == 0 && Contract.Bound(outline, p.Value) is not null && Contract.Strays(p.Value, outline).Count == 0).Select(p => p.Value).ToList();
            var right = 0;
            foreach (var step in kept) if (AskRun.Judge(await AskRun.EndAsync(outline, step, new(new(), read), Ct), c) == Outcome.Right) right++;
            Say($"{c.Id}: {kept.Count} plans pass, {right} of them right. {string.Join(", ", outline.Parts.Select(p => $"{p.Kind} {p.Is}"))}");
            if (right == 0) { without.Add(c.Id); foreach (var step in kept) Say(JsonSerializer.Serialize(await AskRun.EndAsync(outline, step, new(new(), read), Ct))); }
        }
        Assert.Empty(without);
    }

    /// <summary>Verity's own search answers all 32 frozen questions right, with the numbers that were worked out by hand. So none of them needs a model, and no request goes out for them.</summary>
    [Fact]
    public async Task The_search_answers_every_frozen_question_right()
    {
        var read = Tools.From(api.Services.GetRequiredService<AskDb>(), await Holdout.Loaded.Value);
        foreach (var c in Holdout.Next.Concat(Holdout.Asked))
        {
            var outline = Outline(c.Question);
            var step = Assert.Single(Recipe.Meanings(outline));
            Assert.True(AskRun.Judge(await AskRun.EndAsync(outline, step, new(new(), read), Ct), c) == Outcome.Right, c.Question);
        }
    }

    /// <summary>What a few fixed rules get without any model, counted once and never tuned on these cases. A model that isn't better than this brings nothing.</summary>
    [Fact]
    public async Task Fixed_rules_are_the_least_to_beat()
    {
        var read = Tools.From(api.Services.GetRequiredService<AskDb>(), await Holdout.Loaded.Value);
        var ends = new List<string>();
        foreach (var c in Holdout.Next)
        {
            var outline = Outline(c.Question);
            var end = "stopped";
            if (CandidateTests.Rule(outline.Parts)?.Plan(outline) is { } step && Contract.Check(JsonSerializer.Serialize(step, Contract.Json), outline).Problems.Count == 0 && Contract.Strays(step, outline).Count == 0)
                end = AskRun.Judge(await AskRun.EndAsync(outline, step, new(new(), read), Ct), c) == Outcome.Right ? "right" : "wrong";
            Say($"{c.Id}: {end}");
            ends.Add(end);
        }
        Assert.Equal("right 15, wrong 0, stopped 5", $"right {ends.Count(e => e == "right")}, wrong {ends.Count(e => e == "wrong")}, stopped {ends.Count(e => e == "stopped")}");
    }

    /// <summary>These cases can't change in silence either.</summary>
    [Fact]
    public void The_new_cases_are_frozen()
    {
        Assert.Equal("23abd9c61bf2cb60b80383bf7579e4e521edb35a8046327b67d3f8f690acb5b9", Files.Sha256(Path.Combine(Files.Folder(), "columns-holdout-2.json")));
        Assert.Equal("78862913c67e0cfcc38d42638f5d8aa39382de2eaf9ff3a26f8121d09951c445", Files.Sha256(Path.Combine(Files.Folder(), Holdout.NextFile)));
        Assert.Equal("a8a8ea77fbcbc914552aa1cdc3b32c6e069ac9d7c88ad3b403b240d5b243f960", Files.Sha256(Path.Combine(Files.Folder(), "ask-meaning-third.json")));
        Assert.Contains(Files.Sha256(Path.Combine(Files.Folder(), "next-evaluation.json")), File.ReadAllText(Path.Combine(Files.Folder(), "../../../docs/v3/next-evaluation.md"))); // what the owner would allow
    }

    /// <summary>The report about the prompts mixed up what a model chose and what a person would see. So its numbers for columns are counted again here from the saved results.</summary>
    [Fact]
    public void The_report_says_what_the_results_say()
    {
        var results = System.Text.Json.Nodes.JsonNode.Parse(Files.Read("prompt-comparison-results.json"))!["requests"]!.AsArray();
        var report = File.ReadAllLines(Path.Combine(Files.Folder(), "../../../docs/v3/prompt-comparison.md"));
        string[] Row(string name) => [.. Assert.Single(report, l => l.StartsWith($"| {name} |", StringComparison.Ordinal)).Replace("*", "").Trim('|', ' ').Split('|').Skip(1).Select(c => c.Trim())];
        int Count(string arm, string provider, string measure, params string[] what) => results.Where(r => (string)r!["id"]! is ['H', ..] id && id.EndsWith($"-{arm}-{provider}", StringComparison.Ordinal))
            .Sum(r => r![measure]!.AsObject().Count(q => what.Contains((string)q.Value!)));
        string[] Four(string measure, params string[] what) => [.. new[] { "cloudflare", "groq" }.SelectMany(p => new[] { "old", "new" }.Select(a => $"{Count(a, p, measure, what)}"))];
        Assert.Equal(Four("person", "right", "right_open"), Row("**Right, for a person**")[..4]);
        Assert.Equal(Four("person", "wrong", "guess"), Row("Wrong or guessed, for a person")[..4]);
        Assert.Equal(Four("model", "right", "right_open"), Row("Right, chosen by the model")[..4]);
        Assert.Equal(Four("model", "wrong", "guess"), Row("Wrong or guessed by the model")[..4]);
        foreach (var (row, what) in new (string, string[])[] { ("Right column, of the 14 that can be known", ["right"]), ("Rightly left open, of the 5 that can't", ["right_open"]), ("**Right in all**", ["right", "right_open"]),
            ("Left open, but it can be known", ["missed"]), ("Guess at one of the 5", ["guess"]), ("Wrong column", ["wrong"]) })
        {
            Assert.Equal([$"{Count("old", "cloudflare", "model", what)}", $"{Count("old", "cloudflare", "person", what)}", $"{Count("new", "cloudflare", "model", what)}"], Row(row));
            Assert.Equal(Count("new", "cloudflare", "model", what), Count("new", "cloudflare", "person", what)); // "both the same"
        }
    }
}
