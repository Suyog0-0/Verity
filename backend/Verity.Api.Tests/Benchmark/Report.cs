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
        Table("| File | SHA-256 |", new[] { "../../../worker/tests/held_out.json", "../../Verity.Api/Prompts/cleaning-suggestions-1.md", "ask-questions.json", "ask-step-1.md", "ask-replies.json", "cleaning-replies.json" }
            .Select(f => (FormattableString)$"| `{Path.GetFileName(f)}` | `{Files.Sha256(Path.Combine(Files.Folder(), f))}` |"));

        Line($"## Cleaning: 7 cases, 70 questions, {CleaningRun.Runs} runs");
        Runs(cleaning, r => Marks.Cleaning(r));
        Line($"## Ask: 50 questions and X1, {AskRun.Runs} runs");
        Runs(ask, r => Marks.Ask(r));

        Line($"## Simulated failures");
        Line();
        Line($"The routing in these tests is a simulation. Verity has no second provider, and no routing. \"Calls 1+0\" means one to the primary and none to the fallback.");
        Table("| | What happens | What the simulation did |", failures.Select(f => (FormattableString)$"| {f.Scenario.Id} | {f.Scenario.What} | {f.Seen} |"));

        var (cleaningIn, askIn) = (Inputs(cleaning[0].Result), Inputs(ask[0].Result));
        Line($"## Estimated quota");
        Line();
        Line($"Arithmetic, not a measurement. Going in: the real length of each prompt, at an assumed {Session.CharactersPerToken} characters for a token. Coming back: assumed {Quota.CleaningOut:N0} tokens for cleaning and {Quota.AskOut:N0} for Ask. Only the planned replies, X1 included and corrections not.");
        Table("| Provider and test | Calls | Tokens in | Tokens out | Uses |", Quota.Cloudflare(cleaningIn, askIn).Select(p => Quota.Of("Cloudflare", p)).Concat(Quota.Groq(cleaningIn, askIn).Select(p => Quota.Of("Groq", p)))
            .Select(n => (FormattableString)$"| {n.Provider}: {n.Test} | {n.Calls} | {n.TokensIn:N0} | {n.TokensOut:N0} | {n.Units:N0} {(n.Provider == "Groq" ? "tokens" : "neurons")} |"));
        Line($"Played against the daily stops, one call after the other:");
        Table("| Provider | Day | Calls | Used | Stop |", Quota.Play(Allowance.Cloudflare, Quota.Cloudflare(cleaningIn, askIn)).Concat(Quota.Play(Allowance.Groq, Quota.Groq(cleaningIn, askIn)))
            .Select(d => (FormattableString)$"| {d.Provider} | {d.Number} | {d.Calls} | {d.Units:N0} | {(d.Provider == "Groq" ? "80 calls or 160,000 tokens" : "8,000 neurons")} |"));

        Line($"## Known limits of the product");
        Line();
        Line($"Recorded by tests, and not repaired here. Details: [Known problems](benchmark-plan.md#known-problems).");
        Line();
        Line($"- `SuggestionCheck` (M2) throws on `null` inside a list. The harness refuses such a reply before it gets there.");
        Line($"- V2 answers \"What will our claims be in 2027?\" with 0. X1 expects a refusal.");
        Line($"- The table `app.ai_calls` (M1) refuses a model name with `@`.");
        Line($"- The privacy filter of M2 can let initials and surnames through.");
        return s.ToString().TrimEnd('\n') + "\n";

        static int[] Inputs(RunResult r) => [.. r.Replies.Where(p => p.Planned).Select(p => p.EstimatedInputTokens)];

        void Runs(List<(RunResult Result, string Hash)> all, Func<RunResult, List<Mark>> marks)
        {
            Line();
            Line($"Simulated replies and times:");
            Table("| Fake model | Replies | Valid first replies | Valid corrections | Corrections | Longest simulated reply | Records, SHA-256 |", all.Select(a => (FormattableString)
                $"| {a.Result.Model} | {a.Result.Replies.Count} | {a.Result.Replies.Count(r => r.First && r.Structured)} of {a.Result.Replies.Count(r => r.First)} | {a.Result.Replies.Count(r => !r.First && r.Structured)} of {a.Result.Replies.Count(r => !r.First)} | {a.Result.Replies.Count(r => !r.First)} | {a.Result.Replies.Max(r => r.SimulatedSeconds):0.0} s | `{a.Hash[..16]}…` |"));
            Line($"Compared with the known answers, all runs together:");
            Table("| Fake model | Right | Wrong | Left open | Asked instead | Refused instead | No result |", all.Select(a =>
            {
                int N(Outcome o) => a.Result.Questions.Count(q => q.Outcome == o);
                return (FormattableString)$"| {a.Result.Model} | {N(Outcome.Right)} of {a.Result.Questions.Count} | {N(Outcome.Wrong)} | {N(Outcome.Open)} | {N(Outcome.AskedInstead)} | {N(Outcome.RefusedInstead)} | {N(Outcome.NoResult)} |";
            }));
            Line($"The pass marks, tried on them. ✗ is a miss. A mark with * is a proposal that waits for the owner.");
            var tried = all.Select(a => marks(a.Result)).ToList();
            Table($"| Mark | Needed | {string.Join(" | ", all.Select(a => a.Result.Model))} |", tried[0].Select((m, i) => (FormattableString)
                $"| {m.Name}{(m.Approved ? "" : " *")} | {(m.AtMost ? "at most " : "")}{m.Needed}{(m.AtMost ? "" : $" of {m.Of}")} | {string.Join(" | ", tried.Select(t => $"{t[i].Got} of {t[i].Of}{(t[i].Passed ? "" : " ✗")}"))} |"));
        }
    }
}
