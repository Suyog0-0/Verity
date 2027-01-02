using System.Diagnostics;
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
/// The second evaluation: docs/v3/second-evaluation.md. One model, one prompt, new cases, each asked twice.
/// A draft, and not approved. Its cases, answers, separate scorer and plan stay outside the repository until somebody else has reviewed them: VERITY_SECOND_FOLDER says where. Without it, the tests play the ten files of the first evaluation.
/// </summary>
public sealed partial class PilotRun
{
    private const string SecondPlan = "second-evaluation-1.json", Draft = "DRAFT / NOT APPROVED FOR EXECUTION", SecondStatus = Draft;
    private const int SecondMost = 42, SecondNeurons = 5_500;
    private static readonly string[] SecondJudges = [.. Judges, "PilotRun.Second.cs", "../Verity.Api/Application/DataSummary.cs", "../Verity.Api/Application/SuggestionService.cs"];

    /// <param name="Questions">As the worker wrote them from an invented file.</param>
    private sealed record SecondCase(string Id, string Dataset, string Topic, JsonElement[] Questions, Dictionary<string, SecondTruth> Truth)
    {
        public DataSummary Summary => DataSummary.Of([.. Questions.Select((q, i) => new OpenQuestion(new Guid(i + 1, 0, 0, new byte[8]), q))], null)!;
    }
    /// <param name="Told">What can be known from what the model is told.</param>
    /// <param name="Yes">The columns whose real name says the field.</param>
    /// <param name="Maybe">Those that only a person can judge. Every other column is wrong.</param>
    private sealed record SecondTruth(string Told, string[] Yes, string[] Maybe)
    {
        public string Of(string column) => Yes.Contains(column) ? "right" : Maybe.Contains(column) ? "unsure" : "wrong";
    }

    private static SecondCase[] SecondCases(string folder) => JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "cases.json")))!["cases"].Deserialize<SecondCase[]>(JsonSerializerOptions.Web)!;
    private static Suite Second(string folder) => new(SecondPlan, SecondMost, 0, SecondNeurons, MostThinking, () => SecondTurns(folder), folder);

    /// <summary>What a person gets to see of this pick: used, check (with a warning beside it) or refused (an open question).</summary>
    private static string Shown(SuggestionView[] views, SummaryQuestion q) => views.Single(v => v.Field == q.Field) is { Kind: "answer" } view ? view.Check is null ? "used" : "check" : "refused";

    /// <summary>What the product itself would ask, with the prompt that passed. The second round goes through the files the other way.</summary>
    private static List<Turn> SecondTurns(string folder)
    {
        static IEnumerable<Turn> Of(SecondCase c, string round)
        {
            var all = Columns.For(c.Summary)!;
            if (all.Asked.Count == 0) yield break;
            var right = new JsonObject(all.Asked.Keys.Select(q => KeyValuePair.Create($"{q.Id} {q.Field}", (JsonNode?)new JsonObject { ["right"] = c.Truth[q.Field].Told })));
            Dictionary<string, string> Each(Func<SummaryQuestion, string> of) => all.Asked.Keys.ToDictionary(q => $"{c.Id}.{q.Field}", of);
            yield return new(c.Id, round, "cloudflare", AiPurpose.CleaningPlan, "cleaning-columns-3", AiInput.Of(all.Summary), WithNames(all.Input), all.Form, right, text =>
            {
                if (Columns.Read(text, all) is not { } picks) return Task.FromResult(new Judged(false, ["the reply didn't have the required structure"], Each(_ => "no_result"), Each(_ => "no_result")));
                var reply = Columns.Reply(all, picks);
                var problems = SuggestionCheck.Problems(reply, all.Summary);
                var views = SuggestionService.Items(reply, all.Summary).ToArray();
                return Task.FromResult(new Judged(true, [.. problems], Each(q => Mark(picks[q], c.Truth[q.Field].Told)),
                    Each(q => problems.Count > 0 ? "no_result" : picks[q] == Columns.Unclear ? "none" : $"{c.Truth[q.Field].Of(picks[q])}_{Shown(views, q)}")));
            }, MostOut: MostThinking, Think: true);
        }
        var cases = SecondCases(folder);
        return [.. cases.SelectMany(c => Of(c, "r1")), .. cases.Reverse().SelectMany(c => Of(c, "r2"))];
    }

    /// <summary>Why the real run may not begin. Null: it may.</summary>
    private static string? Refusal(string folder, string? approved)
    {
        var plan = Frozen(Second(folder));
        return (string?)plan["status"] != "FROZEN" ? "this plan is a draft"
            : Files.Sha256(Path.Combine(folder, SecondPlan)) != approved ? "this isn't the plan that was approved"
            : (string?)plan["cases"] != Files.Sha256(Path.Combine(folder, "cases.json")) ? "the cases have changed since the freeze"
            : !JsonNode.DeepEquals(HashesOf(SecondJudges), plan["judged_by"]) ? "the code that judges has changed since the freeze" : null;
    }
    private static JsonObject HashesOf(string[] files) => new(files.Select(f => KeyValuePair.Create(Path.GetFileName(f), (JsonNode?)Files.Sha256(Path.Combine(Files.Folder(), f)))));

    [Fact(Explicit = true)]
    public async Task Real_second_evaluation()
    {
        var folder = Environment.GetEnvironmentVariable("VERITY_SECOND_FOLDER")!;
        Assert.Null(Refusal(folder, Environment.GetEnvironmentVariable("VERITY_APPROVED_PLAN")));
        Assert.Equal("cloudflare", Environment.GetEnvironmentVariable("VERITY_COMPARISON"));
        await RealAsync(Second(folder));
    }

    /// <summary>Each request as the real adapter makes it, without a single answer in it: those are only in the cases, and the plan has their hash.</summary>
    private static async Task<string> SecondPlanAsync(string folder, string status)
    {
        var (turns, requests) = (SecondTurns(folder), new JsonArray());
        await using var at = await StandIn.StartAsync([.. Enumerable.Repeat(Wrapped("{}"), turns.Count)]);
        var model = AiRoutes.Candidates(new ConfigurationBuilder().Build(), TimeProvider.System, at.Cloudflare, at.Groq).Single(r => r.Purpose == AiPurpose.CleaningPlan).First;
        foreach (var t in turns)
        {
            Assert.True(t.Cleared.Cleared);
            await model.Provider.CompleteAsync(new(t.Text, t.Input, t.Form, Most(t), t.Turns, t.Think), Ct);
            var (body, whole) = (at.All.Last().Body, t.Text + t.Input + ChatProvider.Plain(t.Form).ToJsonString());
            requests.Add(new JsonObject { ["id"] = t.Id, ["model"] = model.Provider.Model, ["sha256"] = Hash(body), ["bytes"] = Encoding.UTF8.GetByteCount(body), ["neurons_most"] = Math.Round(model.Units(AiModel.Most(whole), Most(t)), 1) });
        }
        var asked = turns.Where(t => t.Arm == "r1").SelectMany(t => t.Right.AsObject()).Select(r => (string)r.Value!["right"]! != Columns.Unclear).ToList();
        var known = asked.Count(k => k);
        return new JsonObject
        {
            ["id"] = Path.GetFileNameWithoutExtension(SecondPlan), ["status"] = status,
            ["model"] = model.Provider.Model, ["prompt"] = "cleaning-columns-3", ["prompt_sha256"] = Hash(PromptText("cleaning-columns-3")),
            ["settings"] = "Temperature 0, reasoning on, at most 3,000 tokens for a reply, no stream, no correction, no second try, no second model, 5 seconds between two requests.",
            ["cases"] = Files.Sha256(Path.Combine(folder, "cases.json")), ["scorer"] = File.Exists(Path.Combine(folder, "score.py")) ? Files.Sha256(Path.Combine(folder, "score.py")) : null,
            ["count"] = new JsonObject { ["files"] = SecondCases(folder).Length, ["files_asked"] = turns.Count / 2, ["requests"] = turns.Count, ["questions"] = asked.Count, ["can_be_known"] = known, ["nobody_can_know"] = asked.Count - known },
            ["proposed_marks"] = new JsonObject
            {
                ["model"] = new JsonObject { ["each_round_right_at_least"] = (int)Math.Ceiling(known * 23 / 25.0), ["wrong_at_most"] = 0, ["guesses_at_most"] = 0, ["unusable_replies_at_most"] = 0 },
                ["checks"] = new JsonObject { ["wrong_or_unsure_without_warning_at_most"] = 0, ["right_refused_at_most_percent"] = 15 },
            },
            ["limits"] = new JsonObject { ["requests"] = SecondMost, ["neurons"] = SecondNeurons, ["tokens_out"] = MostThinking, ["dollars"] = 0 },
            ["neurons_most"] = Math.Round(requests.Sum(r => (double)r!["neurons_most"]!), 1),
            ["judged_by"] = HashesOf(SecondJudges), ["requests"] = requests,
        }.ToJsonString(new() { WriteIndented = true }) + "\n";
    }

    /// <summary>The private folder if there is one, else the files of the first evaluation in the same form. A copy, so that no rehearsal leaves a record where the real one belongs.</summary>
    private static async Task InSecondFolderAsync(Func<string, Task> test, string status = SecondStatus)
    {
        var folder = Directory.CreateTempSubdirectory("verity-second").FullName;
        try
        {
            if (Environment.GetEnvironmentVariable("VERITY_SECOND_FOLDER") is { Length: > 0 } from)
                foreach (var f in new[] { "cases.json", "score.py" }.Where(f => File.Exists(Path.Combine(from, f)))) File.Copy(Path.Combine(from, f), Path.Combine(folder, f));
            else await File.WriteAllTextAsync(Path.Combine(folder, "cases.json"), JsonSerializer.Serialize(new
            {
                cases = CandidateTests.File.Hard.Select(f => new SecondCase(f.Id, f.Dataset, f.About, [.. f.Summary.Questions.Select(q => q.Behind[0].Body)], f.Truth.ToDictionary(t => t.Key, t => new SecondTruth(t.Value, t.Value == Columns.Unclear ? [] : [t.Value], [])))),
            }, JsonSerializerOptions.Web), Ct);
            await File.WriteAllTextAsync(Path.Combine(folder, SecondPlan), await SecondPlanAsync(folder, status), Ct);
            await ForgetAsync();
            await test(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
            await ForgetAsync();
        }
    }

    private static List<JsonNode> Lines(string folder) => [.. File.ReadAllLines(Path.Combine(folder, "run", "comparison.jsonl")).Select(l => JsonNode.Parse(l)!)];
    private Task<string?> PlayAsync(string folder, StandIn at, Suite? suite = null, string provider = "cloudflare", IEnumerable<Turn>? only = null) =>
        CompareAsync(provider, at.Cloudflare, TestKey, Path.Combine(folder, "run"), TimeSpan.Zero, Path.Combine(folder, PilotReplies.Name), only, suite ?? Second(folder)); // without "only", the list is chosen as in a real run

    /// <summary>Counted from the record: "r1 model right", "r1 person wrong_check" and so on.</summary>
    private static SortedDictionary<string, int> SecondScore(IEnumerable<JsonNode> lines)
    {
        var score = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var l in lines.Where(l => (string?)l["what"] == "judged"))
            foreach (var (who, marks) in new[] { ("model", l["chosen"]!), ("person", l["product"]!) })
                foreach (var (_, mark) in marks.AsObject()) { var key = $"{((string)l["id"]!).Split('-')[1]} {who} {mark}"; score[key] = score.GetValueOrDefault(key) + 1; }
        return score;
    }

    /// <summary>What there is without a model: Verity's own rules, a looser rule, and how each column would be shown if a model named it. Written down before any request.</summary>
    [Fact]
    public async Task Without_a_model()
    {
        await InSecondFolderAsync(async folder =>
        {
            SortedDictionary<string, int> count = new(StringComparer.Ordinal);
            void Add(string what) => count[what] = count.GetValueOrDefault(what) + 1;
            List<string> each = [];
            var input = new JsonObject();
            foreach (var c in SecondCases(folder))
            {
                var all = Columns.For(c.Summary)!;
                if (all.Asked.Count > 0) input[c.Id] = JsonNode.Parse(WithNames(all.Input))!.AsArray().Single()!.DeepClone();
                foreach (var (q, v) in all.Settled) { Add($"rules, by values: {c.Truth[q.Field].Of(v)}"); if (c.Truth[q.Field].Of(v) != "right") each.Add($"{c.Id}.{q.Field} by values: {v}"); }
                foreach (var (q, v) in all.Named) { Add($"rules, by name: {c.Truth[q.Field].Of(v)}"); if (c.Truth[q.Field].Of(v) != "right") each.Add($"{c.Id}.{q.Field} by name: {v}"); }
                foreach (var _ in all.Left) Add("rules: left to the person");
                foreach (var (q, offered) in all.Asked)
                {
                    Add("loose rule: " + Mark(CandidateTests.Simple(all.Summary, q, offered), c.Truth[q.Field].Told));
                    foreach (var v in offered)
                    {
                        var picks = all.Asked.Keys.ToDictionary(k => k, k => k == q ? v : Columns.Unclear);
                        var end = $"{c.Truth[q.Field].Of(v)}_{Shown([.. SuggestionService.Items(Columns.Reply(all, picks), all.Summary)], q)}";
                        Add("if a model named it: " + end);
                        each.Add($"{c.Id}.{q.Field} {v} {end}");
                    }
                }
            }
            TestContext.Current.TestOutputHelper!.WriteLine(string.Join("\n", count.Select(x => $"{x.Key} {x.Value}")));
            if (Environment.GetEnvironmentVariable("VERITY_SECOND_FOLDER") is not { Length: > 0 } real || Environment.GetEnvironmentVariable("VERITY_DRAFT_SECOND") != "yes") return;
            await File.WriteAllLinesAsync(Path.Combine(real, "without-a-model.txt"), [.. count.Select(x => $"{x.Key} {x.Value}"), "", .. each], Ct);
            await File.WriteAllTextAsync(Path.Combine(real, "input.json"), input.ToJsonString(Contract.Json), Ct);
        });
    }

    /// <summary>The draft is the same each time it is made. In the private folder it is written down only on request.</summary>
    [Fact]
    public async Task The_second_plan_can_be_made_again()
    {
        await InSecondFolderAsync(async folder =>
        {
            var plan = await File.ReadAllTextAsync(Path.Combine(folder, SecondPlan), Ct);
            Assert.Equal(plan, await SecondPlanAsync(folder, SecondStatus));
            var now = JsonNode.Parse(plan)!;
            Assert.InRange((int)now["count"]!["requests"]!, 1, SecondMost);
            Assert.InRange((double)now["neurons_most"]!, 1, SecondNeurons);
            Assert.DoesNotContain("\"right\"", plan);
            if (Environment.GetEnvironmentVariable("VERITY_SECOND_FOLDER") is not { Length: > 0 } real) return;
            var path = Path.Combine(real, SecondPlan);
            if (Environment.GetEnvironmentVariable("VERITY_DRAFT_SECOND") == "yes") await File.WriteAllTextAsync(path, plan, Ct);
            Assert.Equal(await File.ReadAllTextAsync(path, Ct), plan);
        });
    }

    /// <summary>Right replies, replies that only say "unclear", and replies that take another choice each time. Each request leaves once, in order, to the one model. Both scorers count the same.</summary>
    [Theory]
    [InlineData("right")]
    [InlineData("unclear")]
    [InlineData("any")]
    public async Task The_second_evaluation_is_played_once(string how)
    {
        await InSecondFolderAsync(async folder =>
        {
            var (turns, n) = (SecondTurns(folder), 0);
            string Reply(Turn t) => how == "right" ? Perfect(t) : new JsonObject(t.Form["properties"]!.AsObject().Select(p => KeyValuePair.Create(p.Key, (JsonNode?)(how == "unclear" ? Columns.Unclear : (string)p.Value!["enum"]!.AsArray()[n++ % p.Value["enum"]!.AsArray().Count]!)))).ToJsonString();
            await using var at = await StandIn.StartAsync([.. turns.Select(t => Wrapped(Reply(t)))]);
            Assert.Null(await PlayAsync(folder, at));
            Assert.Equal("this evaluation was begun before, and it isn't gone on with", await PlayAsync(folder, at));
            Assert.Equal("this record belongs to another evaluation", await PlayAsync(folder, at, provider: "groq"));
            Assert.Equal("this record belongs to another evaluation", await PlayAsync(folder, at, Upcoming));
            Assert.Equal(turns.Count, at.All.Count);
            Assert.All(at.All, g => Assert.Equal(("POST", "/cloudflare/v1/@cf/google/gemma-4-26b-a4b-it", true, 3000), (g.Method, Uri.UnescapeDataString(g.Path), (bool)g.Json["chat_template_kwargs"]!["enable_thinking"]!, (int)g.Json["max_completion_tokens"]!)));
            var lines = Lines(folder);
            Assert.Equal($"{SecondPlan} cloudflare {Files.Sha256(Path.Combine(folder, SecondPlan))}", (string?)lines[0]["plan"]);
            Assert.Equal(turns.Select(t => t.Id), lines.Where(l => (string?)l["what"] == "sent").Select(l => (string)l["id"]!));
            Assert.Equal(at.All.Select(g => Hash(g.Body)), Frozen(Second(folder))["requests"]!.AsArray().Select(r => (string)r!["sha256"]!));
            if (!OperatingSystem.IsWindows()) Assert.Equal(turns.Count, Directory.GetFiles(Path.Combine(folder, PilotReplies.Name), "*.txt", SearchOption.AllDirectories).Length);
            Assert.DoesNotContain(TestKey, await File.ReadAllTextAsync(Path.Combine(folder, "run", "comparison.jsonl"), Ct) + api.Logs.Text);

            var score = SecondScore(lines);
            TestContext.Current.TestOutputHelper!.WriteLine($"{how}: {string.Join(", ", score.Select(s => $"{s.Key} {s.Value}"))}");
            if (how == "right") Assert.DoesNotContain(score.Keys, k => k.EndsWith("model wrong", StringComparison.Ordinal) || k.EndsWith("model guess", StringComparison.Ordinal) || k.EndsWith("model missed", StringComparison.Ordinal));
            if (how == "unclear") Assert.DoesNotContain(score.Keys, k => k.Contains("person") && !k.EndsWith("none", StringComparison.Ordinal));
            if (how == "any") Assert.Contains(score.Keys, k => k.EndsWith("model guess", StringComparison.Ordinal));
            Assert.DoesNotContain(score.Keys, k => k.EndsWith("no_result", StringComparison.Ordinal));
            if (!File.Exists(Path.Combine(folder, "score.py"))) return; // private too until the review is done
            using var other = Process.Start(new ProcessStartInfo("python3", ["-I", Path.Combine(folder, "score.py"), folder]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var said = await other.StandardOutput.ReadToEndAsync(Ct);
            Assert.Equal("", await other.StandardError.ReadToEndAsync(Ct));
            Assert.Equal(JsonSerializer.Serialize(score), JsonSerializer.Serialize(JsonSerializer.Deserialize<SortedDictionary<string, int>>(said)!.ToDictionary()));
        });
    }

    /// <summary>A reply in a wrong form is a result. An error of the provider, and a broken connection, end the run, and nothing is sent again.</summary>
    [Theory]
    [InlineData(500, "error 500")]
    [InlineData(429, "error 429")]
    [InlineData(0, "no reply")]
    public async Task The_second_evaluation_stops_at_the_first_error(int status, string why)
    {
        await InSecondFolderAsync(async folder =>
        {
            var turns = SecondTurns(folder);
            await using var at = await StandIn.StartAsync([Wrapped("{}"), Wrapped("not json"), status == 0 ? c => { c.Abort(); return Task.CompletedTask; } : StandIn.Status(status, "{}"), .. turns.Skip(3).Select(t => Wrapped(Perfect(t)))]);
            Assert.StartsWith($"{turns[2].Id}: {why}", await PlayAsync(folder, at));
            Assert.Equal(3, at.All.Count);
            Assert.NotNull(await PlayAsync(folder, at));
            Assert.Equal(3, at.All.Count);
            Assert.All(SecondScore(Lines(folder)).Keys, k => Assert.EndsWith("no_result", k));
            Assert.Equal(2, Lines(folder).Count(l => (string?)l["what"] == "judged"));
        });
    }

    /// <summary>Nothing leaves that is too much or that isn't in the plan.</summary>
    [Fact]
    public async Task The_second_evaluation_keeps_to_its_limits()
    {
        await InSecondFolderAsync(async folder =>
        {
            var turns = SecondTurns(folder);
            await using var at = await StandIn.StartAsync([.. turns.Select(t => Wrapped(Perfect(t)))]);
            async Task<(string? Why, int Sent)> Try(Suite suite, IEnumerable<Turn>? only = null)
            {
                var before = at.All.Count;
                if (Directory.Exists(Path.Combine(folder, "run"))) Directory.Delete(Path.Combine(folder, "run"), true);
                return (await PlayAsync(folder, at, suite, only: only), at.All.Count - before);
            }
            Assert.Equal(($"{turns[2].Id}: the limit of requests is reached", 2), await Try(Second(folder) with { MostCleaning = 2 }));
            Assert.Equal(($"{turns[0].Case}: its comparison doesn't fit into what is left of the limit", 0), await Try(Second(folder) with { MostNeurons = 100 }));
            Assert.Equal(($"{turns[0].Id}: this request isn't the frozen one", 0), await Try(Second(folder), [turns[0] with { Input = turns[0].Input + " " }]));
            Assert.Equal(($"{turns[0].Id}: this request isn't the frozen one", 0), await Try(Second(folder), [turns[0] with { Think = false }]));
        });
    }

    /// <summary>The real run begins only with the plan that was approved, unchanged, and never with a draft.</summary>
    [Fact]
    public async Task A_draft_or_another_plan_is_refused()
    {
        await InSecondFolderAsync(folder => { Assert.Equal("this plan is a draft", Refusal(folder, Files.Sha256(Path.Combine(folder, SecondPlan)))); return Task.CompletedTask; });
        await InSecondFolderAsync(async folder =>
        {
            var (plan, cases) = (Path.Combine(folder, SecondPlan), Path.Combine(folder, "cases.json"));
            var approved = Files.Sha256(plan);
            Assert.Null(Refusal(folder, approved));
            Assert.Equal("this isn't the plan that was approved", Refusal(folder, null));
            await File.AppendAllTextAsync(cases, " ", Ct);
            Assert.Equal("the cases have changed since the freeze", Refusal(folder, approved));
            await File.AppendAllTextAsync(plan, " ", Ct);
            Assert.Equal("this isn't the plan that was approved", Refusal(folder, approved));
        }, "FROZEN");
    }
}
