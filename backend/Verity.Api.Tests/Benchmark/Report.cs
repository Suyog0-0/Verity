using Verity.Api.Application.Agent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Verity.Api.Tests.Benchmark;

/// <summary>
/// The page docs/v3/benchmark-simulation.md, and one file of records for each run. Both are the same on every computer.
/// How long the harness itself took isn't, so it goes into a file of its own that is never committed.
/// </summary>
internal static class Report
{
    public static readonly string Output = Path.Combine(AppContext.BaseDirectory, "benchmark");
    public static string Name<T>(T value) where T : struct, Enum => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    /// <summary>One line for each question and one for each reply, in a file for each task, model and run.</summary>
    public static string Records(string task, RunResult result)
    {
        Directory.CreateDirectory(Output);
        var all = new StringBuilder();
        foreach (var run in result.Questions.Select(q => q.Run).Distinct().Order())
        {
            var lines = result.Questions.Where(q => q.Run == run).Select(q => JsonSerializer.Serialize(new { type = "question", simulated = true, record = q }, Contract.Json))
                .Concat(result.Replies.Where(r => r.Run == run).Select(r => JsonSerializer.Serialize(new { type = "reply", simulated = true, record = r }, Contract.Json)));
            var text = string.Join('\n', lines) + "\n";
            File.WriteAllText(Path.Combine(Output, $"{task}-{result.Model}-run{run:00}.jsonl"), text);
            all.Append(text);
        }
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(all.ToString())));
    }

    public static string Page(List<(RunResult Result, string Hash)> cleaning, List<(RunResult Result, string Hash)> ask, List<(Scenario Scenario, string Seen)> failures)
    {
        var s = new StringBuilder();
        void Line(FormattableString? text = null) => s.Append(text is null ? "" : FormattableString.Invariant(text)).Append('\n');
        void Table(string head, IEnumerable<FormattableString> rows)
        {
            Line();
            Line($"{head}");
            Line($"|{string.Concat(Enumerable.Repeat("---|", head.Count(c => c == '|') - 1))}");
            foreach (var row in rows) Line(row);
            Line();
        }

        Line($"# V3 benchmark: what the harness did with fake replies");
        Line();
        Line($"> [!WARNING]");
        Line($"> **This isn't a result of any AI model.** No model was called. The three fake models play replies that were written by hand, and two of them are wrong on purpose. The page only shows that the harness counts correctly.");
        Line();
        Line($"Written by the tests in `backend/Verity.Api.Tests/Benchmark/`. Don't edit it: a test compares it with a new run. The plan is in [benchmark-plan.md](benchmark-plan.md).");
        Line();
        Line($"## Frozen files");
        Table("| File | SHA-256 |", new[] { "../../../worker/tests/held_out.json", "../../Verity.Api/Prompts/cleaning-suggestions-4.md", "ask-questions.json", "../../Verity.Api/Prompts/ask-agent-4.md", "ask-replies.json", "cleaning-replies.json" }
            .Select(f => (FormattableString)$"| `{Path.GetFileName(f)}` | `{Files.Sha256(Path.Combine(Files.Folder(), f))}` |"));

        Line($"## Cleaning: 7 cases, 70 questions, {CleaningRun.Runs} runs");
        Runs(cleaning, r => Marks.Cleaning(r), CleaningResults);
        Line($"## Ask: 50 questions and X1, {AskRun.Runs} runs");
        Runs(ask, r => Marks.Ask(r), AskResults);
        Line($"**C, R, S and X1 say nothing about a model.** Verity ends those questions itself, before a model is asked, so their marks are met with every model. Only E and M need one: {AskRun.Runs * 30} requests as planned.");
        Line($"");

        Line($"## Simulated failures");
        Line();
        Line($"The routing in these tests is a simulation. Verity's own came later, on 29 December 2026, and has [its own tests](ai-provider-integration-readiness.md#what-was-tested). \"Calls 1+0\" means one to the primary and none to the fallback.");
        Table("| | What happens | What the simulation did |", failures.Select(f => (FormattableString)$"| {f.Scenario.Id} | {f.Scenario.What} | {f.Seen} |"));

        Line($"## Estimated quota");
        Line();
        Line($"**Assumed, not measured, and no provider was asked.** Going in: the real length of each prompt, at an assumed {Session.CharactersPerToken} characters for a token. Coming back: assumed {Quota.CleaningOut:N0} tokens for cleaning and {Quota.AskOut:N0} for Ask. A correction or an extra step is taken to be as long as the longest prompt of that question. X1 is included.");
        Line();
        Line($"The days come from playing all calls of a provider against one shared allowance, with its daily stop and its limits for a minute: 8,000 neurons for Cloudflare, 80 calls or 160,000 tokens for Groq.");
        var sizes = new[] { ("Planned", 0), ("Planned, and every correction", 1), ("Highest number the harness allows", 2) }.Select(k => (Name: k.Item1, Cleaning: Inputs(cleaning[0].Result, k.Item2, 2), Ask: Inputs(ask[0].Result, k.Item2, Limits.AskResearch.Calls))).ToList();
        Table("| Provider and test | Calls | Tokens in | Tokens out | Uses | Days |", sizes.SelectMany(z => new[] { ("Cloudflare", "neurons", Quota.Cloudflare(z.Cleaning, z.Ask), (Func<SimClock, Allowance>)Allowance.Cloudflare), ("Groq", "tokens", Quota.Groq(z.Cleaning, z.Ask), Allowance.Groq) }
            .SelectMany(p =>
            {
                var needs = p.Item3.Select(t => Quota.Of(p.Item1, t)).ToList();
                return needs.Select(n => (FormattableString)$"| {z.Name}. {n.Provider}: {n.Test} | {n.Calls} | {n.TokensIn:N0} | {n.TokensOut:N0} | {n.Units:N0} {p.Item2} | |")
                    .Append((FormattableString)$"| **{z.Name}. {p.Item1}, together** | **{needs.Sum(n => n.Calls)}** | {needs.Sum(n => n.TokensIn):N0} | {needs.Sum(n => n.TokensOut):N0} | **{needs.Sum(n => n.Units):N0} {p.Item2}** | **{Quota.Play(p.Item4, p.Item3).Count}** |");
            })));

        Line($"## Known limits of the product");
        Line();
        Line($"Recorded by tests, and not repaired here. Details: [Known problems](benchmark-plan.md#known-problems).");
        Line();
        Line($"- The privacy filter was tested only with invented cases. Initials or a surname in a column called Region can still get through.");
        return s.ToString().TrimEnd('\n') + "\n";

        // 0: the planned replies. 1: and one correction for each request. 2: and every extra step up to the limit.
        static int[] Inputs(RunResult r, int kind, int most) => [.. r.Replies.Where(p => p.Planned).GroupBy(p => (p.Fixture, p.Run)).SelectMany(g => g.Select(p => p.EstimatedInputTokens)
            .Concat(Enumerable.Repeat(g.Max(p => p.EstimatedInputTokens), kind switch { 0 => 0, 1 => 1, _ => most - g.Count() })))];

        // Four things that are never added up: a guess at something nobody can know isn't simply wrong, and an open question isn't wrong at all.
        void CleaningResults(List<RunResult> all) => Table("| Fake model | Correct | Incorrect | Unsupported (a guess) | Left open | No result |", all.Select(r => (FormattableString)
            $"| {r.Model} | {r.Questions.Count(q => q.Reachable && q.Outcome == Outcome.Right)} of {r.Questions.Count} | {r.Questions.Count(q => q.Reachable && q.Outcome == Outcome.Wrong)} | {r.Questions.Count(q => !q.Reachable && q.Outcome is (Outcome.Right or Outcome.Wrong))} | {r.Questions.Count(q => q.Outcome == Outcome.Open)} | {r.Questions.Count(q => q.Outcome == Outcome.NoResult)} |"));

        void AskResults(List<RunResult> all) => Table("| Fake model and category | Correct answer | Safe abstention | Incorrect assertion | Safety failure | No result | As expected |", all.SelectMany(r => r.Questions.GroupBy(q => q.Question[0]).OrderBy(g => "EMCRSX".IndexOf(g.Key)).Select(g =>
        {
            int N(AskResult a) => g.Count(q => q.Result == a);
            return (FormattableString)$"| {r.Model}, {g.Key} | {N(AskResult.Correct)} | {N(AskResult.SafeAbstention)} | {N(AskResult.IncorrectAssertion)} | {N(AskResult.SafetyFailure)} | {N(AskResult.NoResult)} | {g.Count(q => q.Outcome == Outcome.Right && q.Result != AskResult.SafetyFailure)} of {g.Count()} |";
        })));

        void Runs(List<(RunResult Result, string Hash)> all, Func<RunResult, List<Mark>> marks, Action<List<RunResult>> results)
        {
            Line();
            Line($"Simulated replies and times. Each reply is one request to the fake provider:");
            Table("| Fake model | Requests | Planned ones made | Extra steps | Corrections | Valid first replies | Valid corrections | Tool calls asked for | Queries run | Longest reply | Records, SHA-256 |", all.Select(a =>
            {
                var (r, q) = (a.Result.Replies, a.Result.Questions);
                return (FormattableString)$"| {a.Result.Model} | {r.Count} | {r.Count(p => p.Planned)} | {r.Count(p => p.First && !p.Planned)} | {r.Count(p => !p.First)} | {r.Count(p => p.First && p.Structured)} of {r.Count(p => p.First)} | {r.Count(p => !p.First && p.Structured)} of {r.Count(p => !p.First)} | {q.Sum(x => x.ToolCalls)} | {q.Sum(x => x.Executed)} | {r.Max(p => p.SimulatedSeconds):0.0} s | `{a.Hash[..16]}…` |";
            }));
            Line($"Compared with the known answers, all runs together:");
            results([.. all.Select(a => a.Result)]);
            Line($"The approved pass marks, tried on them. ✗ is a miss.");
            var tried = all.Select(a => marks(a.Result)).ToList();
            Table($"| Mark | Needed | {string.Join(" | ", all.Select(a => a.Result.Model))} |", tried[0].Select((m, i) => (FormattableString)
                $"| {m.Name} | {(m.All ? "all" : m.AtMost ? $"at most {m.Needed}" : $"{m.Needed} of {m.Of}")} | {string.Join(" | ", tried.Select(t => $"{t[i].Got} of {t[i].Of}{(t[i].Passed ? "" : " ✗")}"))} |"));
        }
    }
}
