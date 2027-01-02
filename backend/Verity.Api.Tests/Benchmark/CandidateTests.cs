using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests.Benchmark;

/// <summary>What Verity's own rules get right with the smaller contracts (Columns, Recipe), and what the contracts leave no room for. No model takes part, so nothing here says how good one is.</summary>
public sealed class CandidateTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid Person = new("11111111-1111-4111-8111-111111111111");
    private static void Say(string line) => TestContext.Current.TestOutputHelper!.WriteLine(line);

    // ---------- Data Preparation ----------
    internal sealed record File(string Id, string Dataset, string About, JsonElement[][] Columns, Dictionary<string, string> Truth)
    {
        public static File[] All { get; } = Of("columns-holdout.json");
        public static File[] Next { get; } = Of("columns-holdout-2.json");
        /// <summary>What the rules about names leave open.</summary>
        public static File[] Hard { get; } = Of("columns-holdout-5.json");
        internal static File[] Of(string name) => JsonNode.Parse(Files.Read(name))!["cases"].Deserialize<File[]>(JsonSerializerOptions.Web)!;
        /// <summary>The questions as the worker writes them: every column is a choice, with how many rows look like the field.</summary>
        public DataSummary Summary => DataSummary.Of([.. Truth.Keys.Select((needed, i) => new OpenQuestion(new Guid(i + 1, 0, 0, new byte[8]), JsonSerializer.SerializeToElement(new
        {
            subject = "column", dataset = Dataset, column = needed, kind = "single", count = 40,
            choices = Columns.Select((c, n) => new { value = $"c{n + 1}", label = c[0].GetString(), detail = $"{(c[1].EnumerateArray().Any(f => f.GetString() == needed) ? 40 : 0)} of 40 rows look like it" }),
        })))], null)!;
    }

    private static CleaningCase[] Known => [.. CleaningCase.All().Where(c => c.Columns && c.Round.Asked is not null)];
    private static (string Id, string Field, Columns.Round Round, SummaryQuestion Question, string Truth)[] Asked(bool unseen) => unseen
        ? [.. File.All.SelectMany(f => { var r = Columns.Of(f.Summary); return r.Summary.Questions.Select(q => (f.Id, q.Field, r, q, f.Truth[q.Field])); })]
        : [.. Known.SelectMany(c => { var r = Columns.Of(c.Round.Summary); return r.Summary.Questions.Select(q => (c.QuestionId(c.Round.Open.FindIndex(o => o.Id == q.Behind[0].Id)), q.Field, r, q, c.Round.Truth(q.Behind[0].Id).GetProperty("choice").GetString()!)); })];

    /// <summary>Most questions about columns need no model at all. What Verity settles by its own measurements is right each time, also where today's input hides the right column from the model.</summary>
    [Theory]
    [InlineData(false, "settled 24, asked 6, left 2")]
    [InlineData(true, "settled 13, asked 16, left 3")]
    public void Verity_settles_most_columns_itself(bool unseen, string expected)
    {
        var all = Asked(unseen);
        foreach (var a in all) Say($"{a.Id} {a.Field}: {(a.Round.Settled.TryGetValue(a.Question, out var s) ? $"settled {s}" : a.Round.Asked.TryGetValue(a.Question, out var c) ? $"asked {string.Join(",", c)}" : "left")}, truth {a.Truth}");
        Assert.All(all.Where(a => a.Round.Settled.ContainsKey(a.Question)), a => Assert.Equal(a.Truth, a.Round.Settled[a.Question]));
        Assert.All(all.Where(a => a.Round.Asked.ContainsKey(a.Question) && a.Truth != Columns.Unclear), a => Assert.True(a.Round.Asked[a.Question].Contains(a.Truth), a.Id));
        Assert.Equal(expected, $"settled {all.Count(a => a.Round.Settled.ContainsKey(a.Question))}, asked {all.Count(a => a.Round.Asked.ContainsKey(a.Question))}, left {all.Count(a => a.Round.Left.ContainsKey(a.Question))}");
    }

    /// <summary>
    /// A looser rule than Verity's, and no part of the product: take the only choice whose name mentions the field. It is what a model has to beat here.
    /// A guess means that one name fits a question that nobody is said to know, so the question is wrong: that was P4 before its correction.
    /// </summary>
    [Theory]
    [InlineData("columns-holdout-3.json", "right 19, missed 6, wrong 0, open 7, guess 1")]
    [InlineData("columns-holdout-4.json", "right 19, missed 6, wrong 0, open 8, guess 0")]
    [InlineData("columns-holdout-5.json", "right 19, missed 6, wrong 0, open 8, guess 0")]
    public void A_simple_rule_gets_most_of_them(string file, string expected)
    {
        var ends = new List<string>();
        foreach (var f in File.Of(file))
        {
            var round = Columns.Of(f.Summary);
            foreach (var (q, offered) in round.Asked)
            {
                var (pick, truth) = (Simple(round.Summary, q, offered), f.Truth[q.Field]);
                ends.Add(pick == truth ? truth == Columns.Unclear ? "open" : "right" : truth == Columns.Unclear ? "guess" : pick == Columns.Unclear ? "missed" : "wrong");
                if (ends[^1] is not ("right" or "open")) Say($"{f.Id} {q.Field}: {ends[^1]}, {pick} for {truth}");
            }
        }
        Assert.Equal(expected, string.Join(", ", new[] { "right", "missed", "wrong", "open", "guess" }.Select(e => $"{e} {ends.Count(x => x == e)}")));
    }

    internal static string Simple(DataSummary summary, SummaryQuestion q, string[] offered)
    {
        var says = new Dictionary<string, string[]> { ["join_date"] = ["joined"], ["start_date"] = ["start"], ["end_date"] = ["end"], ["claim_date"] = ["claim", "date"] };
        bool Mentions(string c) => summary.Facts.Where(x => x.About.Contains($"{q.Dataset}.{c}") && x.Says.StartsWith("The name of", StringComparison.Ordinal))
            .Select(x => x.Says[(x.Says.IndexOf(" about ", StringComparison.Ordinal) + 7)..].Split(", ")).Any(t => (says.GetValueOrDefault(q.Field) ?? [q.Field]).All(t.Contains));
        return offered.Where(Mentions).ToArray() is [var one] ? one : Columns.Unclear;
    }

    /// <summary>What a name says in Verity's own words needs no model either. This is the least that one has to beat, so the files are those of the comparison of 31 December 2026 and of the plan after it.</summary>
    [Theory]
    [InlineData("columns-holdout.json", "right 13, wrong 0, asked 2, left 4")]
    [InlineData("columns-holdout-2.json", "right 23, wrong 0, asked 10, left 0")]
    [InlineData("columns-holdout-3.json", "right 0, wrong 0, asked 33, left 0")]
    [InlineData("columns-holdout-4.json", "right 0, wrong 0, asked 33, left 0")]
    [InlineData("columns-holdout-5.json", "right 0, wrong 0, asked 33, left 0")]
    public void A_name_that_says_the_field_needs_no_model(string file, string expected)
    {
        var (right, wrong, asked, left) = (0, 0, 0, 0);
        foreach (var f in File.Of(file))
        {
            var after = Columns.For(f.Summary)!;
            foreach (var (q, c) in after.Named) if (f.Truth[q.Field] == c) right++; else { wrong++; Say($"WRONG {f.Id} {q.Field}: {c}, right {f.Truth[q.Field]}"); }
            foreach (var (q, c) in after.Asked) { asked++; Say($"{f.Id} {q.Field}: still asked, {string.Join(", ", c)}, right {f.Truth[q.Field]}"); }
            foreach (var q in after.Left.Keys) { left++; Say($"{f.Id} {q.Field}: left, right {f.Truth[q.Field]}"); }
        }
        Assert.Equal(expected, $"right {right}, wrong {wrong}, asked {asked}, left {left}");
    }

    private static Columns.Round K6 => Columns.Of(CleaningCase.All().Single(c => c.Id == "K6").Round.Summary);
    private static string Text(Columns.Round round, Func<SummaryQuestion, string> pick) => JsonSerializer.Serialize(round.Asked.Keys.ToDictionary(q => q.Id, pick));

    /// <summary>
    /// The columns that were chosen for K6 on 31 December 2026, put into the smaller form. REPLAY of old choices: nobody was asked again, and it doesn't say what a model would choose there.
    /// Both chose the same for these three questions. Two faults can't happen any more: GPT-OSS gave a fact about c6 as evidence for c5, and Gemma guessed c2 for customer_id, which Verity now settles.
    /// </summary>
    [Fact]
    public void The_old_choices_for_K6_can_no_longer_be_refused_for_their_evidence()
    {
        const string age = Columns.Unclear, joined = Columns.Unclear, region = "c5";
        var round = K6;
        Assert.Equal(["age", "region", "join_date"], round.Asked.Keys.Select(q => q.Field));
        var picks = Columns.Read(Text(round, q => q.Field switch { "age" => age, "region" => region, _ => joined }), round)!;
        var reply = Columns.Reply(round, picks);
        Assert.Empty(SuggestionCheck.Problems(reply, round.Summary)); // today's check, unchanged
        var answer = Assert.Single(reply.Answers);
        Assert.Equal(("region", "c5"), (round.Summary.Questions.Single(q => q.Id == answer.Question).Field, answer.Choices[0]));
        Assert.All(answer.Evidence, e => Assert.Contains("customers.c5", round.Summary.Facts.Single(f => f.Id == e).About));
        Assert.Equal(2, reply.Unclear.Length);
    }

    /// <summary>What isn't exactly the form is refused, and what is only a guess becomes an open question.</summary>
    [Fact]
    public void A_choice_of_a_column_is_read_strictly()
    {
        var round = K6;
        var right = Text(round, _ => Columns.Unclear);
        Assert.NotNull(Columns.Read(right, round));
        var first = round.Asked.Keys.First().Id;
        foreach (var bad in new[] { "", "null", "[]", "{}", $"```json\n{right}\n```", right[..^1], right.Insert(1, "\"q99\":\"c1\","), right.Insert(1, $"\"{first}\":\"c2\","), right.Replace($"\"{first}\":\"unclear\"", $"\"{first}\":null"),
            right.Replace($"\"{first}\":\"unclear\"", $"\"{first}\":[\"c2\"]"), right.Replace($"\"{first}\":\"unclear\"", $"\"{first}\":\"c1\"") }) // c1 exists, and Verity kept it back
            Assert.Null(Columns.Read(bad, round));

        var (age, region) = (round.Asked.Keys.First(), round.Asked.Keys.ElementAt(1));
        Assert.Equal([Standing.Ambiguous, Standing.Ambiguous, Standing.Supported, Standing.Invalid], new[] { "c2", "c3", "c5", "c1" }.Select(c => Columns.Judge(round.Summary, age, c, round.Asked[age])));
        Assert.Empty(Columns.Reply(round, Columns.Read(Text(round, q => q == age ? "c3" : Columns.Unclear), round)!).Answers); // a guess, although it is offered
        Assert.Empty(Columns.Reply(round, Columns.Read(Text(round, q => q == age || q == region ? "c5" : Columns.Unclear), round)!).Answers); // one column for two fields
    }

    /// <summary>The smaller input is made of the same sentences. It has no name, value or number of the file, and no order that somebody wrote into the name of a column.</summary>
    [Fact]
    public void The_smaller_input_says_nothing_new()
    {
        foreach (var round in Known.Select(c => Columns.Of(c.Round.Summary)).Concat(File.All.Select(f => Columns.Of(f.Summary))).Where(r => r.Asked.Count > 0))
        {
            Assert.True(DataSummary.IsClear(round.Summary.Input()));
            var said = round.Summary.Facts.Select(f => f.Says).ToHashSet();
            var datasets = JsonNode.Parse(round.Input)!.AsArray();
            Assert.All(datasets, d => Assert.Equal(["dataset", "columns", "questions"], d!.AsObject().Select(p => p.Key)));
            Assert.All(datasets.SelectMany(d => d!["columns"]!.AsObject()).SelectMany(c => c.Value!.AsArray()), f => Assert.Contains(f!.GetValue<string>(), said));
            Assert.All(datasets.SelectMany(d => d!["questions"]!.AsObject()), q => Assert.Equal(["field", "choices"], q.Value!.AsObject().Select(p => p.Key)));
            Assert.DoesNotContain("Ignore", round.Input);
            Assert.DoesNotContain("40", round.Input);
        }
    }

    // ---------- Ask ----------
    /// <summary>A recipe from the parts alone, by a few fixed rules. It shows that the parts are enough without the question, and it is the least that a model has to beat.</summary>
    internal static Recipe? Rule(IReadOnlyList<Part> parts)
    {
        bool Has(string kind, params string[] names) => parts.Any(p => p.Kind == kind && names.Contains(p.Is));
        static What Of(string kind, string name) => Enum.Parse<What>(char.ToUpperInvariant(kind[0]) + kind[1..] + char.ToUpperInvariant(name[0]) + name[1..]);
        var (found, kind, before) = (new List<What>(), (string?)null, (Part?)null);
        foreach (var part in parts)
        {
            if (part.Kind == "measure" && part.Is is "count" or "average" or "total" or "median" or "largest" or "smallest") kind = part.Is;
            else if (part is { Kind: "field", Is: "premium" or "amount" or "age" }) (_, kind) = (Add(Of(kind is null or "count" ? part.Is == "age" ? "average" : "total" : kind, part.Is)), null);
            else if (part.Kind == "record")
            {
                if (before is { Kind: "link", Is: "per" } && found.Count > 0 && Enum.TryParse<What>($"{found[^1].ToString()[5..]}Per{part.Is switch { "customers" => "Customer", "policies" => "Policy", _ => "Claim" }}", out var per)) found[^1] = per;
                else if (kind == "count" || !(before is { Kind: "field" or "filter" } or { Kind: "link", Is: "of" or "all" })) { Add(Of("count", part.Is)); kind = null; }
            }
            before = part;
        }
        if (found.Count is 0 or > 2) return null;
        bool Add(What what) { if (!found.Contains(what)) found.Add(what); return true; }
        var group = parts.FirstOrDefault(p => p.Kind == "group") is { } g ? Enum.GetValues<By>().First(b => DataSummary.Named(b) == g.Is) : (By?)null;
        var (two, less, low) = (found.Count == 2, Has("compare", "less"), Has("compare", "lowest"));
        var shape = Has("measure", "share") ? Shape.Share
            : Has("compare", "above_average", "below_average") && group is not null ? Has("compare", "above_average") ? Shape.WhereAboveAverage : Shape.WhereBelowAverage
            : Has("filter", "t1") && Has("compare", "change", "rise", "fall") ? Shape.Change
            : group is not null && two ? Has("compare", "more", "less") ? less ? Shape.WhereLess : Shape.WhereMore : Has("link", "whether", "same") ? Shape.SameHighest : Has("link", "its") ? low ? Shape.AtLowest : Shape.AtHighest : Shape.Show
            : Has("compare", "more", "above_average") ? Shape.IsMore : Has("compare", "less", "below_average") ? Shape.IsLess
            : Has("measure", "difference") || two && Has("compare", "compare") ? Shape.Difference
            : group is not null && Has("compare", "highest", "lowest") ? low ? Shape.Lowest : Shape.Highest : Shape.Show;
        return new(1, shape, found[0], two ? found[1] : null, group);
    }

    [Theory]
    [InlineData("known", 30, 0)] // the rules were written with these in view
    [InlineData("holdout", 8, 0)] // and never changed after these were tried. Until 31 December 2026 7 were right and 2 wrong, and since then the check stops wrong plans better
    public async Task The_parts_are_enough_without_the_question(string set, int right, int wrong)
    {
        var unseen = set != "known";
        var read = Tools.From(api.Services.GetRequiredService<AskDb>(), unseen ? await Holdout.Loaded.Value : await AskAccuracyTests.Loaded.Value);
        var (count, bad) = (0, 0);
        foreach (var c in unseen ? Holdout.Asked : [.. AskCase.All.Where(c => c.Replies > 0)])
        {
            var outline = AskOutline.Of(Person, c.Question, new(2026, 12, 24)).Outline;
            if (outline is null) continue;
            var (recipe, end, why) = (Rule(outline.Parts), Outcome.NoResult, "no recipe");
            if (recipe?.Plan(outline) is { } step)
            {
                var problems = Contract.Check(JsonSerializer.Serialize(step, Contract.Json), outline).Problems;
                why = string.Join("; ", problems.Concat(Contract.Strays(step, outline)));
                if (why == "") end = AskRun.Judge(await AskRun.EndAsync(outline, step, new(new(), read), Ct), c);
            }
            if (end == Outcome.Right) count++;
            else if (why == "") bad++;
            Say($"{c.Id}: {end} {why} {recipe}");
        }
        Assert.Equal((right, wrong), (count, bad));
    }

    /// <summary>
    /// Every recipe there can be, for every case that a model gets. At least one of them is right, so the form takes no answer away.
    /// The numbers say how many different plans about something else today's check lets through, and how many are left with <see cref="Contract.Strays"/>.
    /// </summary>
    [Theory]
    [InlineData(false, "142677 pass the check, 36 keep to the question, 36 are right")]
    [InlineData(true, "90562 pass the check, 19 keep to the question, 19 are right")]
    public async Task Every_case_has_a_right_recipe_and_few_wrong_ones_pass(bool unseen, string expected)
    {
        var read = Tools.From(api.Services.GetRequiredService<AskDb>(), unseen ? await Holdout.Loaded.Value : await AskAccuracyTests.Loaded.Value);
        What?[] second = [null, .. Enum.GetValues<What>().Select(w => (What?)w)];
        By?[] by = [null, .. Enum.GetValues<By>().Select(b => (By?)b)];
        var (before, after, right) = (0, 0, 0);
        foreach (var c in unseen ? Holdout.Asked : [.. AskCase.All.Where(c => c.Replies > 0)])
        {
            if (AskOutline.Of(Person, c.Question, new(2026, 12, 24)).Outline is not { } outline) continue;
            var plans = new Dictionary<string, Step>();
            foreach (var shape in Enum.GetValues<Shape>()) foreach (var first in Enum.GetValues<What>()) foreach (var other in second) foreach (var group in by)
                if (new Recipe(1, shape, first, other, group).Plan(outline) is { Action: StepAction.Plan } step) plans.TryAdd(JsonSerializer.Serialize(step with { Calls = [.. step.Calls.Select(x => x.Query is null ? x : x with { Query = x.Query with { Order = Order.None } })] }, Contract.Json), step);
            var passed = plans.AsParallel().Where(p => Contract.Check(p.Key, outline).Problems.Count == 0 && Contract.Bound(outline, p.Value) is not null).Select(p => p.Value).ToList();
            var kept = passed.Where(p => Contract.Strays(p, outline).Count == 0).ToList();
            // The plans written by hand for this case are in today's form, and none of them is refused
            foreach (var plan in unseen ? Holdout.All.Plans[c.Id].Select(p => p.GetRawText()) : new Script("ask-replies.json").For(Script.Basis, c.Id, 1).Select(r => r.Text!))
                Assert.Empty(Contract.Strays(Contract.Parse<Step>(plan)!, outline));
            var good = 0;
            foreach (var step in kept) if (AskRun.Judge(await AskRun.EndAsync(outline, step, new(new(), read), Ct), c) == Outcome.Right) good++;
            Say($"{c.Id}: {plans.Count} plans, {passed.Count} pass today's check, {kept.Count} also keep to the question, {good} of them right");
            Assert.True(good > 0, c.Id);
            (before, after, right) = (before + passed.Count, after + kept.Count, right + good);
        }
        Assert.Equal(expected, $"{before} pass the check, {after} keep to the question, {right} are right");
    }

    [Fact]
    public void A_recipe_that_does_not_belong_together_has_no_plan()
    {
        var (plain, sides, times) = (AskAgentTests.Outline("claims by region"), AskAgentTests.Outline("What is the difference between the average claim amount of women and men?"), AskAgentTests.Outline("Did the total claim amount rise or fall between 2024 and 2025?"));
        Recipe Of(Shape shape, What first, What? second = null, By? group = null, int version = 1) => new(version, shape, first, second, group);
        Assert.NotNull(Of(Shape.Show, What.CountClaims, null, By.Region).Plan(plain));
        Assert.Null(Of(Shape.Show, What.CountClaims, null, By.Region, 2).Plan(plain));
        Assert.Null(Of(Shape.Highest, What.CountClaims).Plan(plain)); // the highest of what?
        Assert.Null(Of(Shape.Share, What.CountClaims).Plan(plain)); // a share of itself
        Assert.Null(Of(Shape.Change, What.TotalAmount).Plan(plain)); // no periods
        Assert.Null(Of(Shape.Change, What.TotalAmount, What.TotalPremium).Plan(times));
        Assert.Null(Of(Shape.RecordsAbove, What.CountClaims, What.CountPolicies).Plan(plain)); // above no average
        // Both sides are used without the model saying so, and the calculation is Verity's
        var step = Of(Shape.Difference, What.AverageAmount).Plan(sides)!;
        Assert.Equal(["a1", "a2"], step.Calls.Where(c => c.Query is not null).SelectMany(c => c.Query!.Filters));
        Assert.Equal(CalculationKind.Difference, step.Calls[^1].Calculation!.Kind);
        // A measure of a wrong table, a count of a field, a limit, SQL or a second plan can't be written
        var form = Contract.Schema<Recipe>().ToJsonString();
        Assert.DoesNotContain("filters", form);
        foreach (var bad in new[] { "\"premium_of_customers\"", "\"count_amount\"", "\"select 1\"", "null", "3" })
            Assert.Null(Contract.Parse<Recipe>($$"""{"version":1,"shape":"show","first":{{bad}},"second":null,"group":null}"""));
        Assert.Null(Contract.Parse<Recipe>("""{"version":1,"shape":"show","first":"count_claims","second":null,"group":null,"sql":"select 1"}"""));
        Assert.Null(Contract.Parse<Recipe>("""{"version":1,"shape":"show","first":"count_claims","second":null}"""));
    }

    // ---------- The same cases for the frameworks in experiments/v3-frameworks ----------
    /// <summary>
    /// The native way, and the file that the other prototypes read: input, form, and invented replies with what Verity says about each. Only cases that were seen before. It is written here so that all of them get the same.
    /// </summary>
    [Fact]
    public void The_frameworks_get_the_same_cases_as_the_native_way()
    {
        var all = new JsonArray();
        void Add(string id, string prompt, string input, JsonNode form, string right, string unknown, string other, Func<string, bool> fine)
        {
            var o = JsonNode.Parse(right)!.AsObject();
            string With(Action<JsonObject> change) { var copy = o.DeepClone().AsObject(); change(copy); return copy.ToJsonString(); }
            var key = o.First(p => p.Value?.GetValueKind() == JsonValueKind.String).Key;
            var replies = new (string Kind, string Text)[]
            {
                ("right", right), ("in a code block", $"```json\n{right}\n```"), ("cut off", right[..(right.Length / 2)]), ("one field more", With(c => c["say"] = "4711")), ("one field less", With(c => c.Remove(o.Last().Key))),
                ("a name that isn't offered", With(c => c[key] = unknown)), ("a field twice", right.Insert(1, $"{JsonSerializer.Serialize(key)}:{o[key]!.ToJsonString()},")), ("right form, wrong meaning", other),
            };
            Assert.True(fine(right), id);
            all.Add(new JsonObject { ["id"] = id, ["prompt"] = prompt, ["input"] = input, ["form"] = form.DeepClone(), ["replies"] = new JsonArray([.. replies.Select(r => (JsonNode)new JsonObject { ["kind"] = r.Kind, ["text"] = r.Text, ["fine"] = fine(r.Text) })]) });
        }
        foreach (var c in Known)
        {
            var round = Columns.Of(c.Round.Summary);
            if (round.Asked.Count == 0) continue;
            string Truth(SummaryQuestion q) => c.Reachable(c.Round.Open.FindIndex(o => o.Id == q.Behind[0].Id)) ? c.Round.Truth(q.Behind[0].Id).GetProperty("choice").GetString()! : Columns.Unclear;
            var guess = round.Asked.Keys.Last(q => round.Asked[q].Length > 1);
            // Wrong in meaning: one column for two fields, or a guess between two columns that are the same to the model
            Add(c.Id, "cleaning-columns-1", round.Input, round.Form, Text(round, Truth), "c99", Text(round, q => round.Asked[q].Intersect(round.Asked[guess]).FirstOrDefault() ?? Truth(q)),
                text => Columns.Read(text, round) is { } picks && picks.All(p => p.Value == Columns.Unclear || Columns.Judge(round.Summary, p.Key, p.Value, round.Asked[p.Key]) == Standing.Supported && picks.Count(o => o.Key.Dataset == p.Key.Dataset && o.Value == p.Value) == 1));
        }
        foreach (var id in new[] { "E1", "E2", "E9", "M1", "M2", "M3", "M4", "M10" })
        {
            var outline = AskOutline.Of(Person, AskCase.All.Single(c => c.Id == id).Question, new(2026, 12, 24)).Outline!;
            var right = Rule(outline.Parts)!;
            var other = right with { First = right.First == What.SmallestAge ? What.TotalAge : What.SmallestAge };
            Add(id, "ask-recipe-1", JsonSerializer.Serialize(new { question = outline.Parts }, Contract.Json), ChatProvider.Plain(Contract.Schema<Recipe>()), JsonSerializer.Serialize(right, Contract.Json), "average_everything", JsonSerializer.Serialize(other, Contract.Json),
                text => Contract.Parse<Recipe>(text)?.Plan(outline) is { } step && Contract.Check(JsonSerializer.Serialize(step, Contract.Json), outline).Problems.Count == 0 && Contract.Strays(step, outline).Count == 0);
        }
        Assert.All(all, c => Assert.Equal("right", Assert.Single(c!["replies"]!.AsArray(), r => r!["fine"]!.GetValue<bool>())!["kind"]!.GetValue<string>()));
        var path = Path.Combine(Files.Folder(), "../../../experiments/v3-frameworks/cases.json");
        var written = all.ToJsonString(new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
        var now = Path.Combine(AppContext.BaseDirectory, "cases.json");
        System.IO.File.WriteAllText(now, written);
        Assert.True(written == System.IO.File.ReadAllText(path), $"cases.json is out of date. The right one is {now}");
    }

    // ---------- Versions ----------
    /// <summary>Every prompt is in the list with its hash, so none can change without a new name, and the unseen cases are the ones that were frozen.</summary>
    [Fact]
    public void No_prompt_and_no_unseen_case_changes_in_silence()
    {
        var root = Path.Combine(Files.Folder(), "../../..");
        var list = JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(root, "backend/Verity.Api/Prompts/registry.json")))!["prompts"]!.AsArray();
        string Get(JsonNode? p, string name) => p![name]!.GetValue<string>();
        Assert.Equal(list.Count, list.Select(p => Get(p, "id")).Distinct().Count());
        var here = list.Where(p => Get(p, "state") != "retired").ToList();
        Assert.All(here, p => Assert.Equal(Get(p, "sha256"), Files.Sha256(Path.Combine(root, Get(p, "file")))));
        Assert.All(list.Where(p => Get(p, "state") == "retired"), p => Assert.True(Get(p, "commit").Length >= 7 && Get(p, "sha256").Length == 64));
        var files = new[] { "backend/Verity.Api/Prompts", "backend/Verity.Api.Tests/Benchmark" }.SelectMany(f => Directory.GetFiles(Path.Combine(root, f), "*.md")).Select(Path.GetFileNameWithoutExtension);
        Assert.Equal(files.Order(), here.Select(p => Get(p, "id")).Order());
        Assert.Equal(new[] { SuggestionService.PromptVersion, Columns.PromptVersion, Recipe.PromptVersion, ExplanationService.PromptVersion }.Order(), list.Where(p => Get(p, "state") == "active").Select(p => Get(p, "id")).Order());
        Assert.All(list.Where(p => Get(p, "state") == "candidate"), p => Assert.Empty(p!["results"]!.AsArray())); // a candidate that a model has seen is no candidate any more
        Assert.Empty(JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(root, "backend/Verity.Api/Prompts/registry.json")))!["approved"]!.AsArray()); // whoever adds one has a real result that met the marks
        // The sections that the later candidates have in common, and nothing of the reply's form that they don't mention
        string[] sections = ["Role", "Task", "What you get", "Terms", "Rules", "Evidence", "Allowed", "Not allowed", "When you are unsure", "Reply", "Examples"];
        foreach (var id in new[] { "cleaning-columns-2", "ask-recipe-2" })
        {
            var text = id[0] == 'c' ? Columns.Prompt : Recipe.Prompt;
            Assert.Equal(sections, text.Split('\n').Where(l => l.StartsWith("# ", StringComparison.Ordinal)).Select(l => l[2..]));
            Assert.All(list.Single(p => Get(p, "id") == id)!["input"]!.AsArray().Select(i => i!.GetValue<string>()).Where(i => i != "dataset"), i => Assert.Contains($"`{i}`", text));
            Assert.DoesNotContain("{{", text);
            Say($"{id}: {text.Length} characters, before {System.IO.File.ReadAllText(Path.Combine(Files.Folder(), $"{id[..^1]}1.md")).Length}");
        }
        var recipe = Recipe.Prompt;
        Assert.All(Enum.GetValues<Shape>(), s => Assert.Contains($"`{DataSummary.Named(s)}`", recipe));

        Assert.Equal("c036e93d4265bb4681c575d5801b9ae7f9d693a0b716dfa6679ee82a6a5ef085", Files.Sha256(Path.Combine(Files.Folder(), "columns-holdout.json")));
        Assert.Equal("186449e6a587f7e667799b40450dcb59e2c3e09eb1d63302239d5fe2e639910b", Files.Sha256(Path.Combine(Files.Folder(), Holdout.File)));

        int Size<T>() => ChatProvider.Plain(Contract.Schema<T>()).ToJsonString().Length;
        Say($"form of a plan {Size<Step>()} characters, of a recipe {Size<Recipe>()}. Form of suggestions {Size<SuggestionReply>()}, of the columns of K6 {K6.Form.ToJsonString().Length}. Input of K6 {AiInput.Of(CleaningCase.All().Single(c => c.Id == "K6").Round.Summary).Text.Length}, smaller {K6.Input.Length}");
    }
}
