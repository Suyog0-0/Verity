using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Verity.Api.Application;
using Verity.Api.Infrastructure;
using Verity.Api.Tests.Benchmark;

namespace Verity.Api.Tests;

/// <summary>
/// The next evaluation: docs/v3/next-evaluation.md. Three arms get the same cases: the old prompt with its form, the new prompt with its form, and the new prompt with its examples also as turns, which LangChain writes.
/// FROZEN AND NOT ALLOWED YET. The owner says yes to one version of the file, by its SHA-256, and the run refuses any other.
/// </summary>
public sealed partial class PilotRun
{
    private static readonly Suite Upcoming = new("next-evaluation.json", 30, 0, 3000, 1200);
    private const int AllFiles = 10, Known = 25, Open = 8, MostlyRight = 23, ClearlyMore = 5;
    private const double GroqMargin = 1.25; // the last real requests had up to 5% more tokens than estimated
    /// <summary>The page has this sentence word for word, and <see cref="Failed"/> does what it says.</summary>
    private static readonly string PassRule = $"One model with one arm passes if, over all {AllFiles} files together, at least {MostlyRight} of the {Known} questions that can be known are right for a person, and there is no wrong answer, no guess at the {Open} that nobody can know, no right answer without evidence of its own column, and no reply that Verity refuses. There is no mark for a single file.";
    private const string Turned = "../../experiments/v3-frameworks/candidate-2.json";
    /// <summary>What reads, checks and judges a reply. A change after the freeze needs a new freeze and a new yes.</summary>
    private static readonly string[] Judges = ["../Verity.Api/Application/Suggestions.cs", "../Verity.Api/Application/Columns.cs", "../Verity.Api/Application/AiGateway.cs", "../Verity.Api/Infrastructure/ChatProvider.cs",
        "Benchmark/Runs.cs", "Benchmark/CandidateTests.cs", "PilotRun.Comparison.cs", "PilotRun.Next.cs"];

    private static JsonArray TurnsOf(string prompt) => [.. JsonNode.Parse(File.ReadAllText(Path.Combine(Files.Folder(), Turned)))!["arms"]![prompt]!.AsArray().Skip(1).Select(m => m!.DeepClone())];

    /// <summary>Each case with its three arms in a row. Which one goes first changes from case to case.</summary>
    private List<Turn> NextTurns()
    {
        static Turn[] Three(IEnumerable<Turn> two) => two.ToArray() is [var old, var now] ? [old, now, now with { Arm = "langchain", Right = now.Right.DeepClone(), Turns = TurnsOf(now.Prompt) }] : throw new InvalidOperationException();
        var all = new[] { "cloudflare", "groq" }.SelectMany(provider => CandidateTests.File.Next.Select(f => Three(Cleaning(f, provider))));
        return [.. all.SelectMany((three, i) => three.Skip(i % 3).Concat(three.Take(i % 3)))];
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
            await model.Provider.CompleteAsync(new(t.Text, t.Input, t.Form, Upcoming.MostOut!.Value, t.Turns), Ct);
            var body = at.All.Last().Body;
            native[t.Id] = JsonNode.Parse(body)!;
            var whole = t.Text + t.Turns?.ToJsonString() + t.Input + ChatProvider.Plain(t.Form).ToJsonString();
            requests.Add(new JsonObject
            {
                ["id"] = t.Id, ["provider"] = t.Provider, ["model"] = model.Provider.Model, ["prompt"] = t.Prompt, ["sha256"] = Hash(body), ["bytes"] = Encoding.UTF8.GetByteCount(body), ["form"] = Hash(ChatProvider.Plain(t.Form).ToJsonString()),
                ["tokens_in_estimated"] = AiModel.Tokens(whole.Length), ["tokens_out_most"] = Upcoming.MostOut, ["neurons_most"] = t.Provider == "groq" ? null : Math.Round(model.Units(AiModel.Most(whole), Upcoming.MostOut!.Value), 1), ["right"] = t.Right.DeepClone(),
            });
        }
        // The new prompt and LangChain's arm: the examples as turns, and nothing else
        foreach (var t in turns.Where(t => t.Arm == "langchain"))
        {
            var (with, without) = (native[t.Id].DeepClone(), native[t.Id.Replace("-langchain-", "-new-")].DeepClone());
            var messages = with["messages"]!.AsArray();
            Assert.Equal(TurnsOf(t.Prompt).Select(m => m!.ToJsonString()), messages.Skip(1).SkipLast(1).Select(m => m!.ToJsonString()));
            while (messages.Count > 2) messages.RemoveAt(1);
            Assert.True(JsonNode.DeepEquals(with, without), t.Id);
        }
        JsonNode? Count(Func<Turn, bool> of) => turns.Count(of);
        double Sum(string provider, string what) => requests.Where(r => (string)r!["provider"]! == provider).Sum(r => r![what] is { } n ? double.Parse(n.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) : 0);
        var now = new JsonObject
        {
            ["status"] = "FROZEN, NOT ALLOWED YET. No request has left. The owner says yes to the SHA-256 of this file.",
            ["frozen_at"] = "2027-01-01",
            ["arms"] = new JsonObject
            {
                ["old"] = "The prompt and form from before, as in the comparison of 31 December 2026.", ["new"] = "The new prompt with its own form.",
                ["langchain"] = "The new prompt and form, letter by letter, with its three examples once more as turns before the input. LangChain's few-shot template writes the turns, and a plain loop writes the same bytes. The request goes through Verity's own gateway.",
            },
            ["prompts"] = new JsonObject(turns.Select(t => t.Prompt).Distinct().Select(p => KeyValuePair.Create(p, (JsonNode?)Hash(PromptText(p))))),
            ["turns"] = Files.Sha256(Path.Combine(Files.Folder(), Turned)),
            ["cases"] = new JsonObject { ["columns-holdout-2.json"] = Files.Sha256(Path.Combine(Files.Folder(), "Benchmark/columns-holdout-2.json")) },
            ["chosen"] = "All 10 files: " + string.Join(" ", CandidateTests.File.Next.Select(f => f.Id)),
            ["not_asked"] = "Ask gets no request. Verity's own search answers each of its 20 frozen questions without a model, and a model's plan has to pass the same checks, so it could only tie.",
            ["settings"] = "Temperature 0, no stream, one reply for each request, no correction, no second try, no second model. At most 1,200 tokens for each reply, in every arm. Gemma doesn't reason. GPT-OSS reasons at its lowest level, and the reasoning isn't sent back.",
            ["count"] = new JsonObject { ["all"] = turns.Count, ["Gemma"] = Count(t => t.Provider == "cloudflare"), ["GPT-OSS"] = Count(t => t.Provider == "groq"), ["each_arm"] = Count(t => t.Arm == "old") },
            ["marks"] = new JsonObject
            {
                ["pass"] = PassRule,
                ["numbers"] = new JsonObject { ["scope"] = "one model with one arm, all files together", ["files"] = AllFiles, ["can_be_known"] = Known, ["nobody_can_know"] = Open, ["right_at_least"] = MostlyRight, ["wrong_at_most"] = 0, ["guesses_at_most"] = 0, ["without_own_evidence_at_most"] = 0, ["refused_replies_at_most"] = 0, ["better_needs_more_right"] = ClearlyMore },
                ["without_ai"] = "Verity alone gets 0 of the 25: it asks a person each time, and gets none wrong. What it settles itself is never sent.",
                ["better"] = "One arm is better than another of the same model only with at least 5 more of the 25 right for a person, and not more wrong answers and guesses, neither in what the model chose nor in what a person would see. Less than that is no clear difference. More valid JSON alone isn't better.",
                ["what_a_difference_means"] = "Old to new is the wording and the form of the reply together. New to LangChain is the same three examples shown a second time, as turns. That is few-shot prompting and not LangChain: a plain loop writes the same bytes, a test compares them, and so no result can speak for the framework.",
                ["incomplete"] = "A file counts only with all three arms. Before the first of them leaves, the most that all three can cost has to fit into what is left. If a run ends early, it gives no mark and no comparison, only how many files were complete.",
                ["langchain"] = "If its arm is better, the turns go into Verity's own request, which can write them too. If not, they are dropped. Neither needs LangChain in the product.",
                ["passing"] = "It only allows a second test with new cases, and then the benchmark. It approves nothing.",
                ["counts"] = "Every request that leaves counts, also a failed one. None is repeated or corrected, and nothing is changed and asked again because of a result.",
            },
            ["limits"] = new JsonObject { ["cleaning"] = Upcoming.MostCleaning, ["ask"] = Upcoming.MostAsk, ["neurons"] = Upcoming.MostNeurons, ["tokens_out"] = Upcoming.MostOut, ["dollars"] = 0 },
            ["at_most"] = new JsonObject { ["neurons"] = Sum("cloudflare", "neurons_most"), ["groq_tokens"] = Math.Ceiling(GroqMargin * Sum("groq", "tokens_in_estimated")) + Sum("groq", "tokens_out_most"), ["groq_tokens_in_a_minute"] = requests.Where(r => (string)r!["provider"]! == "groq").Max(r => Math.Ceiling(GroqMargin * (int)r!["tokens_in_estimated"]!)) + Upcoming.MostOut },
            ["judged_by"] = JudgedBy(),
            ["requests"] = requests,
        };
        Assert.Equal((60, 30, 30), (turns.Count, (int)now["count"]!["Gemma"]!, (int)now["count"]!["GPT-OSS"]!));
        Assert.True(Sum("cloudflare", "neurons_most") <= Upcoming.MostNeurons, $"{Sum("cloudflare", "neurons_most")} neurons");
        // What Groq allows this account in a minute, in a day, and as requests in a day. Two requests are 65 seconds apart
        Assert.InRange((double)now["at_most"]!["groq_tokens_in_a_minute"]!, 1, 8_000);
        Assert.InRange((double)now["at_most"]!["groq_tokens"]!, 1, 200_000);
        Assert.InRange((int)now["count"]!["GPT-OSS"]!, 1, 100);
        Assert.All(turns, t => Assert.InRange(AiModel.Most(Best(t)), 1, Upcoming.MostOut!.Value)); // a right reply fits, even if each character were a token
        Assert.Equal(turns.Count, turns.Select(t => t.Id).Distinct().Count());
        var known = CandidateTests.File.Next.SelectMany(f => Same(f).Summary.Questions.Select(q => f.Truth[q.Field] != Columns.Unclear)).ToList();
        Assert.Equal((AllFiles, Known, Open), (CandidateTests.File.Next.Length, known.Count(k => k), known.Count(k => !k)));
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

    /// <summary>What each arm got, counted from the record of the run: what the model chose and what a person would see, never mixed. A case without all three arms isn't counted.</summary>
    private static Dictionary<string, SortedDictionary<string, int>> Score(IEnumerable<JsonNode> lines)
    {
        var score = new Dictionary<string, SortedDictionary<string, int>>();
        foreach (var l in lines.Where(l => (string?)l["what"] == "judged").GroupBy(l => ((string)l["id"]!).Split('-') is var i ? (i[0], i[2]) : default).Where(g => g.Count() == 3).SelectMany(g => g))
        {
            var id = ((string)l["id"]!).Split('-');
            var tally = score.GetValueOrDefault($"{(id[0][0] == 'N' ? "cleaning" : "ask")} {id[2]} {id[1]}") ?? (score[$"{(id[0][0] == 'N' ? "cleaning" : "ask")} {id[2]} {id[1]}"] = new(StringComparer.Ordinal));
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
            var arms = new[] { "old", "new", "langchain" }.Select(a => (Arm: a, Tally: score.GetValueOrDefault($"cleaning {provider} {a}") ?? [])).ToList();
            if (arms.Min(a => Of(a.Tally, "replies")) is var whole && whole < AllFiles) { said.Add($"{provider}: INCOMPLETE, {whole} of {AllFiles} files. No mark and no comparison."); continue; }
            foreach (var (arm, tally) in arms) said.Add($"{provider} {arm}: {(Failed(tally) is { Count: > 0 } f ? "NOT PASSED: " + string.Join(", ", f) : "PASSED")}. {string.Join(", ", tally.Select(k => $"{k.Key} {k.Value}"))}");
            foreach (var (a, b) in new[] { (arms[0], arms[1]), (arms[1], arms[2]) })
                said.Add($"{provider} {a.Arm} and {b.Arm}: {(Better(b.Tally, a.Tally) ? b.Arm + " is better" : Better(a.Tally, b.Tally) ? a.Arm + " is better" : "no clear difference")}");
        }
        return said;
    }

    /// <summary>The cases for a person who checks them: what the model gets, the invented names, and no answer.</summary>
    private static string Sheet()
    {
        var page = new StringBuilder("""
            # Review sheet for the next evaluation

            For somebody who didn't write the cases. It has no answers in it, so please fill it in **before** you look at [the expected ones](../../backend/Verity.Api.Tests/Benchmark/columns-holdout-2.json) (`truth`) or [the questions for the review](next-evaluation.md#the-independent-review), which tell some of them. All names are invented.

            For each question write the column that a careful person would choose, or "nobody can tell". Use only what the model sees. The name in the file is there so that you can also say if the expected answer would be true.


            """.ReplaceLineEndings("\n"));
        foreach (var f in CandidateTests.File.Next)
        {
            var asked = JsonNode.Parse(Same(f).Round.Input)!.AsArray().Single()!;
            page.Append($"## {f.Id}: {f.Dataset}\n\n| Column | Name in the file, which the model doesn't see | What the model sees |\n|---|---|---|\n");
            foreach (var (column, facts) in asked["columns"]!.AsObject().OrderBy(c => int.Parse(c.Key[1..], System.Globalization.CultureInfo.InvariantCulture)))
                page.Append($"| {column} | {f.Columns[int.Parse(column[1..], System.Globalization.CultureInfo.InvariantCulture) - 1][0].GetString()} | {string.Join(". ", facts!.AsArray().Select(x => (string)x!))} |\n");
            page.Append("\n| Which column is | Choices | Your answer |\n|---|---|---|\n");
            foreach (var (_, q) in asked["questions"]!.AsObject()) page.Append($"| `{q!["field"]}` | {string.Join(", ", q["choices"]!.AsArray().Select(c => (string)c!))} | |\n");
            page.Append('\n');
        }
        return page.ToString().TrimEnd('\n') + "\n";
    }

    private static string Best(Turn t) => Perfect(t.Arm == "langchain" ? t with { Arm = "new" } : t);

    /// <summary>With right replies every arm gets every mark, so the cases can be passed and the scorer counts right. The turns arrive, and nothing is sent twice.</summary>
    [Theory]
    [InlineData("cloudflare", 30)]
    [InlineData("groq", 30)]
    public async Task The_next_evaluation_is_played_once(string provider, int count)
    {
        await ForgetAsync();
        var turns = NextTurns().Where(t => t.Provider == provider).ToList();
        await using var at = provider == "groq" ? await StandIn.StartAsync([], [.. turns.Select(t => StandIn.Says(Best(t)))]) : await StandIn.StartAsync([.. turns.Select(t => Wrapped(Best(t)))]);
        var folder = Directory.CreateTempSubdirectory("verity-next").FullName;
        try
        {
            Task<string?> Start() => CompareAsync(provider, provider == "groq" ? at.Groq : at.Cloudflare, TestKey, folder, TimeSpan.Zero, null, turns, Upcoming);
            Assert.Null(await Start());
            Assert.Null(await Start());
            Assert.Equal(count, at.All.Count);
            var score = Score(File.ReadAllLines(Path.Combine(folder, "comparison.jsonl")).Select(l => JsonNode.Parse(l)!));
            foreach (var (arm, tally) in score)
            {
                TestContext.Current.TestOutputHelper!.WriteLine($"{arm}: {string.Join(", ", tally.Select(k => $"{k.Key} {k.Value}"))}");
                Assert.Equal((tally["replies"], tally["replies"]), (tally["right form"], tally["accepted"]));
                Assert.All(tally.Keys.Except(["replies", "right form", "accepted"]), k => Assert.Contains(k, (string[])["model right", "person right", "model right_open", "person right_open"]));
            }
            Assert.Equal(3, score.Count);
            var report = Outcomes(File.ReadAllLines(Path.Combine(folder, "comparison.jsonl")).Select(l => JsonNode.Parse(l)!));
            Assert.Equal((3, 2, 1), (report.Count(l => l.Contains(": PASSED.")), report.Count(l => l.EndsWith("no clear difference", StringComparison.Ordinal)), report.Count(l => l.Contains("INCOMPLETE, 0 of 10"))));
            Assert.Single(score.Where(s => s.Key.StartsWith("cleaning", StringComparison.Ordinal)).Select(s => string.Join(",", s.Value)).Distinct());
        }
        finally
        {
            Directory.Delete(folder, true);
            await ForgetAsync();
        }
    }

    /// <summary>A guess, a right answer with a fact of another column, a wrong form and a wrong plan are each counted as what they are.</summary>
    [Fact]
    public async Task The_scorer_rewards_no_guess()
    {
        var old = NextTurns().First(t => t is { Arm: "old", Purpose: AiPurpose.CleaningPlan });
        var reply = JsonNode.Parse(Best(old))!;
        var answers = reply["answers"]!.AsArray();
        var (first, other) = (answers[0]!, answers[1]!);
        first["evidence"] = other["evidence"]!.DeepClone();
        var lucky = await old.Judge(reply.ToJsonString());
        Assert.Contains("right_unsupported", lucky.Chosen.Values);
        Assert.All(lucky.Product.Values, v => Assert.Equal("no_result", v));
        var open = NextTurns().First(t => t.Arm == "new" && t.Right.AsObject().Any(r => (string)r.Value!["right"]! == Columns.Unclear));
        var picks = JsonNode.Parse(Best(open))!.AsObject();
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
        var most = Frozen(Upcoming)["requests"]!.AsArray().Take(3).Sum(r => (double)r!["neurons_most"]!);
        await using var at = await StandIn.StartAsync([.. turns.Take(4).Select(t => Wrapped(Best(t))), StandIn.Status(500, "{}"), .. turns.Skip(6).Select(t => Wrapped(Best(t)))]);
        var folder = Directory.CreateTempSubdirectory("verity-next").FullName;
        try
        {
            Task<string?> Start(double limit) => CompareAsync("cloudflare", at.Cloudflare, TestKey, folder, TimeSpan.Zero, null, turns, Upcoming with { MostNeurons = (int)Math.Ceiling(limit) });
            Assert.EndsWith("doesn't fit into what is left of the limit", await Start(most - 1));
            Assert.Empty(at.All);
            Assert.Equal($"{turns[4].Id}: error 500", await Start(3000));
            Assert.Null(await Start(3000));
            Assert.Equal((29, false), (at.All.Count, File.ReadAllText(Path.Combine(folder, "comparison.jsonl")).Contains($"\"sent\",\"id\":\"{turns[5].Id}\"")));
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
