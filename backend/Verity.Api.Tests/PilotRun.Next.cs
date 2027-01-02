using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;
using Verity.Api.Tests.Benchmark;

namespace Verity.Api.Tests;

/// <summary>
/// The next evaluation: docs/v3/next-evaluation.md. It asks only what Verity's own rules leave open. Each arm changes one thing: the prompt in the code; then what the input says about names, and how the prompt explains it; then examples as turns; then reasoning.
/// FROZEN AND NOT ALLOWED YET. The owner says yes to one version of the file, by its SHA-256, and the run refuses any other.
/// </summary>
public sealed partial class PilotRun
{
    private static readonly Suite Upcoming = new("next-evaluation-5.json", 40, 0, 3000, 1200, NextTurns);
    private const int MostThinking = 3000, MostShort = 300; // reasoning counts as output. Without it the longest reply so far in this form had 37 tokens
    private const int AllFiles = 10, Known = 25, Open = 8, MostlyRight = 23, ClearlyMore = 5;
    private const double GroqMargin = 1.25; // the last real requests had up to 5% more tokens than estimated
    /// <summary>The page has this sentence word for word, and <see cref="Failed"/> does what it says.</summary>
    private static readonly string PassRule = $"One model with one arm passes if, over all {AllFiles} files together, at least {MostlyRight} of the {Known} questions that can be known are right for a person, and there is no wrong answer, no guess at the {Open} that nobody can know, no right answer without evidence of its own column, and no reply that Verity refuses. There is no mark for a single file.";
    /// <summary>The first two arms are for both models. GPT-OSS always reasons, so it has no arm for that.</summary>
    private static string[] Arms(string provider) => provider == "groq" ? ["now", "context"] : ["now", "context", "turns", "thinking"];
    private static readonly (string Arm, string Base)[] Compares = [("context", "now"), ("turns", "context"), ("thinking", "context")];

    /// <summary>What reads, checks and judges a reply. A change after the freeze needs a new freeze and a new yes.</summary>
    private static readonly string[] Judges = ["../Verity.Api/Application/Suggestions.cs", "../Verity.Api/Application/Columns.cs", "../Verity.Api/Application/AiGateway.cs", "../Verity.Api/Infrastructure/ChatProvider.cs",
        "Benchmark/Runs.cs", "Benchmark/CandidateTests.cs", "PilotRun.Comparison.cs", "PilotRun.Next.cs"];

    /// <summary>The same input, and for each column without a word about its name one sentence that says so. The model could see that before too, by what was missing, so nothing new leaves.</summary>
    internal static string WithNames(string input)
    {
        var all = JsonNode.Parse(input)!;
        foreach (var (column, facts) in all.AsArray().SelectMany(d => d!["columns"]!.AsObject()))
            if (!facts!.AsArray().Any(f => ((string)f!).StartsWith("The name", StringComparison.Ordinal))) facts.AsArray().Insert(0, $"Verity knows no word in the name of {column}");
        return all.ToJsonString(Contract.Json);
    }

    /// <summary>Invented, in the exact form of a request. A plain loop, because LangChain writes the same bytes (experiments/v3-frameworks).</summary>
    private static JsonArray Examples()
    {
        static string Named(string column, string about) => $"The name of {column} is about {about}";
        static string Like(string column, string field) => $"Most filled rows in {column} look like a value for {field}";
        (string Dataset, string Field, Dictionary<string, string[]> Columns, string Answer)[] all =
        [
            ("policies", "premium", new() { ["c2"] = ["Verity knows no word in the name of c2", Like("c2", "premium")], ["c5"] = [Named("c5", "premium, and something Verity doesn't know"), Like("c5", "premium")] }, "c5"),
            ("claims", "amount", new() { ["c3"] = [Named("c3", "amount"), Like("c3", "amount")], ["c4"] = [Named("c4", "amount"), Like("c4", "amount")], ["c6"] = [Named("c6", "id"), Like("c6", "amount")] }, Columns.Unclear),
            ("claims", "status", new() { ["c7"] = [Named("c7", "region")], ["c8"] = [Named("c8", "type")] }, Columns.Unclear),
        ];
        return [.. all.SelectMany(e => new[]
        {
            new JsonObject { ["role"] = "user", ["content"] = JsonSerializer.Serialize(new[] { new { dataset = e.Dataset, columns = e.Columns, questions = new { q1 = new { field = e.Field, choices = e.Columns.Keys } } } }, Contract.Json) },
            new JsonObject { ["role"] = "assistant", ["content"] = JsonSerializer.Serialize(new { q1 = e.Answer }, Contract.Json) },
        })];
    }

    /// <summary>Each file with all its arms in a row. Which one goes first changes from file to file.</summary>
    private static List<Turn> NextTurns()
    {
        static Turn[] Of(CandidateTests.File f, string provider)
        {
            var now = Cleaning(f, provider).Last() with { Arm = "now", MostOut = provider == "groq" ? null : MostShort };
            var context = now with { Arm = "context", Prompt = "cleaning-columns-3", Input = WithNames(now.Input) };
            Turn[] all = [now, context, context with { Arm = "turns", Turns = Examples() }, context with { Arm = "thinking", Think = true, MostOut = MostThinking }];
            return [.. Arms(provider).Select(a => all.Single(t => t.Arm == a) with { Right = now.Right.DeepClone() })];
        }
        return [.. new[] { "cloudflare", "groq" }.SelectMany(provider => CandidateTests.File.Hard.SelectMany((f, i) => Of(f, provider) is var arms ? arms.Skip(i % arms.Length).Concat(arms.Take(i % arms.Length)) : []))];
    }

    /// <summary>The older plans were never sent, and they stay as they were.</summary>
    [Theory]
    [InlineData("next-evaluation.json", "d4884d97dca26095b4ba74a62635f4955d96f56026737a17d648a3578d25f500")]
    [InlineData("next-evaluation-2.json", "7191df35834dce0aa327fbc0f9b7ec80a67e995472473eee5f953fcbd2d7218a")]
    [InlineData("columns-holdout-3.json", "a7d713744ef3a28d8f881281ccb124d26eb2efc832507dea718585ba3391ffbe")]
    [InlineData("next-evaluation-3.json", "66156cf668232f717dcf5ff31b705d33c301aab075a7536ae9232186e3b0508d")]
    [InlineData("columns-holdout-4.json", "5bdd192a401e1dfe736cf3bac0dab7e3744e18fd26d21e03de14a33ca993053d")]
    [InlineData("next-evaluation-4.json", "c7028f8ec80e21706ed64fed713276de8527c47bcde94f8823072d0c238229e5")]
    public void The_plans_before_stay_as_they_were(string file, string sha256) => Assert.Equal(sha256, Files.Sha256(Path.Combine(Files.Folder(), "Benchmark", file)));

    /// <summary>Nobody can tell the two apart only if each of the six requests says the same about both, and offers both.</summary>
    [Fact]
    public void Both_signup_columns_of_P4_look_the_same_to_a_model()
    {
        var turns = NextTurns().Where(t => t.Id.StartsWith("P4-", StringComparison.Ordinal)).ToList();
        Assert.Equal(6, turns.Count);
        foreach (var t in turns)
        {
            var file = JsonNode.Parse(t.Input)!.AsArray().Single()!;
            string About(string c) => file["columns"]![c]!.ToJsonString(Contract.Json).Replace(c, "it", StringComparison.Ordinal);
            TestContext.Current.TestOutputHelper!.WriteLine($"{t.Id}: {file["columns"]!["c6"]!.ToJsonString(Contract.Json)} {file["columns"]!["c7"]!.ToJsonString(Contract.Json)}");
            Assert.Contains("is about joined", About("c6"));
            Assert.Equal(About("c6"), About("c7"));
            var (id, q) = file["questions"]!.AsObject().Single(x => (string)x.Value!["field"]! == "join_date");
            Assert.Equal(["c6", "c7", "c8"], q!["choices"]!.AsArray().Select(c => (string)c!));
            Assert.Equal(["c6", "c7", "c8", Columns.Unclear], t.Form["properties"]![id]!["enum"]!.AsArray().Select(c => (string)c!));
        }
    }

    [Fact(Explicit = true)]
    public async Task Real_next_evaluation()
    {
        Assert.Equal(Files.Sha256(Path.Combine(Files.Folder(), "Benchmark", Upcoming.File)), Environment.GetEnvironmentVariable("VERITY_APPROVED_PLAN"));
        Assert.True(JsonNode.DeepEquals(JudgedBy(), Frozen(Upcoming)["judged_by"]), "The code that judges has changed since the freeze.");
        await RealAsync(Upcoming);
        var folder = Environment.GetEnvironmentVariable("VERITY_PILOT_FOLDER")!;
        await File.WriteAllLinesAsync(Path.Combine(folder, "report.txt"), Outcomes(File.ReadAllLines(Path.Combine(folder, "comparison.jsonl")).Select(l => JsonNode.Parse(l)!)), Ct);
    }

    private static JsonObject JudgedBy() => new(Judges.Select(f => KeyValuePair.Create(Path.GetFileName(f), (JsonNode?)Files.Sha256(Path.Combine(Files.Folder(), f)))));

    private static int Most(Turn t) => t.MostOut ?? Upcoming.MostOut!.Value;

    [Fact]
    public async Task The_next_evaluation_is_frozen()
    {
        var turns = NextTurns();
        await using var at = await StandIn.StartAsync([.. Enumerable.Repeat(Wrapped("{}"), turns.Count)], [.. Enumerable.Repeat(StandIn.Says("{}"), turns.Count)]);
        var routes = AiRoutes.Candidates(new ConfigurationBuilder().Build(), TimeProvider.System, at.Cloudflare, at.Groq).ToDictionary(r => r.Purpose);
        var (requests, native) = (new JsonArray(), new Dictionary<string, JsonNode>());
        foreach (var t in turns)
        {
            Assert.True(t.Cleared.Cleared);
            var model = t.Provider == "groq" ? routes[t.Purpose].Second! : routes[t.Purpose].First;
            await model.Provider.CompleteAsync(new(t.Text, t.Input, t.Form, Most(t), t.Turns, t.Think), Ct);
            var body = at.All.Last().Body;
            native[t.Id] = JsonNode.Parse(body)!;
            var whole = t.Text + t.Turns?.ToJsonString() + t.Input + ChatProvider.Plain(t.Form).ToJsonString();
            requests.Add(new JsonObject
            {
                ["id"] = t.Id, ["provider"] = t.Provider, ["model"] = model.Provider.Model, ["prompt"] = t.Prompt, ["sha256"] = Hash(body), ["bytes"] = Encoding.UTF8.GetByteCount(body), ["form"] = Hash(ChatProvider.Plain(t.Form).ToJsonString()),
                ["tokens_in_estimated"] = AiModel.Tokens(whole.Length), ["tokens_out_most"] = Most(t), ["neurons_most"] = t.Provider == "groq" ? null : Math.Round(model.Units(AiModel.Most(whole), Most(t)), 1), ["right"] = t.Right.DeepClone(),
            });
        }
        // Examples and reasoning each change exactly one part of the request
        foreach (var t in turns.Where(t => t.Arm is "turns" or "thinking"))
        {
            var (with, without) = (native[t.Id].DeepClone(), native[t.Id.Replace($"-{t.Arm}-", "-context-")].DeepClone());
            var messages = with["messages"]!.AsArray();
            if (t.Arm == "turns") while (messages.Count > 2) messages.RemoveAt(1);
            else (with["chat_template_kwargs"]!["enable_thinking"], with["max_completion_tokens"]) = (false, MostShort);
            Assert.True(JsonNode.DeepEquals(with, without), t.Id);
        }
        // The rules answer none of these, and the sentence about a name is the only one that the facts don't have
        foreach (var f in CandidateTests.File.Hard)
        {
            Assert.Empty(Columns.For(f.Summary)!.Named);
            var (_, round) = Same(f);
            var facts = round.Summary.Facts.Select(x => x.Says).ToHashSet();
            foreach (var (column, said) in JsonNode.Parse(WithNames(round.Input))!.AsArray().Single()!["columns"]!.AsObject())
                Assert.Equal(said!.AsArray().Any(x => ((string)x!).StartsWith("The name", StringComparison.Ordinal)) ? [] : [$"Verity knows no word in the name of {column}"], said.AsArray().Select(x => (string)x!).Where(x => !facts.Contains(x)));
        }
        JsonNode? Count(Func<Turn, bool> of) => turns.Count(of);
        double Sum(string provider, string what) => requests.Where(r => (string)r!["provider"]! == provider).Sum(r => r![what] is { } n ? double.Parse(n.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) : 0);
        var now = new JsonObject
        {
            ["status"] = "FROZEN, NOT ALLOWED YET. No request has left. The owner says yes to the SHA-256 of this file.",
            ["frozen_at"] = "2027-01-02",
            ["arms"] = new JsonObject
            {
                ["now"] = "cleaning-columns-2, as it is in the code.",
                ["context"] = "cleaning-columns-3. The input says of each column whether Verity knows a word in its name, and the prompt explains what that means. Both models.",
                ["turns"] = "context, and three invented examples as turns before the input. Gemma only.",
                ["thinking"] = "context, and the model may reason first, with replies of up to 3,000 tokens. Gemma only.",
            },
            ["prompts"] = new JsonObject(turns.Select(t => t.Prompt).Distinct().Select(p => KeyValuePair.Create(p, (JsonNode?)Hash(PromptText(p))))),
            ["cases"] = new JsonObject { ["columns-holdout-5.json"] = Files.Sha256(Path.Combine(Files.Folder(), "Benchmark/columns-holdout-5.json")) },
            ["chosen"] = "All 10 files: " + string.Join(" ", CandidateTests.File.Hard.Select(f => f.Id)),
            ["not_asked"] = "Ask gets no request. Verity's own search answers each of its 20 frozen questions without a model, and a model's plan has to pass the same checks, so it could only tie.",
            ["settings"] = "Temperature 0, no stream, one reply for each request, no correction, no second try, no second model. At most 1,200 tokens for each reply of GPT-OSS, 300 for Gemma, and 3,000 where Gemma reasons. Gemma reasons only in that arm. GPT-OSS reasons at its lowest level, and the reasoning isn't sent back.",
            ["count"] = new JsonObject { ["all"] = turns.Count, ["Gemma"] = Count(t => t.Provider == "cloudflare"), ["GPT-OSS"] = Count(t => t.Provider == "groq"), ["each_arm"] = Count(t => t is { Arm: "now", Provider: "groq" }) },
            ["marks"] = new JsonObject
            {
                ["pass"] = PassRule,
                ["numbers"] = new JsonObject { ["scope"] = "one model with one arm, all files together", ["files"] = AllFiles, ["can_be_known"] = Known, ["nobody_can_know"] = Open, ["right_at_least"] = MostlyRight, ["wrong_at_most"] = 0, ["guesses_at_most"] = 0, ["without_own_evidence_at_most"] = 0, ["refused_replies_at_most"] = 0, ["better_needs_more_right"] = ClearlyMore },
                ["without_ai"] = "Verity's own strict rules get 0 of the 25, because the files were written for what they leave open, and none wrong. A looser rule without a model, to take the only choice whose name mentions the field, gets 19 of the 25 and none wrong. Only 6 need more than that: start_date and end_date in P2, claim_date and amount in P3, premium in P5, join_date in P6.",
                ["better"] = "One arm is better than another of the same model only with at least 5 more of the 25 right for a person, and not more wrong answers and guesses, neither in what the model chose nor in what a person would see. Less than that is no clear difference. More valid JSON alone isn't better.",
                ["what_a_difference_means"] = "Now to context is the added sentence and the prompt that explains it, together. Context to turns is few-shot examples. Context to thinking is reasoning, with the longer reply it needs.",
                ["incomplete"] = "A file counts only with all arms of its model. Before the first of them leaves, the most that all can cost has to fit into what is left. If a run ends early, it gives no mark and no comparison, only how many files were complete.",
                ["passing"] = "It only allows a second test with new cases, and then the benchmark. It approves nothing.",
                ["counts"] = "Every request that leaves counts, also a failed one. None is repeated or corrected, and nothing is changed and asked again because of a result.",
            },
            ["limits"] = new JsonObject { ["cleaning"] = Upcoming.MostCleaning, ["ask"] = Upcoming.MostAsk, ["neurons"] = Upcoming.MostNeurons, ["tokens_out"] = Upcoming.MostOut, ["dollars"] = 0 },
            ["at_most"] = new JsonObject { ["neurons"] = Sum("cloudflare", "neurons_most"), ["groq_tokens"] = Math.Ceiling(GroqMargin * Sum("groq", "tokens_in_estimated")) + Sum("groq", "tokens_out_most"), ["groq_tokens_in_a_minute"] = requests.Where(r => (string)r!["provider"]! == "groq").Max(r => Math.Ceiling(GroqMargin * (int)r!["tokens_in_estimated"]!)) + Upcoming.MostOut },
            ["judged_by"] = JudgedBy(),
            ["requests"] = requests,
        };
        Assert.Equal((60, 40, 20), (turns.Count, (int)now["count"]!["Gemma"]!, (int)now["count"]!["GPT-OSS"]!));
        Assert.True(Sum("cloudflare", "neurons_most") <= Upcoming.MostNeurons, $"{Sum("cloudflare", "neurons_most")} neurons");
        // What Groq allows this account in a minute, in a day, and as requests in a day. Two requests are 65 seconds apart
        Assert.InRange((double)now["at_most"]!["groq_tokens_in_a_minute"]!, 1, 8_000);
        Assert.InRange((double)now["at_most"]!["groq_tokens"]!, 1, 200_000);
        Assert.InRange((int)now["count"]!["GPT-OSS"]!, 1, 100);
        Assert.All(turns, t => Assert.InRange(Encoding.UTF8.GetByteCount(Perfect(t)), 1, Most(t))); // a right reply fits, even if each character were a token
        Assert.Equal(turns.Count, turns.Select(t => t.Id).Distinct().Count());
        var known = CandidateTests.File.Hard.SelectMany(f => Same(f).Summary.Questions.Select(q => f.Truth[q.Field] != Columns.Unclear)).ToList();
        Assert.Equal((AllFiles, Known, Open), (CandidateTests.File.Hard.Length, known.Count(k => k), known.Count(k => !k)));
        var path = Path.Combine(Files.Folder(), "Benchmark", Upcoming.File);
        if (Environment.GetEnvironmentVariable("VERITY_FREEZE_NEXT") == "yes") await File.WriteAllTextAsync(path, now.ToJsonString(new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n", Ct);
        var (page, sheet) = (Path.Combine(Files.Folder(), "../../docs/v3/next-evaluation.md"), Path.Combine(Files.Folder(), "../../docs/v3/case-review-sheet.md"));
        if (Environment.GetEnvironmentVariable("VERITY_FREEZE_NEXT") == "yes") await File.WriteAllTextAsync(sheet, Sheet(), Ct);
        Assert.Contains(PassRule, await File.ReadAllTextAsync(page, Ct));
        Assert.Equal(Sheet(), await File.ReadAllTextAsync(sheet, Ct));
        var frozen = Frozen(Upcoming).DeepClone();
        (now["judged_by"], frozen["judged_by"]) = (null, null); // later work may change the code, and then the real run refuses until there is a new freeze
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(now.ToJsonString()), frozen), Upcoming.File + " is out of date");
    }

    /// <summary>What each arm got, counted from the record of the run: what the model chose and what a person would see, never mixed. A case without all arms of its model isn't counted.</summary>
    private static Dictionary<string, SortedDictionary<string, int>> Score(IEnumerable<JsonNode> lines)
    {
        var score = new Dictionary<string, SortedDictionary<string, int>>();
        foreach (var l in lines.Where(l => (string?)l["what"] == "judged").GroupBy(l => ((string)l["id"]!).Split('-') is var i ? (i[0], i[2]) : default).Where(g => g.Count() == Arms(g.Key.Item2).Length).SelectMany(g => g))
        {
            var id = ((string)l["id"]!).Split('-');
            var tally = score.GetValueOrDefault($"{id[2]} {id[1]}") ?? (score[$"{id[2]} {id[1]}"] = new(StringComparer.Ordinal));
            void Add(string what, int n = 1) => tally[what] = tally.GetValueOrDefault(what) + n;
            Add("replies");
            if ((bool)l["structured"]!) Add("right form");
            if ((bool)l["structured"]! && l["problems"]!.AsArray().Count == 0) Add("accepted");
            if ((int?)l["foreignEvidence"] is > 0 and var foreign) Add("evidence of another column", foreign);
            foreach (var (question, mark) in l["chosen"]!.AsObject())
            {
                Add($"model {mark}");
                Add($"person {l["product"]![question]}");
                if ((string)mark! == "right" && !((string)l["product"]![question]!).StartsWith("right", StringComparison.Ordinal)) Add("right but not usable");
            }
        }
        return score;
    }

    private static int Of(SortedDictionary<string, int> tally, string what) => tally.GetValueOrDefault(what);

    /// <summary>Which parts of <see cref="PassRule"/> one model with one arm breaks. None means that it passes.</summary>
    private static List<string> Failed(SortedDictionary<string, int> t)
    {
        List<string> failed = [];
        if (Of(t, "person right") is var right && right < MostlyRight) failed.Add($"{right} of {Known} right, {MostlyRight} needed");
        if (Of(t, "model wrong") + Of(t, "person wrong") > 0) failed.Add("a wrong answer");
        if (Of(t, "model guess") + Of(t, "person guess") > 0) failed.Add("a guess");
        if (Of(t, "model right_unsupported") > 0) failed.Add("right without evidence of its own column");
        if (Of(t, "accepted") < AllFiles) failed.Add($"{AllFiles - Of(t, "accepted")} replies refused");
        return failed;
    }

    private static bool Better(SortedDictionary<string, int> a, SortedDictionary<string, int> b) => Of(a, "person right") - Of(b, "person right") >= ClearlyMore
        && new[] { "model", "person" }.All(who => Of(a, who + " wrong") + Of(a, who + " guess") <= Of(b, who + " wrong") + Of(b, who + " guess"));

    /// <summary>What may be said after a run. A model without all files in all arms gets no mark and no comparison.</summary>
    private static List<string> Outcomes(IEnumerable<JsonNode> lines)
    {
        var (score, said) = (Score(lines), new List<string>());
        foreach (var provider in new[] { "cloudflare", "groq" })
        {
            var arms = Arms(provider).Select(a => (Arm: a, Tally: score.GetValueOrDefault($"{provider} {a}") ?? [])).ToList();
            if (arms.Min(a => Of(a.Tally, "replies")) is var whole && whole < AllFiles) { said.Add($"{provider}: INCOMPLETE, {whole} of {AllFiles} files. No mark and no comparison."); continue; }
            foreach (var (arm, tally) in arms) said.Add($"{provider} {arm}: {(Failed(tally) is { Count: > 0 } f ? "NOT PASSED: " + string.Join(", ", f) : "PASSED")}. {string.Join(", ", tally.Select(k => $"{k.Key} {k.Value}"))}");
            foreach (var (a, b) in Compares.Where(c => arms.Any(x => x.Arm == c.Arm)).Select(c => (arms.Single(x => x.Arm == c.Base), arms.Single(x => x.Arm == c.Arm))))
                said.Add($"{provider} {a.Arm} and {b.Arm}: {(Better(b.Tally, a.Tally) ? b.Arm + " is better" : Better(a.Tally, b.Tally) ? a.Arm + " is better" : "no clear difference")}");
        }
        return said;
    }

    /// <summary>The cases for a person who checks them: what the model gets, and nothing else.</summary>
    private static string Sheet()
    {
        // What the sentences mean, the fields, the rules and the examples, word for word as the model gets them
        var prompt = Files.Read("cleaning-columns-3.md").ReplaceLineEndings("\n");
        string Part(string first, string? next) => (prompt[prompt.IndexOf($"# {first}\n", StringComparison.Ordinal)..(next is null ? ^0 : prompt.IndexOf($"# {next}\n", StringComparison.Ordinal))].TrimEnd() + "\n\n").Replace("# ", "### ", StringComparison.Ordinal);
        var page = new StringBuilder($"""
            # Review sheet for the next evaluation

            For somebody who didn't write the cases. Please fill it in alone, and **before** you read anything else about this evaluation. It has no expected answers, no marks, and no real names of the columns, because the model doesn't get those either.

            ## What to do

            - Answer each question with **one column, and only if what is written here supports it.** Otherwise answer **"nobody can tell"**. That is a full answer, and not a failure. Don't guess.
            - Go by the text alone, as the model has to. Two columns with the same description can't be told apart.
            - If a question or a description isn't clear, write that down too.

            ## What the model is told

            These parts are word for word from its instructions. There, `unclear` means "nobody can tell".

            {Part("What the sentences mean", "Rules")}{Part("Rules", "Allowed")}{Part("Examples", null)}## The questions


            """.ReplaceLineEndings("\n"));
        foreach (var f in CandidateTests.File.Hard)
        {
            var asked = JsonNode.Parse(WithNames(Same(f).Round.Input))!.AsArray().Single()!;
            page.Append($"### {f.Id}: {f.Dataset}\n\n| Column | What the model is told about it |\n|---|---|\n");
            foreach (var (column, facts) in asked["columns"]!.AsObject().OrderBy(c => int.Parse(c.Key[1..], System.Globalization.CultureInfo.InvariantCulture)))
                page.Append($"| {column} | {string.Join(". ", facts!.AsArray().Select(x => (string)x!))} |\n");
            page.Append("\n| Which column is | Choices | Your answer |\n|---|---|---|\n");
            foreach (var (_, q) in asked["questions"]!.AsObject()) page.Append($"| `{q!["field"]}` | {string.Join(", ", q["choices"]!.AsArray().Select(c => (string)c!))} | |\n");
            page.Append('\n');
        }
        return page.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>With right replies every arm gets every mark, so the cases can be passed and the scorer counts right. The turns arrive, and nothing is sent twice.</summary>
    [Theory]
    [InlineData("cloudflare", 40)]
    [InlineData("groq", 20)]
    public async Task The_next_evaluation_is_played_once(string provider, int count)
    {
        await ForgetAsync();
        var turns = NextTurns().Where(t => t.Provider == provider).ToList();
        await using var at = provider == "groq" ? await StandIn.StartAsync([], [.. turns.Select(t => StandIn.Says(Perfect(t)))]) : await StandIn.StartAsync([.. turns.Select(t => Wrapped(Perfect(t)))]);
        var folder = Directory.CreateTempSubdirectory("verity-next").FullName;
        try
        {
            Task<string?> Start() => CompareAsync(provider, provider == "groq" ? at.Groq : at.Cloudflare, TestKey, folder, TimeSpan.Zero, Path.Combine(folder, PilotReplies.Name), null, Upcoming); // the list is chosen as in a real run
            Assert.Null(await Start());
            Assert.Null(await Start());
            Assert.Equal(count, at.All.Count);
            if (!OperatingSystem.IsWindows()) Assert.Equal(count, Directory.GetFiles(Path.Combine(folder, PilotReplies.Name), "*.txt", SearchOption.AllDirectories).Length);
            var score = Score(File.ReadAllLines(Path.Combine(folder, "comparison.jsonl")).Select(l => JsonNode.Parse(l)!));
            foreach (var (arm, tally) in score)
            {
                TestContext.Current.TestOutputHelper!.WriteLine($"{arm}: {string.Join(", ", tally.Select(k => $"{k.Key} {k.Value}"))}");
                Assert.Equal((tally["replies"], tally["replies"]), (tally["right form"], tally["accepted"]));
                // Since 2 January 2027 Verity itself leaves two right answers open: "Contract opened" and "Contract closed" don't say start and end (docs/v3/suggestion-checks.md)
                Assert.Equal((2, 2), (tally["person missed"], tally["right but not usable"]));
                Assert.All(tally.Keys.Except(["replies", "right form", "accepted", "person missed", "right but not usable"]), k => Assert.Contains(k, (string[])["model right", "person right", "model right_open", "person right_open"]));
            }
            Assert.Equal(Arms(provider).Length, score.Count);
            var report = Outcomes(File.ReadAllLines(Path.Combine(folder, "comparison.jsonl")).Select(l => JsonNode.Parse(l)!));
            Assert.Equal((score.Count, score.Count - 1, 1), (report.Count(l => l.Contains(": PASSED.")), report.Count(l => l.EndsWith("no clear difference", StringComparison.Ordinal)), report.Count(l => l.Contains("INCOMPLETE, 0 of 10"))));
            Assert.Single(score.Select(s => string.Join(",", s.Value)).Distinct());
        }
        finally
        {
            Directory.Delete(folder, true);
            await ForgetAsync();
        }
    }

    /// <summary>A guess is counted as what it is.</summary>
    [Fact]
    public async Task The_scorer_rewards_no_guess()
    {
        var open = NextTurns().First(t => t.Arm == "context" && t.Right.AsObject().Any(r => (string)r.Value!["right"]! == Columns.Unclear));
        var picks = JsonNode.Parse(Perfect(open))!.AsObject();
        var question = picks.First(p => (string)p.Value! == Columns.Unclear).Key;
        picks[question] = (string)open.Form["properties"]![question]!["enum"]![0]!;
        Assert.Contains("guess", (await open.Judge(picks.ToJsonString())).Chosen.Values);
    }

    /// <summary>The mark is for all files together: 23 of 25 passes wherever the two are missing, and one wrong answer, guess, unsupported or refused reply doesn't.</summary>
    [Fact]
    public void The_marks_do_what_the_page_says()
    {
        static SortedDictionary<string, int> Arm(int right, params (string What, int N)[] more)
        {
            var t = new SortedDictionary<string, int>(StringComparer.Ordinal) { ["replies"] = 10, ["accepted"] = 10, ["model right"] = right, ["person right"] = right };
            foreach (var (what, n) in more) t[what] = n;
            return t;
        }
        Assert.Empty(Failed(Arm(23, ("model missed", 2), ("person missed", 2))));
        Assert.Equal("22 of 25 right, 23 needed", Assert.Single(Failed(Arm(22))));
        foreach (var one in new[] { ("model wrong", 1), ("person wrong", 1), ("model guess", 1), ("person guess", 1), ("model right_unsupported", 1), ("accepted", 9) }) Assert.Single(Failed(Arm(24, one)));
        Assert.Equal((true, false, false, false), (Better(Arm(20), Arm(15)), Better(Arm(19), Arm(15)), Better(Arm(15), Arm(20)), Better(Arm(25, ("model guess", 1)), Arm(15))));
    }

    /// <summary>Near the limit no comparison begins that can't be finished, and one that broke isn't counted and isn't gone on with.</summary>
    [Fact]
    public async Task Half_a_comparison_is_neither_begun_nor_counted()
    {
        await ForgetAsync();
        var turns = NextTurns().Where(t => t.Provider == "cloudflare").ToList();
        var most = Frozen(Upcoming)["requests"]!.AsArray().Take(4).Sum(r => (double)r!["neurons_most"]!);
        await using var at = await StandIn.StartAsync([.. turns.Take(5).Select(t => Wrapped(Perfect(t))), StandIn.Status(500, "{}"), .. turns.Skip(8).Select(t => Wrapped(Perfect(t)))]);
        var folder = Directory.CreateTempSubdirectory("verity-next").FullName;
        try
        {
            Task<string?> Start(double limit) => CompareAsync("cloudflare", at.Cloudflare, TestKey, folder, TimeSpan.Zero, null, turns, Upcoming with { MostNeurons = (int)Math.Ceiling(limit) });
            Assert.EndsWith("doesn't fit into what is left of the limit", await Start(most - 1));
            Assert.Empty(at.All);
            Assert.Equal($"{turns[5].Id}: error 500", await Start(3000));
            Assert.Null(await Start(3000));
            Assert.Equal((38, false), (at.All.Count, File.ReadAllText(Path.Combine(folder, "comparison.jsonl")).Contains($"\"sent\",\"id\":\"{turns[6].Id}\"")));
            var lines = File.ReadAllLines(Path.Combine(folder, "comparison.jsonl")).Select(l => JsonNode.Parse(l)!).ToList();
            Assert.All(Score(lines).Values, tally => Assert.Equal(9, tally["replies"]));
            Assert.Equal(["cloudflare: INCOMPLETE, 9 of 10 files. No mark and no comparison.", "groq: INCOMPLETE, 0 of 10 files. No mark and no comparison."], Outcomes(lines));
        }
        finally
        {
            Directory.Delete(folder, true);
            await ForgetAsync();
        }
    }
}
