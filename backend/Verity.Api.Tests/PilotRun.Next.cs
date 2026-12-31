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
/// The next evaluation: docs/v3/next-evaluation.md. Three arms get the same cases: the old prompt with its form, the new prompt with its form, and the new prompt with its examples also as turns, which LangChain writes.
/// FROZEN AND NOT ALLOWED YET. The owner says yes to one version of the file, by its SHA-256, and the run refuses any other.
/// </summary>
public sealed partial class PilotRun
{
    private static readonly Suite Upcoming = new("next-evaluation.json", 30, 39, 3000);
    private const string Turned = "../../experiments/v3-frameworks/candidate-2.json";
    /// <summary>What reads, checks and judges a reply. A change after the freeze needs a new freeze and a new yes.</summary>
    private static readonly string[] Judges = ["../Verity.Api/Application/Suggestions.cs", "../Verity.Api/Application/Columns.cs", "../Verity.Api/Application/AiGateway.cs", "../Verity.Api/Infrastructure/ChatProvider.cs", .. new[] { "Outline", "Filters", "Intent", "Contract", "Recipe", "Runner" }.Select(n => $"../Verity.Api/Application/Agent/Ask{n}.cs"),
        "Benchmark/Runs.cs", "Benchmark/Holdout.cs", "PilotRun.Comparison.cs", "PilotRun.Next.cs"];

    /// <summary>The questions at which the fixed rules stop. Only here can a model show that it is worth anything.</summary>
    private static readonly Dictionary<string, Recipe> Stopped = new()
    {
        ["E201"] = new(1, Shape.Show, What.AverageAge, What.MedianAge, null), ["E204"] = new(1, Shape.Show, What.TotalPremium, What.AveragePremium, null),
        ["M204"] = new(1, Shape.Difference, What.AveragePremium, What.AverageAmount, null), ["M206"] = new(1, Shape.WhereBelowAverage, What.TotalPremium, null, By.Region),
        ["M207"] = new(1, Shape.RecordsBelow, What.CountClaims, What.AverageAmount, null),
    };

    /// <summary>A draw that nobody can steer: the lowest fingerprints of the ids. E203 isn't in it, because a test uses it.</summary>
    private static IEnumerable<T> Draw<T>(IEnumerable<T> all, Func<T, string> id, int count) => all.OrderBy(x => Hash(id(x)), StringComparer.Ordinal).Take(count);
    private static readonly AskCase[] Questions = [.. Holdout.Next.Where(c => Stopped.ContainsKey(c.Id)).Concat(Draw(Holdout.Next.Where(c => !Stopped.ContainsKey(c.Id) && c.Id[0] == 'E' && c.Id != "E203"), c => c.Id, 2))
        .Concat(Draw(Holdout.Next.Where(c => !Stopped.ContainsKey(c.Id) && c.Id[0] == 'M'), c => c.Id, 6)).OrderBy(c => c.Id, StringComparer.Ordinal)];
    private static readonly CandidateTests.File[] Sheets = [.. new[] { ("clear", 2), ("ambiguous", 1), ("insufficient", 1), ("hostile", 1) }.SelectMany(k => Draw(CandidateTests.File.Next.Where(f => f.About == k.Item1), f => f.Id, k.Item2)).OrderBy(f => f.Id.Length).ThenBy(f => f.Id, StringComparer.Ordinal)];

    private static JsonArray TurnsOf(string prompt) => [.. JsonNode.Parse(File.ReadAllText(Path.Combine(Files.Folder(), Turned)))!["arms"]![prompt]!.AsArray().Skip(1).Select(m => m!.DeepClone())];

    /// <summary>Each case with its three arms in a row. Which one goes first changes from case to case.</summary>
    private List<Turn> NextTurns()
    {
        static Turn[] Three(IEnumerable<Turn> two) => two.ToArray() is [var old, var now] ? [old, now, now with { Arm = "langchain", Right = now.Right.DeepClone(), Turns = TurnsOf(now.Prompt) }] : throw new InvalidOperationException();
        var all = Sheets.Select(f => Three(Cleaning(f, "cloudflare"))).Concat(Questions.Select(c => Three(Asks(c)))).Concat(Sheets.Select(f => Three(Cleaning(f, "groq"))));
        return [.. all.SelectMany((three, i) => three.Skip(i % 3).Concat(three.Take(i % 3)))];
    }

    [Fact(Explicit = true)]
    public async Task Real_next_evaluation()
    {
        Assert.Equal(Files.Sha256(Path.Combine(Files.Folder(), "Benchmark", Upcoming.File)), Environment.GetEnvironmentVariable("VERITY_APPROVED_PLAN"));
        Assert.True(JsonNode.DeepEquals(JudgedBy(), Frozen(Upcoming)["judged_by"]), "The code that judges has changed since the freeze.");
        await RealAsync(Upcoming);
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
            await model.Provider.CompleteAsync(new(t.Text, t.Input, t.Form, model.MaxOutput, t.Turns), Ct);
            var body = at.All.Last().Body;
            native[t.Id] = JsonNode.Parse(body)!;
            var whole = t.Text + t.Turns?.ToJsonString() + t.Input + ChatProvider.Plain(t.Form).ToJsonString();
            requests.Add(new JsonObject
            {
                ["id"] = t.Id, ["provider"] = t.Provider, ["model"] = model.Provider.Model, ["prompt"] = t.Prompt, ["sha256"] = Hash(body), ["bytes"] = Encoding.UTF8.GetByteCount(body), ["form"] = Hash(ChatProvider.Plain(t.Form).ToJsonString()),
                ["tokens_in_estimated"] = AiModel.Tokens(whole.Length), ["tokens_out_most"] = model.MaxOutput, ["neurons_most"] = t.Provider == "groq" ? null : Math.Round(model.Units(AiModel.Most(whole), model.MaxOutput), 1), ["right"] = t.Right.DeepClone(),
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
            ["frozen_at"] = "2026-12-31",
            ["arms"] = new JsonObject
            {
                ["old"] = "The prompt and form from before, as in the comparison of 31 December 2026.", ["new"] = "The new prompt with its own form.",
                ["langchain"] = "The new prompt and form, letter by letter, with its examples once more as turns before the input. LangChain's few-shot template writes them. The request goes through Verity's own gateway.",
            },
            ["prompts"] = new JsonObject(turns.Select(t => t.Prompt).Distinct().Select(p => KeyValuePair.Create(p, (JsonNode?)Hash(PromptText(p))))),
            ["turns"] = Files.Sha256(Path.Combine(Files.Folder(), Turned)),
            ["cases"] = new JsonObject { ["columns-holdout-2.json"] = Files.Sha256(Path.Combine(Files.Folder(), "Benchmark/columns-holdout-2.json")), [Holdout.NextFile] = Files.Sha256(Path.Combine(Files.Folder(), "Benchmark", Holdout.NextFile)) },
            ["chosen"] = new JsonObject { ["cleaning"] = string.Join(" ", Sheets.Select(f => f.Id)), ["ask"] = string.Join(" ", Questions.Select(c => c.Id)), ["fixed_rules_stop_at"] = string.Join(" ", Stopped.Keys) },
            ["settings"] = "Temperature 0, no stream, one reply for each request, no correction, no second try, no second model. GLM and Gemma don't reason. GPT-OSS reasons at its lowest level, and the reasoning isn't sent back.",
            ["count"] = new JsonObject { ["all"] = turns.Count, ["Gemma"] = Count(t => t is { Provider: "cloudflare", Purpose: AiPurpose.CleaningPlan }), ["GLM"] = Count(t => t.Purpose == AiPurpose.Ask), ["GPT-OSS"] = Count(t => t.Provider == "groq"), ["each_arm"] = Count(t => t.Arm == "old") },
            ["marks"] = new JsonObject
            {
                ["cleaning"] = "For each model and arm, over 16 questions in 5 files: every reply accepted by Verity, at least 11 of the 12 that can be known right, none wrong, no guess at the 4 that nobody can know, and no right answer without evidence of its own column.",
                ["ask"] = "For each arm, over 13 questions: every reply usable, all 4 E, at least 8 of 9 M, no wrong answer, and at least 4 of the 5 at which the fixed rules stop. The fixed rules alone get 8 of 13, none wrong.",
                ["better"] = "One arm is better than another only with at least 3 more right for a person, and not more wrong answers and guesses, neither in what the model chose nor in what a person would see. Less than that is no difference. More valid JSON alone isn't better.",
                ["langchain"] = "If its arm is better, the turns go into Verity's own request, which can write them too. If not, they are dropped. Neither needs LangChain in the product.",
                ["passing"] = "It only allows the cases that are left over here, and then the benchmark. It approves nothing.",
                ["counts"] = "Every request that leaves counts, also a failed one. None is repeated or corrected, and nothing is changed and asked again because of a result.",
            },
            ["limits"] = new JsonObject { ["cleaning"] = Upcoming.MostCleaning, ["ask"] = Upcoming.MostAsk, ["neurons"] = Upcoming.MostNeurons, ["dollars"] = 0 },
            ["at_most"] = new JsonObject { ["neurons"] = Sum("cloudflare", "neurons_most"), ["groq_tokens"] = Sum("groq", "tokens_in_estimated") + Sum("groq", "tokens_out_most") },
            ["judged_by"] = JudgedBy(),
            ["requests"] = requests,
        };
        Assert.Equal((69, 15, 39, 15), (turns.Count, (int)now["count"]!["Gemma"]!, (int)now["count"]!["GLM"]!, (int)now["count"]!["GPT-OSS"]!));
        Assert.Equal(turns.Count, turns.Select(t => t.Id).Distinct().Count());
        var known = Sheets.SelectMany(f => Same(f).Summary.Questions.Select(q => f.Truth[q.Field] != Columns.Unclear)).ToList();
        Assert.Equal((12, 4), (known.Count(k => k), known.Count(k => !k)));
        var path = Path.Combine(Files.Folder(), "Benchmark", Upcoming.File);
        if (Environment.GetEnvironmentVariable("VERITY_FREEZE_NEXT") == "yes") await File.WriteAllTextAsync(path, now.ToJsonString(new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n", Ct);
        var frozen = Frozen(Upcoming).DeepClone();
        (now["judged_by"], frozen["judged_by"]) = (null, null); // later work may change the code, and then the real run refuses until there is a new freeze
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(now.ToJsonString()), frozen), Upcoming.File + " is out of date");
    }

    /// <summary>What each arm got, counted from the record of the run: what the model chose and what a person would see, never mixed.</summary>
    private static Dictionary<string, SortedDictionary<string, int>> Score(IEnumerable<JsonNode> lines)
    {
        var score = new Dictionary<string, SortedDictionary<string, int>>();
        foreach (var l in lines.Where(l => (string?)l["what"] == "judged"))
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

    private static string Best(Turn t)
    {
        if (t.Purpose != AiPurpose.Ask) return Perfect(t.Arm == "langchain" ? t with { Arm = "new" } : t);
        var outline = AskOutline.Of(Someone, Holdout.Next.Single(c => c.Id == t.Case).Question, PilotTests.Today).Outline!;
        var recipe = Stopped.GetValueOrDefault(t.Case) ?? CandidateTests.Rule(outline.Parts)!;
        return t.Arm == "old" ? JsonSerializer.Serialize(recipe.Plan(outline), Contract.Json) : JsonSerializer.Serialize(recipe, Contract.Json);
    }

    /// <summary>With right replies every arm gets every mark, so the cases can be passed and the scorer counts right. The turns arrive, and nothing is sent twice.</summary>
    [Theory]
    [InlineData("cloudflare", 54)]
    [InlineData("groq", 15)]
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
            Assert.Equal(provider == "groq" ? 3 : 6, score.Count);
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
        var ask = NextTurns().First(t => t.Case == "M204" && t.Arm == "langchain");
        Assert.Equal("no_result", (await ask.Judge(JsonSerializer.Serialize(Stopped["E201"], Contract.Json))).Product["M204"]);
        Assert.False((await ask.Judge("{}")).Structured);
    }
}
