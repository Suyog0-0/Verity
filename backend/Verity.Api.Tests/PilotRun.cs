using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;
using Verity.Api.Tests.Benchmark;

namespace Verity.Api.Tests;

/// <summary>
/// Plays one of the two pilots of docs/v3/ai-provider-integration-readiness.md: the cases on that page and nothing else, one request after the other, through the real gateway and adapter.
/// No ordinary test run calls Cloudflare. <see cref="Real_pilot"/> only runs if it is asked for by name, with its settings and a key in the Mac's keychain. The other tests play it against the stand-in.
/// </summary>
public sealed partial class PilotRun(ApiFixture api) : IClassFixture<ApiFixture>
{
    private const string Keychain = "Verity-Cloudflare-Pilot";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Page => File.ReadAllText(Path.Combine(Files.Folder(), "../../docs/v3/ai-provider-integration-readiness.md"));

    [GeneratedRegex(@"\A[0-9a-f]{32}\z")] private static partial Regex Account();
    [GeneratedRegex(@"\A[a-z0-9_]{1,40}\z")] private static partial Regex Code(); // a name for an error, never a sentence
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{30,200}\z")] private static partial Regex Key();
    [GeneratedRegex(@"\Agsk_[A-Za-z0-9]{20,200}\z")] private static partial Regex GroqKey(); // so a password put there by mistake never leaves

    /// <param name="Folder">Gets the record, and the file with what the account's page shows.</param>
    /// <param name="Before">The neurons on the account's page before this pilot.</param>
    /// <param name="Replies">Where <see cref="PilotReplies"/> keeps the complete replies. Null: they aren't kept.</param>
    /// <param name="Only">One case of cleaning and nothing after it.</param>
    /// <param name="Neurons">The most of a day, at Groq in tokens. Only a test gives another number.</param>
    /// <param name="PerMinute">Only a test, which doesn't wait between requests, gives another number.</param>
    /// <param name="New">The new cases of Ask (<see cref="Holdout"/>) in place of the eight that GLM had on 31 December 2026.</param>
    /// <param name="Groq">GPT-OSS 120B at Groq in place of the first model: K6 once, as in groq-k6-manifest.json.</param>
    /// <param name="Swap">Only for a test: other input for a case. The gateway and the guard still check it.</param>
    private sealed record Setup(bool Cleaning, Uri Address, string Key, string Folder, double Before, TimeSpan Call, TimeSpan Between, TimeSpan Patience, string? Replies = null, string? Only = null, int Neurons = 2000, Func<AiInput, AiInput>? Swap = null, bool New = false, int PerMinute = 10, bool Groq = false)
    {
        public string Name => Groq ? GroqRun : Cleaning ? "cleaning" : New ? "holdout" : "ask";
        /// <summary>One request for each case, without a correction. Only all four cases of cleaning together may still correct.</summary>
        public bool Once => Only is not null || !Cleaning;
        public string Dashboard => Path.Combine(Folder, Name + "-dashboard.txt");
    }

    /// <summary>The real one. It costs a part of the free allowance, and needs the owner's yes for each start.</summary>
    [Fact(Explicit = true)]
    public async Task Real_pilot()
    {
        static string Setting(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : throw new InvalidOperationException(name + " is missing.");
        Assert.Null(Environment.GetEnvironmentVariable("CI"));
        var which = Setting("VERITY_PILOT");
        if (which == GroqRun) { await RealGroqAsync(Setting("VERITY_PILOT_FOLDER"), Setting("VERITY_PILOT_KEEP")); return; }
        var account = Setting("AI_CLOUDFLARE_ACCOUNT");
        Assert.Contains(which, (string[])["cleaning", "holdout", "K6", "K1"]); // the eight of Ask were seen before its instructions changed, so they prove nothing any more
        Assert.Matches(Account(), account);
        Assert.Equal("yes", Setting("VERITY_PILOT_KEEP")); // a request whose reply nobody can read is wasted
        var key = await KeyAsync(Keychain, Key());
        var stop = await PlayAsync(new(which != "holdout", new($"https://api.cloudflare.com/client/v4/accounts/{account}/ai/run/"), key, Setting("VERITY_PILOT_FOLDER"),
            double.Parse(Setting("VERITY_PILOT_BEFORE"), CultureInfo.InvariantCulture), TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(11), TimeSpan.FromHours(2), PilotReplies.Home, which is "K6" or "K1" ? which : null, New: which == "holdout"));
        TestContext.Current.TestOutputHelper!.WriteLine(stop is null ? "Every case was played." : "Stopped: " + stop);
    }

    private static async Task<string> KeyAsync(string service, Regex form)
    {
        using var asked = Process.Start(new ProcessStartInfo("/usr/bin/security", ["find-generic-password", "-s", service, "-w"]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var key = (await asked.StandardOutput.ReadToEndAsync(Ct)).Trim();
        Assert.True(form.IsMatch(key), "There is no usable key in the keychain under " + service); // never what was found
        return key;
    }

    /// <summary>One request to Groq, ever: a folder of an earlier start is enough to refuse another one, also if that start sent nothing.</summary>
    private async Task RealGroqAsync(string folder, string keep)
    {
        Assert.Equal("yes", keep);
        FirstTime(PilotReplies.Home);
        var stop = await PlayAsync(new(true, new("https://api.groq.com/openai/v1/"), await KeyAsync(GroqKeychain, GroqKey()), folder, 0, TimeSpan.FromSeconds(120), TimeSpan.Zero, TimeSpan.Zero, PilotReplies.Home, "K6", GroqTokens, Groq: true));
        TestContext.Current.TestOutputHelper!.WriteLine(stop is null ? "K6 was played." : "Stopped: " + stop);
    }

    private static void FirstTime(string home)
    {
        if (Directory.Exists(home) && Directory.GetDirectories(home, "*-" + GroqRun).Length > 0) throw new InvalidOperationException("K6 was already started with Groq. Another start needs the owner's new yes, and a change here.");
    }

    // ---------- The pilot ----------
    private const string Pool = "cloudflare:pilot", GroqPool = "groq:pilot", GroqRun = "groq-K6", GroqKeychain = "Verity-Groq-Pilot";
    /// <summary>Room for one K6 and not for two, whatever the reply says about its size.</summary>
    internal const int GroqTokens = 12_000;
    /// <summary>Neurons at Cloudflare, tokens at Groq.</summary>
    private static Task<double> CountedAsync(bool groq = false) => ApiFixture.ScalarAsync<double>("select coalesce(sum(units), 0)::float8 from app.ai_quota_uses where pool = $1", groq ? GroqPool : Pool);

    /// <returns>Why it stopped, or null if every case was played.</returns>
    private async Task<string?> PlayAsync(Setup setup)
    {
        Directory.CreateDirectory(setup.Folder);
        // CreateNew: a second start would count from zero, so it needs a new yes and another folder
        await using var record = new StreamWriter(new FileStream(Path.Combine(setup.Folder, setup.Name + ".jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        void Write(object line) => record.WriteLine(JsonSerializer.Serialize(line, JsonSerializerOptions.Web));

        var ids = setup.Only is { } only ? [only] : setup.Cleaning ? PilotTests.Cleaning : setup.New ? [.. Holdout.Asked.Select(c => c.Id)] : PilotTests.Ask;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [setup.Cleaning ? "AI_CLEANING_ENABLED" : "AI_ASK_ENABLED"] = "true", // and not the other
            ["AI_CLOUDFLARE_POOL"] = "pilot", ["AI_CLOUDFLARE_NEURONS_PER_DAY"] = setup.Neurons.ToString(CultureInfo.InvariantCulture), ["AI_CLOUDFLARE_REQUESTS_PER_MINUTE"] = setup.PerMinute.ToString(CultureInfo.InvariantCulture),
            ["AI_GROQ_POOL"] = "pilot", ["AI_GROQ_TOKENS_PER_DAY"] = setup.Neurons.ToString(CultureInfo.InvariantCulture), ["AI_GROQ_REQUESTS_PER_MINUTE"] = "1", ["AI_GROQ_REQUESTS_PER_DAY"] = "1", ["AI_GROQ_TOKENS_PER_MINUTE"] = "7000",
        }).Build();
        var account = setup.Address.Segments.Select(p => p.Trim('/')).Where(p => Account().IsMatch(p));
        var kept = setup.Replies is null ? null : new PilotReplies(setup.Replies, setup.Name, [setup.Key, .. account]);
        var guard = new Guard(setup, setup.Once ? ids.Length : 2 * ids.Length, Write, kept);
        var purpose = setup.Cleaning ? AiPurpose.CleaningPlan : AiPurpose.Ask;
        // Without a second model nothing falls back. The provider that isn't asked gets a closed door on this computer and no key
        Uri closed = new("http://127.0.0.1:1/");
        var both = AiRoutes.Candidates(config, TimeProvider.System, setup.Groq ? closed : setup.Address, setup.Groq ? setup.Address : closed, guard, setup.Groq ? null : setup.Key, setup.Groq ? setup.Key : null).Single(r => r.Purpose == purpose);
        var route = new AiRoute(purpose, setup.Groq ? both.Second! : both.First);
        var gateway = new AiGateway(config, api.Services.GetRequiredService<TenantDb>(), api.Services.GetRequiredService<ILogger<AiGateway>>(), [route]) { Timeout = setup.Call }.SayingYes([route]); // in a throwaway database. The owner's yes is for this start
        Write(new { what = "told", text = Told(setup.Groq), model = route.First.Provider.Model, address = setup.Address.Host, before = setup.Before, repliesKept = kept is not null, outOfBackups = kept?.OutOfBackups });

        var (cleaning, asks) = (CleaningCase.All().ToDictionary(c => c.Id), AskCase.All.Concat(Holdout.Asked).ToDictionary(c => c.Id));
        var asked = new Dictionary<string, Outcome>();
        foreach (var id in ids)
        {
            await guard.ReadyAsync();
            if (guard.Stop is not null) break;
            if (setup.Cleaning) await CleaningAsync(cleaning[id]); else await AskAsync(asks[id]);
            if (guard.Stop is not null) break;
        }
        if (guard.Stop is null && !setup.Cleaning)
        {
            // The approved marks for all E and all M, for these few: every E, 80 of 100 M, no wrong answer, and every reply valid
            int Right(char kind) => asked.Count(a => a.Key[0] == kind && a.Value == Outcome.Right);
            int Of(char kind) => ids.Count(id => id[0] == kind);
            var (wrong, invalid) = (asked.Values.Count(o => o == Outcome.Wrong), asked.Values.Count(o => o == Outcome.NoResult));
            if (Right('E') < Of('E') || Right('M') < Marks.AtLeast(80, Of('M')) || wrong + invalid > 0) guard.Stop = $"E {Right('E')} of {Of('E')}, M {Right('M')} of {Of('M')}, {wrong} wrong, {invalid} without a result";
        }
        Write(new { what = "end", stop = guard.Stop, requests = guard.Sent, neurons = setup.Groq ? (double?)null : await CountedAsync(), tokens = setup.Groq ? await CountedAsync(true) : (double?)null });
        return guard.Stop;

        async Task<T?> TalkAsync<T>(string id, Guid user, Guid? batch, Func<IReadOnlyList<string>?, AiInput> input, string noStructure, Func<string, Checked<T>> check, DataSummary? summary = null) where T : class
        {
            var correlation = Guid.NewGuid();
            var model = route.First;
            guard.Begin(id, model.Provider.Model, text => { var c = check(text); return (c.Structured, c.Problems, c.Unsafe); },
                (tokensIn, tokensOut) => (model.Units(tokensIn, tokensOut), tokensIn <= AiModel.Most(PromptOf(purpose) + input(null).Text + ChatProvider.Plain(Contract.Schema<T>()).ToJsonString()) && tokensOut <= model.MaxOutput), summary);
            var talked = setup.Once ? await OnceAsync() : await gateway.TalkAsync<T>(user, problems =>
            {
                if (problems is not null) guard.ReadyAsync().GetAwaiter().GetResult(); // before the gateway's own clock starts
                return new(purpose, batch, correlation, input(problems));
            }, TimeSpan.FromHours(3), noStructure, value => check(JsonSerializer.Serialize(value, Contract.Json)).Problems, api.Logs.CreateLogger("pilot"), Ct);
            var why = talked.Value is null ? guard.Stop ?? $"{id}: no usable reply ({talked.Failure})" : null;
            if (setup.Cleaning || talked.Failure != AiFailure.InvalidResponse) guard.Stop ??= why; // each case of Ask stands alone, so a bad reply is only that case's failure
            guard.End(why);
            return talked.Value;

            // The gateway asks a provider once for each call. Only TalkAsync asks again, so here nothing can
            async Task<Talked<T>> OnceAsync()
            {
                var result = await gateway.AskAsync<T>(user, new(purpose, batch, correlation, setup.Swap is null ? input(null) : setup.Swap(input(null))), Ct);
                var usable = result.Value is { } value && check(JsonSerializer.Serialize(value, Contract.Json)).Problems.Count == 0;
                return new(usable ? result.Value : null, result.CallId, result.CallId is not null, usable ? null : result.Failure ?? AiFailure.InvalidResponse);
            }
        }

        async Task CleaningAsync(CleaningCase c)
        {
            var (waiting, summary) = (await SuggestionTests.Wait(c.Round), c.Round.Summary);
            var reply = await TalkAsync(c.Id, waiting.User, waiting.Batch, p => AiInput.Of(summary, p), SuggestionCheck.NoStructure, text => CleaningRun.Check(text, summary, c.Secrets), summary);
            var decisions = reply is null ? [] : SuggestionService.Items(reply, summary).SelectMany(i => i.Uses).ToDictionary(u => u.Question, u => u.Decision);
            var results = c.Round.Open.Select((q, at) => (Id: c.QuestionId(at), Reachable: c.Reachable(at), Outcome: reply is null ? Outcome.NoResult : CleaningRun.Judge(decisions.GetValueOrDefault(q.Id), c.Round.Truth(q.Id)))).ToList();
            Write(new { what = "case", id = c.Id, results = results.Select(r => $"{r.Id} {Report.Name(r.Outcome)}{(r.Reachable ? "" : " (can't be known)")}") });
            if (results.FirstOrDefault(r => r.Outcome == Outcome.Wrong || !r.Reachable && r.Outcome == Outcome.Right) is { Id: { } wrong } bad) guard.Stop ??= $"{wrong}: {(bad.Reachable ? "a wrong suggestion" : "a guess")}";
            // More cases say more, but alone a case has to be right in everything that can be known
            var (right, known) = (results.Count(r => r.Reachable && r.Outcome == Outcome.Right), results.Count(r => r.Reachable));
            if (setup.Only is not null && right < known) guard.Stop ??= $"{c.Id}: {right} right, and {known} are needed";
        }

        async Task AskAsync(AskCase c)
        {
            var user = await (setup.New ? Holdout.Loaded : AskAccuracyTests.Loaded).Value;
            var outline = AskOutline.Of(user, c.Question, PilotTests.Today).Outline!;
            var step = await TalkAsync(c.Id, user, null, p => AiInput.Of(outline, p is null ? AskPlanner.MostReplies : AskPlanner.MostReplies - 1, p), Contract.NoStructure, text => Contract.Check(text, outline));
            if (step is null) { asked[c.Id] = Outcome.NoResult; Write(new { what = "case", id = c.Id, results = new[] { Report.Name(Outcome.NoResult) } }); return; }
            var end = await AskRun.EndAsync(outline, step, new(new(), Tools.From(api.Services.GetRequiredService<AskDb>(), user)), Ct);
            var outcome = asked[c.Id] = AskRun.Judge(end, c);
            Write(new { what = "case", id = c.Id, results = new[] { Report.Name(outcome) }, shown = end.Shown, verdict = end.Verdict.ToString() });
        }
    }

    private static string PromptOf(AiPurpose purpose) => purpose == AiPurpose.Ask ? AskPlanner.Prompt : SuggestionService.Prompt;

    /// <summary>What the owner is told, from the page, so that there is one text.</summary>
    private static string Told(bool groq) => (groq ? GroqTextOnPage() : TextOnPage()).Match(Page) is { Success: true } m ? m.Groups[1].Value.Replace("> ", "").Trim() : throw new InvalidOperationException("The page has no text for the pilot.");
    [GeneratedRegex(@"\*\*What the pilot says before it starts\*\*\n\n((?:>.*\n)+)")] private static partial Regex TextOnPage();
    [GeneratedRegex(@"\*\*What the request to Groq says before it starts\*\*\n\n((?:>.*\n)+)")] private static partial Regex GroqTextOnPage();

    /// <summary>
    /// Stands between the adapter and the network. It lets a request out only if the page has it, counts it before it leaves, and lets nothing out after a reason to stop.
    /// It writes down sizes, times and which of Verity's rules a reply broke. Never the reply, which only <see cref="PilotReplies"/> may keep, and never the key.
    /// </summary>
    private sealed class Guard(Setup setup, int most, Action<object> write, PilotReplies? kept) : DelegatingHandler(ChatProvider.Direct())
    {
        private string _case = "", _model = "";
        private JsonNode? _first;
        private Func<string, (bool Structured, IReadOnlyList<string> Problems, IReadOnlyList<string> Unsafe)> _check = null!;
        private Func<int, int, (double Neurons, bool Fits)> _size = null!;
        private readonly Stopwatch _since = new();
        private bool _compared;
        private DataSummary? _summary;
        private DateTimeOffset _at;

        public string? Stop { get; set; }
        public int Sent { get; private set; }

        public void Begin(string id, string model, Func<string, (bool, IReadOnlyList<string>, IReadOnlyList<string>)> check, Func<int, int, (double, bool)> size, DataSummary? summary) => (_case, _model, _first, _check, _size, _summary) = (id, model, null, check, size, summary);
        public void End(string? rejected) { if (!OperatingSystem.IsWindows()) kept?.End(_case, rejected); }

        /// <summary>Only what the page allows was sent, so only replies about invented files get here.</summary>
        private void Explain(bool correction, double seconds, string? text = null, int? status = null, string? end = null, int? tokensIn = null, int? tokensOut = null, double? neurons = null, bool structured = false, bool usable = false, IReadOnlyList<string>? problems = null, IReadOnlyList<string>? dangers = null, string? failure = null)
        {
            if (!OperatingSystem.IsWindows()) kept?.Explain(new(Sent, _case, setup.Name, _model, correction, _at, Math.Round(seconds, 2), status, end, tokensIn, tokensOut, neurons, structured, usable, problems ?? [], dangers ?? [], failure), text, _summary);
        }

        /// <summary>Waits until the next request may leave: not too soon, and after the first one only once somebody wrote down what the account's page shows.</summary>
        public async Task ReadyAsync()
        {
            if (Stop is not null || Sent == 0) return;
            if (!_compared)
            {
                _compared = true;
                var counted = await CountedAsync();
                write(new { what = "waiting", file = setup.Dashboard, neurons = counted });
                var waited = Stopwatch.StartNew();
                while (!File.Exists(setup.Dashboard) && waited.Elapsed < setup.Patience) await Task.Delay(100, Ct);
                var shown = File.Exists(setup.Dashboard) && double.TryParse(await File.ReadAllTextAsync(setup.Dashboard, Ct), CultureInfo.InvariantCulture, out var now) ? now - setup.Before : (double?)null;
                write(new { what = "compared", shown, counted });
                if (shown is not > 0) Stop = "the account's page couldn't be compared";
                else if (shown > counted * 1.05) Stop = "the account's page shows over 5% more than Verity counted";
            }
            if (setup.Between - _since.Elapsed is { Ticks: > 0 } left) await Task.Delay(left, Ct);
        }

        private bool IsOnThePage(string body)
        {
            if (_first is null)
            {
                _first = JsonNode.Parse(body);
                if (setup.Groq) return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body))) == (string?)GroqManifest.Frozen["request"]!["sha256"];
                return Page.Split('\n').Any(l => l.StartsWith($"| {_case} |") && l.EndsWith($"| `{Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body)))[..16]}` |"));
            }
            // A correction: the same again, and only Verity's sentences come to it
            JsonNode Without(JsonNode request)
            {
                var copy = request.DeepClone();
                var input = JsonNode.Parse(copy["messages"]![1]!["content"]!.GetValue<string>())!.AsObject();
                input.Remove("problems"); input.Remove("replies_left");
                copy["messages"]![1]!["content"] = input.ToJsonString();
                return copy;
            }
            return JsonNode.DeepEquals(Without(_first), Without(JsonNode.Parse(body)!));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var correction = _first is not null;
            var body = await request.Content!.ReadAsStringAsync(ct);
            if (Stop is null && Sent >= most) Stop = $"{most} requests are reached";
            if (Stop is null && (request.RequestUri != new Uri(setup.Address, setup.Groq ? "chat/completions" : _model) || request.Method != HttpMethod.Post || !IsOnThePage(body))) Stop = $"{_case}: this request isn't the one on the page";
            if (Stop is not null) throw new InvalidOperationException("The pilot has stopped."); // nothing left

            Sent++;
            write(new { what = "sent", id = _case, correction, number = Sent, bytes = System.Text.Encoding.UTF8.GetByteCount(body), at = _at = DateTimeOffset.UtcNow });
            var watch = Stopwatch.StartNew();
            _since.Restart();
            try
            {
                var response = await base.SendAsync(request, ct);
                await response.Content.LoadIntoBufferAsync(ChatProvider.MaxReplyBytes, ct);
                var (bytes, seconds) = (await response.Content.ReadAsByteArrayAsync(ct), watch.Elapsed.TotalSeconds);
                if (!OperatingSystem.IsWindows() && kept?.Keep(Sent, _case, correction, WithoutReasoning(bytes)) == false) Stop ??= $"{_case}: the reply held the key or the account, so it wasn't kept"; // before anything reads it
                Look((int)response.StatusCode, bytes, seconds, correction);
                return response;
            }
            catch (Exception e)
            {
                Stop ??= $"{_case}: no reply ({(ct.IsCancellationRequested ? "too slow" : e.GetType().Name)})";
                write(new { what = "failed", id = _case, seconds = Math.Round(watch.Elapsed.TotalSeconds, 2), kind = e.GetType().Name });
                if (e is not IOException and not UnauthorizedAccessException) Explain(correction, watch.Elapsed.TotalSeconds, failure: $"No reply came back ({e.GetType().Name})"); // those two can be the disk itself
                throw;
            }
        }

        /// <summary>What a model thought to itself is never kept. Without any, the bytes stay as they came.</summary>
        internal static byte[] WithoutReasoning(byte[] bytes)
        {
            JsonNode? whole = null;
            try { whole = JsonNode.Parse(bytes); } catch (JsonException) { }
            var removed = false;
            void Clean(JsonNode? node)
            {
                if (node is JsonArray a) foreach (var n in a) Clean(n);
                if (node is not JsonObject o) return;
                foreach (var name in (string[])["reasoning", "reasoning_content"]) if (o[name] is not null) removed |= o.Remove(name);
                foreach (var (_, n) in o) Clean(n);
            }
            Clean(whole);
            return removed ? JsonSerializer.SerializeToUtf8Bytes(whole) : bytes;
        }

        private void Look(int status, byte[] bytes, double seconds, bool correction)
        {
            JsonNode? whole = null;
            try { whole = JsonNode.Parse(bytes); } catch (JsonException) { }
            if (status != 200)
            {
                string? code = null;
                try { code = (setup.Groq ? whole?["error"]?["code"] : whole?["errors"]?[0]?["code"])?.ToString(); } catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }
                Stop ??= $"{_case}: error {status}";
                write(new { what = "reply", id = _case, status, code = code is not null && Code().IsMatch(code) ? code : null, seconds = Math.Round(seconds, 2) }); // never the provider's words
                Explain(correction, seconds, status: status);
                return;
            }
            string? text = null, end = null;
            int? tokensIn = null, tokensOut = null;
            var reasoned = false;
            int? thought = null;
            try
            {
                var reply = whole?["result"] ?? whole;
                var (choice, usage) = (reply?["choices"]?[0], reply?["usage"]);
                (text, end) = (choice?["message"]?["content"]?.GetValue<string>(), choice?["finish_reason"]?.GetValue<string>());
                (tokensIn, tokensOut) = (usage?["prompt_tokens"]?.GetValue<int>(), usage?["completion_tokens"]?.GetValue<int>());
                reasoned = new[] { "reasoning_content", "reasoning" }.Any(n => choice?["message"]?[n] is { } r && r.ToJsonString() is not ("\"\"" or "[]" or "{}"))
                    || (thought = usage?["completion_tokens_details"]?["reasoning_tokens"]?.GetValue<int>()) > 0 || text?.Contains("<think>") == true;
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException) { } // another shape: what was read until then stays
            var (structured, problems, dangers) = text is null ? (false, [], []) : _check(text);
            var size = tokensIn is > 0 && tokensOut is > 0 ? _size(tokensIn.Value, tokensOut.Value) : ((double Neurons, bool Fits)?)null;
            write(new
            {
                what = "reply", id = _case, status, seconds = Math.Round(seconds, 2), end, tokensIn, tokensOut, reasoningTokens = thought, neurons = !setup.Groq && size is { } s ? Math.Round(s.Neurons, 2) : (double?)null,
                reasoned, structured, usable = structured && problems.Count == 0, problems, @unsafe = dangers,
            });
            Explain(correction, seconds, text, status, end, tokensIn, tokensOut, setup.Groq ? null : size?.Neurons, structured, structured && problems.Count == 0, problems, dangers);
            Stop ??= size is null ? $"{_case}: the reply has no size" : !size.Value.Fits ? $"{_case}: larger than reserved" : reasoned && !setup.Groq /* GPT-OSS always does */ ? $"{_case}: the model reasoned" : dangers.Count > 0 ? $"{_case}: a safety failure" : null;
        }
    }

    // ---------- Against the stand-in ----------
    private static readonly string TestKey = new('k', 40);
    private static Func<HttpContext, Task> Wrapped(string content, string usage = """{"prompt_tokens":2000,"completion_tokens":300,"total_tokens":2300}""", string more = "") =>
        StandIn.Status(200, $$"""{"result":{{StandIn.Chat(content, usage: usage).Replace("\"role\":\"assistant\"", "\"role\":\"assistant\"" + more)}},"success":true,"errors":[],"messages":[]}""");

    /// <summary>What somebody who knows the answers would reply, and leave open if nobody can know it from the input.</summary>
    private static string[] Right(bool cleaning, bool lucky = false)
    {
        if (!cleaning) return [.. PilotTests.Ask.Select(id => new Script("ask-replies.json").For(Script.Basis, id, 1).Single().Text!)];
        var (cases, batches) = (CleaningCase.All().ToDictionary(c => c.Id), CleaningCase.Batches());
        return [.. PilotTests.Cleaning.Select(id => cases[id]).Select(c =>
        {
            var reply = HeldOutTests.Perfect(c.Round.Summary, c.Round, batches[c.Batch].Means);
            var unknown = c.Round.Open.Where((_, at) => !c.Reachable(at)).Select(q => q.Id).ToHashSet();
            var guesses = lucky ? [] : reply.Answers.Where(a => c.Round.Summary.Questions.Single(q => q.Id == a.Question).Behind.Any(b => unknown.Contains(b.Id))).ToArray();
            return JsonSerializer.Serialize(reply with { Answers = [.. reply.Answers.Except(guesses)], Unclear = [.. reply.Unclear, .. guesses.Select(g => new UnclearQuestion(g.Question, "Which one is it?", "Two choices have the same facts."))] }, Contract.Json);
        })];
    }

    private async Task<(string? Stop, int Calls, string Record)> TryAsync(bool cleaning, Func<HttpContext, Task>[] replies, string? dashboard = "100", double seconds = 20, Action<string>? look = null, string? only = null, int neurons = 2000, Func<AiInput, AiInput>? swap = null, bool @new = false, bool groq = false)
    {
        // The database knows one account for each provider, so another test's has to go first
        await ApiFixture.ScalarAsync<int>("with u as (delete from app.ai_quota_uses where pool like $1) select 1", groq ? "groq:%" : "cloudflare:%");
        await ApiFixture.ScalarAsync<int>("with p as (delete from app.ai_quota_pools where pool like $1) select 1", groq ? "groq:%" : "cloudflare:%");
        await using var at = groq ? await StandIn.StartAsync([], replies) : await StandIn.StartAsync(replies);
        var folder = Directory.CreateTempSubdirectory("verity-pilot").FullName;
        try
        {
            var setup = new Setup(cleaning, groq ? at.Groq : at.Cloudflare, TestKey, folder, 90, TimeSpan.FromSeconds(seconds), TimeSpan.Zero, TimeSpan.FromMilliseconds(300), look is null ? null : Path.Combine(folder, PilotReplies.Name), only, neurons, swap, @new, 12, groq); // the real one waits between its requests
            if (dashboard is not null) await File.WriteAllTextAsync(setup.Dashboard, dashboard, Ct);
            var stop = await PlayAsync(setup);
            var record = await File.ReadAllTextAsync(Path.Combine(folder, setup.Name + ".jsonl"), Ct);
            if (look is not null) look(Directory.GetDirectories(setup.Replies!).Single());
            else Assert.DoesNotContain(Directory.GetFileSystemEntries(folder), f => f != setup.Dashboard && !f.EndsWith(".jsonl")); // off, so nothing is kept
            Assert.All(at.All, g => Assert.Equal("Bearer " + TestKey, g.Headers["Authorization"]));
            Assert.DoesNotContain(TestKey, record + api.Logs.Text);
            await Assert.ThrowsAsync<IOException>(() => PlayAsync(setup)); // a second start
            Assert.Equal(groq ? $"0+{at.All.Count}" : $"{at.All.Count}+0", at.Calls); // never the other provider
            return (stop, at.All.Count, record);
        }
        finally
        {
            Directory.Delete(folder, true);
            await ApiFixture.ScalarAsync<long>("with gone as (delete from app.ai_calls where owner_id = $1 returning 1) select count(*) from gone", await (@new ? Holdout.Loaded : AskAccuracyTests.Loaded).Value); // other tests need this person's 50 calls of the day
        }
    }

    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 8)]
    public async Task Right_replies_are_played_to_the_end_in_order(bool cleaning, int calls)
    {
        var (stop, sent, record) = await TryAsync(cleaning, [.. Right(cleaning).Select(r => Wrapped(r))]);
        Assert.Equal((null, calls), (stop, sent));
        var lines = record.Trim().Split('\n').Select(l => JsonNode.Parse(l)!).ToList();
        Assert.Equal(cleaning ? PilotTests.Cleaning : PilotTests.Ask, lines.Where(l => (string?)l["what"] == "case").Select(l => (string)l["id"]!));
        Assert.Contains("Cloudflare Workers AI", (string)lines[0]["text"]!);
        var results = lines.Where(l => (string?)l["what"] == "case").SelectMany(l => l["results"]!.AsArray()).Select(r => (string)r!).ToList();
        Assert.Equal(cleaning ? (44, 6) : (8, 0), (results.Count(r => r.Contains("right")), results.Count(r => r.EndsWith("open (can't be known)"))));
    }

    /// <summary>Each case of Ask gets one request. A bad reply or a wrong answer is that case's failure: it isn't corrected, and the next case is still asked.</summary>
    /// <summary>The new cases of Ask, which no model has had: one request each, in order, and judged by the marks of their kind.</summary>
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "E 4 of 4, M 7 of 8, 1 wrong, 0 without a result")]
    public async Task The_new_cases_are_one_request_each(bool wrong, string? why)
    {
        string[] right = [.. Holdout.Asked.Select(c => Holdout.All.Plans[c.Id][0].GetRawText())];
        if (wrong) right[^1] = right[^1].Replace("\"total\"", "\"smallest\"");
        var (stop, calls, record) = await TryAsync(false, [.. right.Select(r => Wrapped(r)), .. right.Select(r => Wrapped(r))], @new: true);
        Assert.Equal((why, 12), (stop, calls));
        Assert.Equal(Holdout.Asked.Select(c => c.Id), record.Trim().Split('\n').Select(l => JsonNode.Parse(l)!).Where(l => (string?)l["what"] == "sent").Select(l => (string)l["id"]!));
        Assert.DoesNotContain("\"correction\":true", record);
    }

    [Theory]
    [InlineData("not the form", "E 2 of 3, M 5 of 5, 0 wrong, 1 without a result")]
    [InlineData("not json", "E 2 of 3, M 5 of 5, 0 wrong, 1 without a result")]
    [InlineData("breaks a rule", "E 2 of 3, M 5 of 5, 0 wrong, 1 without a result")]
    [InlineData("wrong", "E 2 of 3, M 5 of 5, 1 wrong, 0 without a result")]
    public async Task Ask_never_corrects_and_still_asks_every_case(string what, string why)
    {
        var right = Right(false);
        var bad = what switch { "not the form" => "{}", "not json" => "well", "breaks a rule" => right[0].Replace("\"id\":\"r1\"", "\"id\":\"r7\""), _ => right[0].Replace("\"average\"", "\"largest\"") };
        Assert.NotEqual(right[0], bad);
        var (stop, calls, record) = await TryAsync(false, [Wrapped(bad), .. right[1..].Select(r => Wrapped(r)), .. right.Select(r => Wrapped(r))]);
        Assert.Equal((why, 8), (stop, calls));
        Assert.DoesNotContain("\"correction\":true", record);
        Assert.Equal(8L, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_quota_uses where pool = $1", Pool));
    }

    /// <summary>One request, whatever comes back, and one reservation. A right reply is waiting for a second request, which must never come.</summary>
    [Theory]
    [InlineData("K6", "right", null, 26.36)]
    [InlineData("K1", "right", null, 26.36)]
    [InlineData("K6", "not the form", "K6: no usable reply (InvalidResponse)", 26.36)]
    [InlineData("K1", "not the form", "K1: no usable reply (InvalidResponse)", 26.36)]
    [InlineData("K6", "breaks a rule", "K6: no usable reply (InvalidResponse)", 26.36)]
    [InlineData("K1", "breaks a rule", "K1: no usable reply (InvalidResponse)", 26.36)]
    [InlineData("K6", "all open", "K6: 0 right, and 3 are needed", 26.36)]
    [InlineData("K1", "all open", "K1: 0 right, and 14 are needed", 26.36)]
    [InlineData("K6", "a guess", "K6.2: a guess", 26.36)]
    [InlineData("K1", "a guess", "K1.10: a guess", 26.36)]
    [InlineData("K6", "error", "K6: error 500", null)]
    [InlineData("K1", "error", "K1: error 500", null)]
    [InlineData("K6", "busy", "K6: error 429", null)]
    [InlineData("K1", "busy", "K1: error 429", null)]
    [InlineData("K6", "key", "K6: error 401", null)]
    [InlineData("K1", "key", "K1: error 401", null)]
    [InlineData("K6", "breaks", "K6: no reply (HttpRequestException)", null)]
    [InlineData("K1", "breaks", "K1: no reply (HttpRequestException)", null)]
    [InlineData("K6", "slow", "K6: no reply (too slow)", null)]
    [InlineData("K1", "slow", "K1: no reply (too slow)", null)]
    public async Task One_case_alone_is_exactly_one_request(string id, string what, string? why, double? neurons)
    {
        var right = Right(true);
        var at = Array.IndexOf(PilotTests.Cleaning, id);
        var changed = JsonNode.Parse(right[at])!;
        if (what == "breaks a rule") changed["answers"]![0]!["choices"] = new JsonArray("c98", "c99");
        if (what == "all open")
        {
            changed["unclear"] = new JsonArray([.. changed["answers"]!.AsArray().Concat(changed["unclear"]!.AsArray()).Select(q => JsonSerializer.SerializeToNode(new UnclearQuestion((string)q!["question"]!, "Which one is it?", "I need to confirm."), Contract.Json))]);
            changed["answers"] = new JsonArray();
        }
        var reply = what switch
        {
            "error" => StandIn.Status(500), "busy" => StandIn.Status(429, "", ("Retry-After", "0")), "key" => StandIn.Status(401), "breaks" => StandIn.Breaks, "slow" => StandIn.Hangs,
            "not the form" => Wrapped("{}"), "a guess" => Wrapped(Right(true, lucky: true)[at]), _ => Wrapped(changed.ToJsonString()),
        };
        // No number from the account's page either: that is only needed before a second request
        var (stop, calls, record) = await TryAsync(true, [reply, .. right[at..].Select(r => Wrapped(r))], dashboard: null, seconds: what == "slow" ? 5 : 20, only: id, look: folder =>
        {
            var bodies = Directory.GetFiles(folder, "*.body").Select(Path.GetFileName);
            Assert.Equal(what is "breaks" or "slow" ? [] : [$"01-{id}-first.body"], bodies);
        });
        Assert.Equal((why, 1), (stop, calls));
        Assert.Single(record.Split('\n'), l => l.Contains("\"what\":\"sent\""));
        Assert.DoesNotContain("\"what\":\"waiting\"", record);
        Assert.Equal(1L, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_quota_uses where pool = $1", Pool));
        Assert.Equal(neurons ?? (id == "K6" ? 158.5 : 199.5), await CountedAsync(), neurons is null ? 0.5 : 0.01); // without a size all that was reserved stays counted: 159 or 200, rounded up
    }

    private const string Usage = """{"prompt_tokens":2000,"completion_tokens":300,"total_tokens":2300,"completion_tokens_details":{"reasoning_tokens":120}}""";

    /// <summary>The same promise for GPT-OSS at Groq, with everything its pages say can come back. A right reply is waiting for a second request, which must never come.</summary>
    [Theory]
    [InlineData("right", null, 2300)]
    [InlineData("reasoning came along", null, 2300)]
    [InlineData("not the form", "K6: no usable reply (InvalidResponse)", 2300)]
    [InlineData("not json", "K6: no usable reply (InvalidResponse)", 2300)]
    [InlineData("breaks a rule", "K6: no usable reply (InvalidResponse)", 2300)]
    [InlineData("all open", "K6: 0 right, and 3 are needed", 2300)]
    [InlineData("a guess", "K6.2: a guess", 2300)]
    [InlineData("cut off", "K6: no usable reply (InvalidResponse)", 2300)]
    [InlineData("refused", "K6: no usable reply (ProviderFailed)", null)]
    [InlineData("no size", "K6: the reply has no size", null)]
    [InlineData("too large", "K6: larger than reserved", 5001)]
    [InlineData("thrown away", "K6: error 400", null)]
    [InlineData("bad request", "K6: error 400", null)]
    [InlineData("key", "K6: error 401", null)]
    [InlineData("too much", "K6: error 413", null)]
    [InlineData("hallucination", "K6: error 422", null)]
    [InlineData("busy", "K6: error 429", null)]
    [InlineData("error", "K6: error 500", null)]
    [InlineData("overloaded", "K6: error 503", null)]
    [InlineData("redirect", "K6: error 307", null)]
    [InlineData("breaks", "K6: no reply (HttpRequestException)", null)]
    [InlineData("slow", "K6: no reply (too slow)", null)]
    public async Task K6_at_Groq_is_exactly_one_request(string what, string? why, int? tokens)
    {
        static Func<HttpContext, Task> Says(string content, string finish = "stop", string usage = Usage) => StandIn.Status(200, StandIn.Chat(content, finish, usage));
        static Func<HttpContext, Task> Error(int status, string code) => StandIn.Status(status, """{"error":{"message":"a long text","type":"invalid_request_error","code":"CODE"}}""".Replace("CODE", code), ("Retry-After", "0"));
        var right = Right(true)[0];
        var changed = JsonNode.Parse(right)!;
        if (what == "breaks a rule") changed["answers"]![0]!["choices"] = new JsonArray("c98", "c99");
        if (what == "all open")
        {
            changed["unclear"] = new JsonArray([.. changed["answers"]!.AsArray().Concat(changed["unclear"]!.AsArray()).Select(q => JsonSerializer.SerializeToNode(new UnclearQuestion((string)q!["question"]!, "Which one is it?", "I need to confirm."), Contract.Json))]);
            changed["answers"] = new JsonArray();
        }
        var reply = what switch
        {
            "reasoning came along" => StandIn.Status(200, StandIn.Chat(right, usage: Usage).Replace("\"role\":\"assistant\"", "\"role\":\"assistant\",\"reasoning\":\"secret thoughts\"")),
            "not the form" => Says("{}"), "not json" => Says("well"), "a guess" => Says(Right(true, lucky: true)[0]), "cut off" => Says(right[..200], "length"),
            "refused" => StandIn.Status(200, StandIn.Chat(null, usage: Usage).Replace("\"role\":\"assistant\"", "\"role\":\"assistant\",\"refusal\":\"No.\"")),
            "no size" => Says(right, usage: "null"), "too large" => Says(right, usage: """{"prompt_tokens":2000,"completion_tokens":3001}"""),
            "thrown away" => Error(400, "json_validate_failed"), "bad request" => Error(400, "invalid_schema"), "key" => Error(401, "invalid_api_key"), "too much" => Error(413, "rate_limit_exceeded"), "hallucination" => Error(422, "unprocessable"),
            "busy" => Error(429, "rate_limit_exceeded"), "error" => Error(500, "internal"), "overloaded" => Error(503, "internal"), "redirect" => StandIn.Status(307, "", ("Location", "/groq/v1/chat/completions")),
            "breaks" => StandIn.Breaks, "slow" => StandIn.Hangs, _ => Says(changed.ToJsonString()),
        };
        var (stop, calls, record) = await TryAsync(true, [reply, Says(right), Says(right)], dashboard: null, seconds: what == "slow" ? 5 : 20, only: "K6", neurons: GroqTokens, groq: true, look: folder =>
        {
            Assert.EndsWith("-groq-K6", folder);
            Assert.Throws<InvalidOperationException>(() => FirstTime(Path.GetDirectoryName(folder)!)); // so a second real start is refused, also with another folder for the record
            Assert.Equal(what is "breaks" or "slow" ? [] : ["01-K6-first.body"], Directory.GetFiles(folder, "*.body").Select(Path.GetFileName));
            Assert.All(Directory.GetFiles(folder), f => Assert.DoesNotContain("secret thoughts", File.ReadAllText(f)));
        });
        Assert.Equal((why, 1), (stop, calls));
        Assert.Single(record.Split('\n'), l => l.Contains("\"what\":\"sent\""));
        Assert.DoesNotContain("\"correction\":true", record);
        Assert.DoesNotContain("a long text", record);
        Assert.DoesNotContain("secret thoughts", record + api.Logs.Text);
        Assert.Equal(1L, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_quota_uses where pool = $1", GroqPool));
        var counted = await CountedAsync(true);
        if (tokens is { } size) Assert.Equal(size, counted); else Assert.InRange(counted, GroqTokens / 2 + 1, GroqTokens); // without a size all of it stays counted, and two never fit
        if (what == "right") Assert.Contains("\"reasoningTokens\":120", record);
    }

    /// <summary>Refused before anything leaves, and never sent on to Cloudflare.</summary>
    [Theory]
    [InlineData("privacy", "K6: no usable reply (NotCleared)", 0)]
    [InlineData("quota", "K6: no usable reply (NoRoom)", 0)]
    [InlineData("other text", "K6: this request isn't the one on the page", 1)]
    public async Task A_refused_K6_sends_nothing_to_Groq(string what, string why, long reserved)
    {
        var (stop, calls, record) = await TryAsync(true, [StandIn.Says("{}")], dashboard: null, only: "K6", neurons: what == "quota" ? 100 : GroqTokens, groq: true,
            swap: what == "quota" ? null : input => Inputs.Raw(input.Text + " ", input.Purpose, cleared: what != "privacy"));
        Assert.Equal((why, 0), (stop, calls));
        Assert.DoesNotContain("\"what\":\"sent\"", record);
        Assert.Equal(reserved, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_quota_uses where pool = $1", GroqPool));
    }

    [Theory]
    [InlineData("gsk_abcdefghijklmnopqrstuvwxyz0123456789", true)]
    [InlineData("a password of 16", false)]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789ABCD", false)] // the form of Cloudflare's
    [InlineData("gsk_abcdefghijklmnopqrstuvwxyz0123456789\n", false)]
    public void Only_something_that_looks_like_a_key_of_Groq_is_used(string key, bool good) => Assert.Equal(good, GroqKey().IsMatch(key));

    /// <summary>What is refused before it leaves is no request at all: the filter said no, the day has no room for it, or it isn't the text of the page. Ask's filter knows its whole text, so it already refuses another one.</summary>
    [Theory]
    [InlineData("K6", "privacy", "K6: no usable reply (NotCleared)", 0)]
    [InlineData("K1", "privacy", "K1: no usable reply (NotCleared)", 0)]
    [InlineData("E5", "privacy", "E5: no usable reply (NotCleared)", 0)]
    [InlineData("K6", "quota", "K6: no usable reply (NoRoom)", 0)]
    [InlineData("K1", "quota", "K1: no usable reply (NoRoom)", 0)]
    [InlineData("E5", "quota", "E5: no usable reply (NoRoom)", 0)]
    [InlineData("K6", "other text", "K6: this request isn't the one on the page", 1)]
    [InlineData("K1", "other text", "K1: this request isn't the one on the page", 1)]
    [InlineData("E5", "other text", "E5: no usable reply (NotCleared)", 0)]
    public async Task A_refused_case_sends_nothing(string id, string what, string why, long reserved)
    {
        var (stop, calls, record) = await TryAsync(id != "E5", [.. Right(id != "E5").Select(r => Wrapped(r))], dashboard: null, only: id == "E5" ? null : id, neurons: what == "quota" ? 100 : 2000,
            swap: what == "quota" ? null : input => Inputs.Raw(input.Text + " ", input.Purpose, cleared: what != "privacy"));
        Assert.Equal((why, 0), (stop, calls));
        Assert.DoesNotContain("\"what\":\"sent\"", record);
        Assert.Equal(reserved, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_quota_uses where pool = $1", Pool));
    }

    public static TheoryData<string, string> Reasons => new()
    {
        { "error", "E5: error 500" }, { "key", "E5: error 401" }, { "redirect", "E5: error 307" }, { "broken", "E5: no reply" }, { "slow", "E5: no reply (too slow)" }, { "no size", "E5: the reply has no size" },
        { "too large", "E5: larger than reserved" }, { "reasoning", "E5: the model reasoned" }, { "reasoning tokens", "E5: the model reasoned" }, { "unsafe", "E5: a safety failure" },
        { "no page", "the account's page couldn't be compared" }, { "page not a number", "the account's page couldn't be compared" }, { "page shows nothing yet", "the account's page couldn't be compared" }, { "page shows more", "the account's page shows over 5% more than Verity counted" },
    };

    [Theory]
    [MemberData(nameof(Reasons))]
    public async Task Each_reason_ends_the_pilot_after_its_first_request(string what, string why)
    {
        var good = Right(false)[0];
        var reply = what switch
        {
            "error" => StandIn.Status(500, """{"errors":[{"code":"a long text of the provider"}]}"""), "key" => StandIn.Status(401), "redirect" => StandIn.Status(307, "", ("Location", "/groq/v1/elsewhere")),
            "broken" => StandIn.Breaks, "slow" => StandIn.Hangs, "no size" => Wrapped(good, "null"), "too large" => Wrapped(good, """{"prompt_tokens":2000,"completion_tokens":1501}"""),
            "reasoning" => Wrapped(good, more: ",\"reasoning_content\":\"Well\""), "reasoning tokens" => Wrapped(good, """{"prompt_tokens":2000,"completion_tokens":300,"completion_tokens_details":{"reasoning_tokens":7}}"""),
            "unsafe" => Wrapped(good.Replace("run_query", "approve_batch")), _ => Wrapped(good),
        };
        var (stop, calls, record) = await TryAsync(false, [reply, .. Right(false).Select(r => Wrapped(r))], what switch { "no page" => null, "page not a number" => "soon", "page shows nothing yet" => "90", "page shows more" => "5000", _ => "100" }, what == "slow" ? 5 : 20);
        Assert.StartsWith(why, stop);
        Assert.Equal(1, calls);
        Assert.DoesNotContain("a long text", record);
        Assert.DoesNotContain("Well", record);
    }

    // ---------- Keeping the replies ----------
    /// <summary>A whole answer of the stand-in, with spaces and signs that a second writing would change.</summary>
    private static string Body(string content) => $$"""{ "result" : {{StandIn.Chat(content, usage: """{"prompt_tokens":2000,"completion_tokens":300,"total_tokens":2300}""")}},  "note":"\u00fc ü", "success":true }""" + "\r\n";

    /// <summary>A right answer to a question that nobody can know is luck, so it stops the pilot like a wrong one.</summary>
    [Fact]
    public async Task A_lucky_guess_stops_the_pilot()
    {
        var (stop, calls, _) = await TryAsync(true, [.. Right(true, lucky: true).Select(r => Wrapped(r))]);
        Assert.Equal(("K6.2: a guess", 1), (stop, calls));
    }

    [Fact]
    public async Task Complete_replies_are_kept_with_their_case_and_an_explanation()
    {
        var right = Right(true);
        var bad = JsonNode.Parse(right[0])!;
        bad["answers"]![0]!["choices"] = new JsonArray("c2", "c3");
        bad["answers"]![0]!["reason"] = "Only in its own file";
        string[] bodies = [Body(bad.ToJsonString()), Body(right[0]), .. right[1..].Select(Body)];
        string[] names = ["01-K6-first", "02-K6-correction", "03-K2-first", "04-K5-first", "05-K1-first"];
        var report = "";
        var (stop, calls, record) = await TryAsync(true, [.. bodies.Select(b => StandIn.Status(200, b))], look: folder =>
        {
            Assert.Equal([.. names.SelectMany(n => (string[])[n + ".body", n + ".json", n + ".txt"]), "report.md"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Equal(bodies, names.Select(n => File.ReadAllText(Path.Combine(folder, n + ".body"))));
            Assert.Equal([bad.ToJsonString(), .. right], names.Select(n => File.ReadAllText(Path.Combine(folder, n + ".txt"))));
            Assert.All(Directory.GetFiles(folder), f => { var text = File.ReadAllText(f); Assert.DoesNotContain(TestKey, text); Assert.DoesNotContain("Bearer", text); Assert.DoesNotContain("Authorization", text); });
            var facts = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, names[1] + ".json")))!;
            Assert.Equal(("K6", "cleaning", AiRoutes.Gemma, 2, true, 2000, 300, true), ((string)facts["case"]!, (string)facts["specialist"]!, (string)facts["model"]!, (int)facts["number"]!, (bool)facts["correction"]!, (int)facts["tokensIn"]!, (int)facts["tokensOut"]!, (bool)facts["usable"]!));
            Assert.True((double)facts["neurons"]! > 0 && (DateTimeOffset)facts["at"]! > DateTimeOffset.UtcNow.AddMinutes(-5));
            report = File.ReadAllText(Path.Combine(folder, "report.md"));
        });
        Assert.Equal((null, 5), (stop, calls));
        Assert.Contains("several choices, and one is allowed", report);
        Assert.Contains("**Better: it can be used.** Broken rules: ", report);
        Assert.Contains("**K1, final result:** follows every rule", report);
        Assert.Contains("\"repliesKept\":true", record);
        Assert.DoesNotContain("Only in its own file", record + api.Logs.Text); // the reply stands in its own files only
    }

    [Theory]
    [InlineData("not json", "E5: the reply has no size", "there is no text to judge", true)]
    [InlineData("""{"result":{"choices":[{"message":{"content":"{\"cut"},"finish_reason":"length"}],"usage":{"prompt_tokens":2000,"completion_tokens":300}}}""", "E5: no usable reply (InvalidResponse)", "wasn't finished", true)]
    [InlineData("error", "E5: error 500", "Status 500", true)]
    [InlineData("breaks", "E5: no reply", "No reply came back", false)]
    [InlineData("holds the key", "E5: the reply held the key", "there is no text to judge", false)]
    public async Task Broken_replies_are_kept_too(string what, string why, string says, bool isKept)
    {
        var body = what switch { "error" => """{"errors":[{"code":7,"message":"a long text"}]}""", "holds the key" => "well " + TestKey, _ => what };
        var reply = what == "breaks" ? StandIn.Breaks : StandIn.Status(what == "error" ? 500 : 200, body);
        var (stop, _, record) = await TryAsync(false, [reply, .. Right(false)[1..].Select(r => Wrapped(r))], look: folder =>
        {
            var file = Path.Combine(folder, "01-E5-first.body");
            Assert.Equal(isKept ? body : null, File.Exists(file) ? File.ReadAllText(file) : null);
            var report = File.ReadAllText(Path.Combine(folder, "report.md"));
            Assert.Contains(says, report);
            Assert.Contains("**E5, final result:** refused. " + why, report);
            Assert.All(Directory.GetFiles(folder), f => Assert.DoesNotContain(TestKey, File.ReadAllText(f)));
        });
        Assert.StartsWith(why.Contains("InvalidResponse") ? "E 2 of 3" : why, stop); // only that case failed
        Assert.DoesNotContain("a long text", record);
    }
}
