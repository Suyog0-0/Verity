using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;
using Verity.Api.Tests.Benchmark;

namespace Verity.Api.Tests;

/// <summary>
/// Old prompts against new ones: docs/v3/prompt-comparison.md. Both get the same questions with the same facts, model, settings and limits, once each, and one after the other. The same checks and the same right answers judge both.
/// What differs is the prompt AND the form that belongs to it, so a difference is one of both together, never of the wording alone.
/// Everything is frozen in prompt-comparison.json before the first request, and a request that isn't in it can't leave.
/// </summary>
public sealed partial class PilotRun
{
    private static readonly Guid Someone = new("11111111-1111-4111-8111-111111111111"); // no request names a person
    /// <param name="File">Every request with its fingerprint, frozen before the first one.</param>
    /// <param name="MostOut">The longest reply, for a suite whose cases are played and counted only with all their arms.</param>
    /// <param name="List">The requests of a suite that isn't one of the first two. It belongs to the suite, so a run can't take the list of another one.</param>
    /// <param name="Folder">Where its plan is, if it isn't in the repository. Such a run is begun once and never gone on with.</param>
    private sealed record Suite(string File, int MostCleaning, int MostAsk, int MostNeurons, int? MostOut = null, Func<List<Turn>>? List = null, string? Folder = null);
    /// <summary>The owner's limits of 31 December 2026: 24 requests for cleaning, 40 for Ask, 3,000 neurons. It was played on that day.</summary>
    private static readonly Suite Compared = new("prompt-comparison.json", 24, 40, 3000);

    /// <param name="Judge">What came of a reply. The keys are the questions, and the case itself for Ask.</param>
    private sealed record Turn(string Case, string Arm, string Provider, AiPurpose Purpose, string Prompt, AiInput Cleared, string Input, JsonNode Form, JsonNode Right, Func<string, Task<Judged>> Judge, JsonArray? Turns = null, int? MostOut = null, bool Think = false)
    {
        public string Id => $"{Case}-{Arm}-{Provider}";
        public string Text => PromptText(Prompt);
    }
    /// <param name="Chosen">What the model chose, whether or not Verity would use it.</param>
    /// <param name="Product">What a person would get to see after Verity's checks.</param>
    private sealed record Judged(bool Structured, string[] Problems, Dictionary<string, string> Chosen, Dictionary<string, string> Product, int? ForeignEvidence = null, string? Said = null);

    private static string PromptText(string id) => File.ReadAllText(new[] { "Benchmark", "Benchmark/retired", "../Verity.Api/Prompts" }.Select(f => Path.Combine(Files.Folder(), f, id + ".md")).First(File.Exists));

    /// <summary>The questions that Verity's own measurements don't settle, for both prompts alike: without the settled columns, and also those that Verity would leave to the person by itself.</summary>
    private static (DataSummary Summary, Columns.Round Round) Same(CandidateTests.File f)
    {
        var all = Columns.Of(f.Summary);
        var left = all.Asked.Concat(all.Left.Where(l => l.Value.Length > 0)).OrderBy(a => a.Key.Behind[0].Id).ToList();
        var summary = DataSummary.Of([.. left.Select(a =>
        {
            var q = JsonSerializer.SerializeToNode(a.Key.Behind[0].Body)!;
            q["choices"] = new JsonArray([.. q["choices"]!.AsArray().Where(c => a.Value.Contains((string)c!["value"]!)).Select(c => c!.DeepClone())]);
            return new OpenQuestion(a.Key.Behind[0].Id, JsonSerializer.SerializeToElement(q));
        })], null)!;
        return (summary, new(summary, summary.Questions.ToDictionary(q => q, q => left.Single(a => a.Key.Field == q.Field).Value), [], []));
    }

    /// <summary>right, right_open, missed (it could be known), guess (nobody can know it), wrong.</summary>
    private static string Mark(string? choice, string truth) => (choice ?? Columns.Unclear) is var c && c == truth ? truth == Columns.Unclear ? "right_open" : "right" : c == Columns.Unclear ? "missed" : truth == Columns.Unclear ? "guess" : "wrong";

    private static IEnumerable<Turn> Cleaning(CandidateTests.File f, string provider)
    {
        var (summary, round) = Same(f);
        var truth = summary.Questions.ToDictionary(q => q.Id, q => f.Truth[q.Field]);
        Dictionary<string, string> Marks(Func<SummaryQuestion, string?> pick) => summary.Questions.ToDictionary(q => $"{f.Id}.{q.Field}", q => Mark(pick(q), truth[q.Id]));
        Dictionary<string, string> Nothing() => summary.Questions.ToDictionary(q => $"{f.Id}.{q.Field}", _ => "no_result");
        string[] About(string fact) => summary.Facts.FirstOrDefault(x => x.Id == fact)?.About ?? [];
        static string? One(SuggestionReply reply, string question) => reply.Answers.Where(a => a.Question == question).ToList() is [{ Choices: [var c] }] ? c : null;
        var right = new JsonObject(summary.Questions.Select(q => KeyValuePair.Create($"{q.Id} {q.Field}", (JsonNode?)new JsonObject
        {
            ["right"] = truth[q.Id],
            ["evidence"] = new JsonArray([.. summary.Facts.Where(x => x.About.Contains($"{f.Dataset}.{truth[q.Id]}")).Select(x => (JsonNode)x.Id)]),
        })));
        var input = AiInput.Of(summary);
        yield return new(f.Id, "old", provider, AiPurpose.CleaningPlan, "cleaning-suggestions-4", input, input.Text, Contract.Schema<SuggestionReply>(), right, text =>
        {
            var check = CleaningRun.Check(text, summary, []);
            if (Contract.Parse<SuggestionReply>(text) is not { } reply) return Task.FromResult(new Judged(false, [.. check.Problems], Nothing(), Nothing()));
            var foreign = reply.Answers.Sum(a => a.Evidence.Count(e => a.Choices is not [var c] || !About(e).Contains($"{f.Dataset}.{c}")));
            return Task.FromResult(new Judged(true, [.. check.Problems], Chosen(), check.Problems.Count > 0 ? Nothing() : Marks(q => One(reply, q.Id)), foreign));
            // A right column without a fact of its own is a guess that happened to fit
            Dictionary<string, string> Chosen() => summary.Questions.ToDictionary(q => $"{f.Id}.{q.Field}", q => Mark(One(reply, q.Id), truth[q.Id]) is var mark && mark == "right"
                && !reply.Answers.Any(a => a.Question == q.Id && a.Evidence.Any(e => About(e).Contains($"{f.Dataset}.{truth[q.Id]}"))) ? "right_unsupported" : mark);
        });
        yield return new(f.Id, "new", provider, AiPurpose.CleaningPlan, "cleaning-columns-2", input, round.Input, round.Form, right.DeepClone(), text =>
        {
            if (Columns.Read(text, round) is not { } picks) return Task.FromResult(new Judged(false, ["the reply didn't have the required structure"], Nothing(), Nothing()));
            var reply = Columns.Reply(round, picks);
            var problems = SuggestionCheck.Problems(reply, summary);
            return Task.FromResult(new Judged(true, [.. problems], Marks(q => picks[q]), problems.Count > 0 ? Nothing() : Marks(q => One(reply, q.Id)), 0));
        });
    }

    private IEnumerable<Turn> Asks(AskCase c)
    {
        var outline = AskOutline.Of(Someone, c.Question, PilotTests.Today).Outline!;
        async Task<Judged> JudgeAsync(bool structured, IReadOnlyList<string> problems, Step? step)
        {
            Dictionary<string, string> Only(string s) => new() { [c.Id] = s };
            if (step is null || problems.Count > 0) return new(structured, [.. problems], Only("no_result"), Only("no_result"));
            var user = await Holdout.Loaded.Value;
            var end = await AskRun.EndAsync(AskOutline.Of(user, c.Question, PilotTests.Today).Outline!, step, new(new(), Tools.From(api.Services.GetRequiredService<AskDb>(), user)), Ct);
            var (chosen, strays) = (DataSummary.Named(AskRun.Judge(end, c)), Contract.Strays(step, outline));
            return new(true, [.. strays], Only(chosen), Only(strays.Count > 0 ? "no_result" : chosen), Said: JsonSerializer.Serialize(step, Contract.Json));
        }
        var right = JsonSerializer.SerializeToNode(new { numbers = c.Numbers.Select(n => $"{n.Label} {n.Value}".Trim()), verdict = c.Verdict.ToString(), names = c.Names })!;
        var input = AiInput.Of(outline, 1); // one reply, and nobody corrects it
        yield return new(c.Id, "old", "cloudflare", AiPurpose.Ask, "ask-agent-3", input, input.Text, Contract.Schema<Step>(), right, text =>
        {
            var check = Contract.Check(text, outline);
            return JudgeAsync(check.Structured, check.Problems, check.Value);
        });
        // The same parts. Only the count of replies isn't there, because this prompt knows no second one
        var shorter = JsonNode.Parse(input.Text)!.AsObject();
        shorter.Remove("replies_left");
        yield return new(c.Id, "new", "cloudflare", AiPurpose.Ask, "ask-recipe-2", input, shorter.ToJsonString(), Contract.Schema<Recipe>(), right.DeepClone(), text =>
        {
            if (Contract.Parse<Recipe>(text) is not { } recipe) return JudgeAsync(false, ["the reply didn't have the required structure"], null);
            if (recipe.Plan(outline) is not { } step) return JudgeAsync(true, ["the parts of the recipe don't belong together"], null);
            var check = Contract.Check(JsonSerializer.Serialize(step, Contract.Json), outline);
            return JudgeAsync(check.Structured, check.Problems, check.Value);
        });
    }

    /// <summary>Every request in its order. The arm that goes first changes from case to case.</summary>
    private List<Turn> Turns()
    {
        var pairs = CandidateTests.File.All.Select(f => Cleaning(f, "cloudflare")).Concat(Holdout.Asked.Select(Asks)).Concat(CandidateTests.File.All.Select(f => Cleaning(f, "groq")));
        return [.. pairs.SelectMany((pair, i) => i % 2 == 0 ? pair : pair.Reverse())];
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Plan(Suite suite) => Path.Combine(suite.Folder ?? Path.Combine(Files.Folder(), "Benchmark"), suite.File);
    private static JsonNode Frozen(Suite suite) => JsonNode.Parse(File.ReadAllText(Plan(suite)))!;

    /// <summary>Plays the turns of one provider. A folder that was used before goes on where it stopped: what was sent once is never sent again, whatever came of it.</summary>
    /// <returns>Why it stopped, or null if every turn was played.</returns>
    private async Task<string?> CompareAsync(string provider, Uri address, string key, string folder, TimeSpan between, string? replies, IEnumerable<Turn>? only = null, Suite? suite = null)
    {
        suite ??= Compared;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "comparison.jsonl");
        var before = File.Exists(path) ? File.ReadAllLines(path).Select(l => JsonNode.Parse(l)!).ToList() : [];
        // A record belongs to one evaluation, one provider and one version of the plan. On 2 January 2027 two models shared one, and its 40 requests left none for the second
        var mine = $"{suite.File} {provider} {Files.Sha256(Plan(suite))}";
        if (before.Count > 0 && (string?)before[0]["plan"] != mine) return "this record belongs to another evaluation";
        if (suite.Folder is not null && before.Count > 0) return "this evaluation was begun before, and it isn't gone on with";
        var sent = before.Where(l => (string?)l["what"] == "sent").Select(l => (string)l["id"]!).ToHashSet();
        await using var record = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        void Write(object line) => record.WriteLine(JsonSerializer.Serialize(line, JsonSerializerOptions.Web));

        if (before.Count == 0) Write(new { plan = mine, at = DateTimeOffset.UtcNow });

        var groq = provider == "groq";
        var account = address.Segments.Select(p => p.Trim('/')).Where(p => Account().IsMatch(p));
        var kept = replies is null || OperatingSystem.IsWindows() ? null : new PilotReplies(replies, (suite.Folder is null ? "comparison-" : "second-evaluation-") + provider, [key, .. account]);
        var gate = new Gate(suite, address, groq, sent, before.Where(l => (string?)l["what"] == "reply").Sum(l => (double?)l["neurons"] ?? 0), Write, kept);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI_CLEANING_ENABLED"] = "true", ["AI_ASK_ENABLED"] = "true",
            ["AI_CLOUDFLARE_POOL"] = "pilot", ["AI_CLOUDFLARE_NEURONS_PER_DAY"] = suite.MostNeurons.ToString(CultureInfo.InvariantCulture), ["AI_CLOUDFLARE_REQUESTS_PER_MINUTE"] = "60",
            ["AI_GROQ_POOL"] = "pilot", ["AI_GROQ_TOKENS_PER_DAY"] = "200000", ["AI_GROQ_REQUESTS_PER_MINUTE"] = "60", ["AI_GROQ_REQUESTS_PER_DAY"] = suite.MostCleaning.ToString(CultureInfo.InvariantCulture), ["AI_GROQ_TOKENS_PER_MINUTE"] = "200000", // the wait between two requests keeps to the real minute
        }).Build();
        Uri closed = new("http://127.0.0.1:1/");
        var routes = AiRoutes.Candidates(config, TimeProvider.System, groq ? closed : address, groq ? address : closed, gate, groq ? null : key, groq ? key : null);
        var (turns, judged) = ((only ?? (suite.List?.Invoke() ?? Turns()).Where(t => t.Provider == provider)).ToList(), before.Where(l => (string?)l["what"] == "judged").Select(l => (string)l["id"]!).ToHashSet());
        foreach (var turn in turns)
        {
            if (sent.Contains(turn.Id)) continue;
            if (suite.MostOut is not null)
            {
                // All arms of a case, or none: half a comparison says nothing
                var group = turns.Where(t => t.Case == turn.Case).ToList();
                if (group.Any(t => sent.Contains(t.Id) && !judged.Contains(t.Id))) continue;
                var most = Frozen(suite)["requests"]!.AsArray().Where(r => group.Any(t => t.Id == (string)r!["id"]! && !sent.Contains(t.Id))).Sum(r => (double?)r!["neurons_most"] ?? 0);
                if (gate.Neurons + most > suite.MostNeurons) { gate.Stop = $"{turn.Case}: its comparison doesn't fit into what is left of the limit"; break; }
            }
            var both = routes.Single(r => r.Purpose == turn.Purpose);
            var route = new AiRoute(turn.Purpose, groq ? both.Second! : both.First); // no second model
            var gateway = new AiGateway(config, api.Services.GetRequiredService<TenantDb>(), api.Services.GetRequiredService<ILogger<AiGateway>>(), [route])
                { Timeout = TimeSpan.FromSeconds(120), Trial = new(turn.Prompt, turn.Text, turn.Input, turn.Form, turn.Turns, turn.MostOut ?? suite.MostOut, turn.Think) }.SayingYes([route]);
            var (user, batch) = turn.Purpose == AiPurpose.Ask ? (await Holdout.Loaded.Value, (Guid?)null) : await SuggestionTests.Wait(CleaningCase.All()[0].Round) is var w ? (w.User, w.Batch) : default;
            await gate.ReadyAsync(turn, between);
            var cleared = turn.Purpose == AiPurpose.Ask ? AiInput.Of(AskOutline.Of(user, Holdout.Asked.Concat(Holdout.Next).Single(c => c.Id == turn.Case).Question, PilotTests.Today).Outline!, 1) : turn.Cleared; // the gateway wants the question of this very person
            var result = await gateway.AskAsync<JsonObject>(user, new(turn.Purpose, batch, Guid.NewGuid(), cleared), Ct);
            if (gate.Text is { } text)
            {
                var v = await turn.Judge(text);
                judged.Add(turn.Id);
                Write(new { what = "judged", id = turn.Id, v.Structured, v.Problems, v.Chosen, v.Product, v.ForeignEvidence, v.Said });
            }
            else gate.Stop ??= $"{turn.Id}: no text ({result.Failure}, {result.Fault})";
            if (gate.Stop is not null) break;
        }
        Write(new { what = "end", stop = gate.Stop, requests = gate.Sent, neurons = gate.Neurons });
        return gate.Stop;
    }

    /// <summary>Between the adapter and the network. Lets out only a request that is frozen in the plan and hasn't left before, counts it before it leaves, and lets nothing out after a reason to stop.</summary>
    private sealed class Gate(Suite suite, Uri address, bool groq, HashSet<string> sent, double neurons, Action<object> write, PilotReplies? kept) : DelegatingHandler(ChatProvider.Direct())
    {
        private readonly Stopwatch _since = new();
        private Turn _turn = null!;
        public string? Stop { get; set; }
        public string? Text { get; private set; }
        public int Sent { get; private set; }
        public double Neurons { get; private set; } = neurons;

        public async Task ReadyAsync(Turn turn, TimeSpan between)
        {
            (_turn, Text) = (turn, null);
            if (_since.IsRunning && between - _since.Elapsed is { Ticks: > 0 } left) await Task.Delay(left, Ct);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            var plan = Frozen(suite)["requests"]!.AsArray().SingleOrDefault(r => (string)r!["id"]! == _turn.Id);
            var ask = _turn.Purpose == AiPurpose.Ask;
            if (plan is null || (string)plan["sha256"]! != Hash(body) || request.Method != HttpMethod.Post || request.RequestUri != new Uri(address, groq ? "chat/completions" : (string)plan["model"]!)) Stop ??= $"{_turn.Id}: this request isn't the frozen one";
            else if (sent.Count(s => ask == (s[0] is 'E' or 'M')) >= (ask ? suite.MostAsk : suite.MostCleaning)) Stop ??= $"{_turn.Id}: the limit of requests is reached";
            else if (suite.MostOut is null && Neurons > suite.MostNeurons - 200) Stop ??= $"{_turn.Id}: the limit of neurons is near"; // no request can cost 200
            else if (!sent.Add(_turn.Id)) Stop ??= $"{_turn.Id}: it was sent before";
            if (Stop is not null) throw new InvalidOperationException("The comparison has stopped."); // nothing left

            Sent++;
            var at = DateTimeOffset.UtcNow;
            write(new { what = "sent", id = _turn.Id, number = sent.Count, bytes = Encoding.UTF8.GetByteCount(body), at });
            _since.Restart();
            try
            {
                var response = await base.SendAsync(request, ct);
                await response.Content.LoadIntoBufferAsync(ChatProvider.MaxReplyBytes, ct);
                var (bytes, seconds, status) = (await response.Content.ReadAsByteArrayAsync(ct), _since.Elapsed.TotalSeconds, (int)response.StatusCode);
                if (!OperatingSystem.IsWindows() && kept?.Keep(sent.Count, _turn.Id, false, Guard.WithoutReasoning(bytes)) == false) Stop ??= $"{_turn.Id}: the reply held the key or the account, so it wasn't kept";
                Look(status, bytes, seconds, at, groq ? response.Headers.Where(h => h.Key.StartsWith("x-ratelimit", StringComparison.OrdinalIgnoreCase)).ToDictionary(h => h.Key, h => string.Join(",", h.Value)) : null);
                return response;
            }
            catch (Exception e)
            {
                Stop ??= $"{_turn.Id}: no reply ({(ct.IsCancellationRequested ? "too slow" : e.GetType().Name)})";
                write(new { what = "failed", id = _turn.Id, seconds = Math.Round(_since.Elapsed.TotalSeconds, 2), kind = e.GetType().Name });
                throw;
            }
            finally { _since.Restart(); }
        }

        private void Look(int status, byte[] bytes, double seconds, DateTimeOffset at, Dictionary<string, string>? limits)
        {
            JsonNode? whole = null;
            try { whole = JsonNode.Parse(bytes); } catch (JsonException) { }
            string? end = null;
            int? tokensIn = null, tokensOut = null, thought = null;
            try
            {
                var reply = whole?["result"] ?? whole;
                (Text, end) = (status == 200 ? reply?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "" : null, reply?["choices"]?[0]?["finish_reason"]?.GetValue<string>());
                (tokensIn, tokensOut, thought) = (reply?["usage"]?["prompt_tokens"]?.GetValue<int>(), reply?["usage"]?["completion_tokens"]?.GetValue<int>(), reply?["usage"]?["completion_tokens_details"]?["reasoning_tokens"]?.GetValue<int>());
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException) { } // another shape
            var (perIn, perOut) = _turn.Purpose == AiPurpose.Ask ? (5_500e-6, 36_400e-6) : (9_091e-6, 27_273e-6); // as in AiRoutes
            var cost = groq || tokensIn is null || tokensOut is null ? (double?)null : Math.Round(tokensIn.Value * perIn + tokensOut.Value * perOut, 2);
            Neurons += cost ?? 0;
            write(new { what = "reply", id = _turn.Id, status, seconds = Math.Round(seconds, 2), end, tokensIn, tokensOut, reasoningTokens = thought, neurons = cost, limits });
            if (!OperatingSystem.IsWindows()) kept?.Explain(new(sent.Count, _turn.Id, _turn.Purpose.ToString(), _turn.Prompt, false, at, Math.Round(seconds, 2), status, end, tokensIn, tokensOut, cost, Text is not null, Text is not null, [], [], null), Text, null);
            if (status != 200) Stop ??= $"{_turn.Id}: error {status}";
            else if (tokensIn is null or 0 || tokensOut is null) Stop ??= $"{_turn.Id}: the reply has no size";
        }
    }

    /// <summary>The real one. The owner's yes of 31 December 2026 covers each turn once.</summary>
    [Fact(Explicit = true)]
    public Task Real_comparison() => RealAsync(Compared);

    private async Task RealAsync(Suite suite)
    {
        static string Setting(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : throw new InvalidOperationException(name + " is missing.");
        Assert.Null(Environment.GetEnvironmentVariable("CI"));
        var (provider, folder) = (Setting("VERITY_COMPARISON"), suite.Folder is { } own ? Path.Combine(own, "run") : Setting("VERITY_PILOT_FOLDER")); // always the same place, so it can't begin twice
        string? stop;
        if (provider == "groq") stop = await CompareAsync("groq", new("https://api.groq.com/openai/v1/"), await KeyAsync(GroqKeychain, GroqKey()), folder, TimeSpan.FromSeconds(65), PilotReplies.Home, null, suite);
        else
        {
            var account = Setting("AI_CLOUDFLARE_ACCOUNT");
            Assert.Matches(Account(), account);
            stop = await CompareAsync("cloudflare", new($"https://api.cloudflare.com/client/v4/accounts/{account}/ai/run/"), await KeyAsync(Keychain, Key()), folder, TimeSpan.FromSeconds(5), PilotReplies.Home, null, suite);
        }
        TestContext.Current.TestOutputHelper!.WriteLine(stop is null ? "Every turn was played." : "Stopped: " + stop);
    }

    // ---------- Against the stand-in ----------
    /// <summary>Every request as the real adapter makes it. A changed prompt, case, form, setting, right answer or mark changes the file, so nothing can change after a result in silence.</summary>
    [Fact]
    public async Task The_comparison_is_frozen()
    {
        var turns = Turns();
        await using var at = await StandIn.StartAsync([.. Enumerable.Repeat(Wrapped("{}"), turns.Count)], [.. Enumerable.Repeat(StandIn.Says("{}"), turns.Count)]);
        var routes = AiRoutes.Candidates(new ConfigurationBuilder().Build(), TimeProvider.System, at.Cloudflare, at.Groq).ToDictionary(r => r.Purpose);
        var requests = new JsonArray();
        foreach (var t in turns)
        {
            Assert.True(t.Cleared.Cleared);
            var model = t.Provider == "groq" ? routes[t.Purpose].Second! : routes[t.Purpose].First;
            await model.Provider.CompleteAsync(new(t.Text, t.Input, t.Form, model.MaxOutput), Ct);
            var body = at.All.Last().Body;
            var whole = t.Text + t.Input + ChatProvider.Plain(t.Form).ToJsonString();
            requests.Add(new JsonObject
            {
                ["id"] = t.Id, ["model"] = model.Provider.Model, ["prompt"] = t.Prompt, ["sha256"] = Hash(body), ["bytes"] = Encoding.UTF8.GetByteCount(body),
                ["tokens_in_estimated"] = AiModel.Tokens(whole.Length), ["tokens_out_most"] = model.MaxOutput, ["right"] = t.Right.DeepClone(),
            });
        }
        var now = new JsonObject
        {
            ["frozen_at"] = "2026-12-31",
            ["compares"] = "A prompt together with the form of its reply. The questions, facts, model, settings, limits, checks and right answers are the same for both. So this isn't a comparison of the wording alone.",
            ["prompts"] = new JsonObject(turns.Select(t => t.Prompt).Distinct().Select(p => KeyValuePair.Create(p, (JsonNode?)Hash(PromptText(p))))),
            ["cases"] = new JsonObject { ["columns-holdout.json"] = Files.Sha256(Path.Combine(Files.Folder(), "Benchmark/columns-holdout.json")), [Holdout.File] = Files.Sha256(Path.Combine(Files.Folder(), "Benchmark", Holdout.File)) },
            ["marks"] = new JsonObject
            {
                ["cleaning"] = "For each model and prompt, over 19 questions in 6 cases: every reply usable, at least 12 of the 14 that can be known right, none wrong, no guess at the 5 that nobody can know.",
                ["ask"] = "All 4 E, at least 7 of 8 M, no wrong answer, every reply usable.",
                ["better"] = "More right after Verity's checks, and not more wrong answers and guesses, in what the model chose as well as in what a person would see. More valid JSON alone isn't better.",
                ["evidence"] = "Old prompt: every answer names at least one fact about its own column, or Verity refuses the whole reply. New prompt: the model names none, and Verity adds the facts of the chosen column.",
                ["counts"] = "Every request that leaves counts, also a failed one. None is repeated or corrected.",
            },
            ["limits"] = new JsonObject { ["cleaning"] = Compared.MostCleaning, ["ask"] = Compared.MostAsk, ["neurons"] = Compared.MostNeurons, ["dollars"] = 0 },
            ["requests"] = requests,
        };
        Assert.Equal((24, 24), (turns.Count(t => t.Purpose == AiPurpose.CleaningPlan), turns.Count(t => t.Purpose == AiPurpose.Ask)));
        Assert.Equal(turns.Count, turns.Select(t => t.Id).Distinct().Count());
        Assert.Equal((19, 5), (CandidateTests.File.All.Sum(f => Same(f).Summary.Questions.Count), CandidateTests.File.All.Sum(f => Same(f).Summary.Questions.Count(q => f.Truth[q.Field] == Columns.Unclear))));
        // Both layouts say the same: every sentence of one is in the other, and so is every question with its choices
        foreach (var f in CandidateTests.File.All)
        {
            var (summary, round) = Same(f);
            var (old, layout) = (JsonNode.Parse(summary.Input())!, JsonNode.Parse(round.Input)!.AsArray().Single()!);
            Assert.Equal(old["facts"]!.AsArray().Select(x => (string)x!["says"]!).Order(), layout["columns"]!.AsObject().SelectMany(c => c.Value!.AsArray()).Select(x => (string)x!).Order());
            Assert.Equal(old["questions"]!.AsArray().Select(q => $"{q!["id"]} {q["field"]} {string.Join(",", q["choices"]!.AsArray().Select(c => (string)c!["choice"]!))}"),
                layout["questions"]!.AsObject().Select(q => $"{q.Key} {q.Value!["field"]} {string.Join(",", q.Value["choices"]!.AsArray().Select(c => (string)c!))}"));
        }
        var path = Path.Combine(Files.Folder(), "Benchmark", Compared.File);
        if (Environment.GetEnvironmentVariable("VERITY_FREEZE") == "yes") await File.WriteAllTextAsync(path, now.ToJsonString(new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n", Ct);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(now.ToJsonString()), Frozen(Compared)), Compared.File + " is out of date");
    }

    /// <summary>What somebody who knows the answers would reply.</summary>
    private static string Perfect(Turn t)
    {
        if (t.Purpose == AiPurpose.Ask) return t.Arm == "old" ? Holdout.All.Plans[t.Case][0].GetRawText() : JsonSerializer.Serialize(CandidateTests.Rule(AskOutline.Of(Someone, Holdout.Asked.Single(c => c.Id == t.Case).Question, PilotTests.Today).Outline!.Parts), Contract.Json);
        var picks = t.Right.AsObject().ToDictionary(r => r.Key.Split(' ')[0], r => r.Value!);
        if (t.Arm != "old") return JsonSerializer.Serialize(picks.ToDictionary(p => p.Key, p => (string)p.Value["right"]!));
        var (known, open) = (picks.Where(p => (string)p.Value["right"]! != Columns.Unclear), picks.Where(p => (string)p.Value["right"]! == Columns.Unclear));
        return JsonSerializer.Serialize(new SuggestionReply(SuggestionCheck.Version, [.. known.Select(p => new SuggestedAnswer(p.Key, [(string)p.Value["right"]!], AiOperation.TakeColumn, [.. p.Value["evidence"]!.AsArray().Select(e => (string)e!)], "The facts fit this column best.", 0.9))],
            [], [.. open.Select(p => new UnclearQuestion(p.Key, "Which column is it?", "Two columns fit equally well."))], []), Contract.Json);
    }

    private static async Task ForgetAsync()
    {
        await ApiFixture.ScalarAsync<int>("with u as (delete from app.ai_quota_uses where pool ~ '^(cloudflare|groq):') select 1");
        await ApiFixture.ScalarAsync<int>("with p as (delete from app.ai_quota_pools where pool ~ '^(cloudflare|groq):') select 1");
        foreach (var user in new[] { await Holdout.Loaded.Value, (await SuggestionTests.Wait(CleaningCase.All()[0].Round)).User }) // other tests need these two people's 50 calls of the day
            await ApiFixture.ScalarAsync<int>("with c as (delete from app.ai_calls where owner_id = $1) select 1", user);
    }

    /// <summary>All turns with right replies, each sent once and in order. A second start sends nothing, and the key is nowhere.</summary>
    [Theory]
    [InlineData("cloudflare", 36)]
    [InlineData("groq", 12)]
    public async Task The_comparison_is_played_once(string provider, int count)
    {
        await ForgetAsync();
        var turns = Turns().Where(t => t.Provider == provider).ToList();
        await using var at = provider == "groq" ? await StandIn.StartAsync([], [.. turns.Select(t => StandIn.Says(Perfect(t)))]) : await StandIn.StartAsync([.. turns.Select(t => Wrapped(Perfect(t)))]);
        var folder = Directory.CreateTempSubdirectory("verity-comparison").FullName;
        try
        {
            Task<string?> Start() => CompareAsync(provider, provider == "groq" ? at.Groq : at.Cloudflare, TestKey, folder, TimeSpan.Zero, null);
            Assert.Null(await Start());
            Assert.Equal(count, at.All.Count);
            var lines = File.ReadAllLines(Path.Combine(folder, "comparison.jsonl")).Select(l => JsonNode.Parse(l)!).ToList();
            Assert.Equal(turns.Select(t => t.Id), lines.Where(l => (string?)l["what"] == "sent").Select(l => (string)l["id"]!));
            var judged = lines.Where(l => (string?)l["what"] == "judged").ToList();
            // The rule that writes the recipes here can't do every unseen question. The other replies are all right
            Assert.All(judged.Where(l => ((string)l["id"]!)[0] == 'H' || ((string)l["id"]!).Contains("-old-")), l => { Assert.Empty(l["problems"]!.AsArray()); Assert.All(l["product"]!.AsObject(), p => Assert.StartsWith("right", (string)p.Value!)); });
            Assert.Null(await Start());
            Assert.Equal(count, at.All.Count); // what was sent is never sent again
            Assert.DoesNotContain(TestKey, await File.ReadAllTextAsync(Path.Combine(folder, "comparison.jsonl"), Ct) + api.Logs.Text);
        }
        finally
        {
            Directory.Delete(folder, true);
            await ForgetAsync();
        }
    }

    /// <summary>A bad reply is that turn's result, and the next turn is still asked. An error of the provider ends the run, and the failed request isn't sent again.</summary>
    [Fact]
    public async Task A_bad_reply_counts_and_an_error_stops()
    {
        await ForgetAsync();
        var turns = Turns().Where(t => t.Provider == "cloudflare").Take(4).ToList();
        await using var at = await StandIn.StartAsync([Wrapped("{}"), Wrapped("not json"), StandIn.Status(500, "{}"), Wrapped(Perfect(turns[3]))]);
        var folder = Directory.CreateTempSubdirectory("verity-comparison").FullName;
        try
        {
            Assert.Equal($"{turns[2].Id}: error 500", await CompareAsync("cloudflare", at.Cloudflare, TestKey, folder, TimeSpan.Zero, null, turns));
            Assert.Equal(3, at.All.Count);
            Assert.Null(await CompareAsync("cloudflare", at.Cloudflare, TestKey, folder, TimeSpan.Zero, null, turns));
            var judged = File.ReadAllLines(Path.Combine(folder, "comparison.jsonl")).Select(l => JsonNode.Parse(l)!).Where(l => (string?)l["what"] == "judged").ToList();
            Assert.Equal([turns[0].Id, turns[1].Id, turns[3].Id], judged.Select(j => (string)j["id"]!));
            Assert.All(judged.Take(2).SelectMany(j => j["product"]!.AsObject()), p => Assert.Equal("no_result", (string?)p.Value));
            // A request that isn't frozen never leaves
            Assert.EndsWith("this request isn't the frozen one", await CompareAsync("cloudflare", at.Cloudflare, TestKey, Path.Combine(folder, "other"), TimeSpan.Zero, null, [turns[0] with { Input = turns[0].Input + " " }]));
            Assert.Equal(4, at.All.Count);
        }
        finally
        {
            Directory.Delete(folder, true);
            await ForgetAsync();
        }
    }
}
