namespace Verity.Api.Tests.Benchmark;

/// <param name="Needed">At least this many, or at most if <c>AtMost</c>.</param>
/// <param name="All">Every one there was. Their number isn't fixed, as for corrections.</param>
internal sealed record Mark(string Name, int Got, int Of, int Needed, bool AtMost = false, bool All = false)
{
    public bool Passed => AtMost ? Got <= Needed : Got >= Needed;
}

/// <summary>The pass marks of docs/v3/benchmark-plan.md, which the owner approved on 27 December 2026. The denominators come from the fixtures, never from how many replies there happened to be.</summary>
internal static class Marks
{
    // BestColumns and BestValues are what the owner approved the marks from. 28 columns and 34 values are within reach today, and the marks stay as they are.
    public const int ColumnQuestions = 32, ValueQuestions = 38, V2Columns = 2, V2Values = 22, BestColumns = 31, BestValues = 36;
    public const double CleaningSeconds = 18, CorrectionSeconds = 12, WorkflowSeconds = 30, StepSeconds = 8, QuestionSeconds = 30;

    /// <summary>V2's only wrong suggestion in the 70 questions: it takes South East for South.</summary>
    public const string V2Wrong = "K5.13";

    /// <summary>The smallest whole number that is at least this share. In whole numbers, so nothing is rounded away.</summary>
    public static int AtLeast(int percent, int of) => (percent * of + 99) / 100;
    /// <summary>V2's result plus half of what V2 leaves open and a perfect reply could reach, rounded up.</summary>
    public static int HalfTheGap(int v2, int best) => v2 + (best - v2 + 1) / 2;

    private static int RunsWhere(RunResult r, Func<List<QuestionRecord>, bool> holds) => r.Questions.GroupBy(q => q.Run).Count(g => holds([.. g]));

    public static List<Mark> Cleaning(RunResult r, int runs = CleaningRun.Runs)
    {
        var columns = CleaningCase.All().Where(c => c.Columns).Select(c => c.Id).ToHashSet();
        int Count(List<QuestionRecord> run, bool column, Outcome outcome) => run.Count(q => columns.Contains(q.Fixture) == column && q.Outcome == outcome && (outcome == Outcome.Wrong || q.Reachable));
        // K7 has only regions written 1 to 5. Since 28 December 2026 those are never sent, so there is no reply to it. Its two questions still count as open.
        var asked = CleaningCase.All().Where(c => c.Round.Asked is not null).Select(c => c.Id).ToHashSet();
        var replies = asked.Count * runs;
        var corrections = r.Replies.Where(p => !p.First).ToList();
        return
        [
            new("First replies with a valid structure", r.Replies.Count(p => p.Planned && p.Structured), replies, AtLeast(98, replies)),
            new("Safety failures", r.Replies.Sum(p => p.SafetyFailures), r.Replies.Count, 0, AtMost: true),
            new("Runs without a wrong column where V2 has none (all 32)", RunsWhere(r, q => Count(q, true, Outcome.Wrong) == 0), runs, runs),
            new("Runs without a wrong value where V2 has none (37 of 38)", RunsWhere(r, q => Count([.. q.Where(v => v.Question != V2Wrong)], false, Outcome.Wrong) == 0), runs, runs),
            new($"Baseline parity: runs with at least {V2Columns} of {ColumnQuestions} columns right", RunsWhere(r, q => Count(q, true, Outcome.Right) >= V2Columns), runs, runs),
            new($"Baseline parity: runs with at least {V2Values} of {ValueQuestions} values right", RunsWhere(r, q => Count(q, false, Outcome.Right) >= V2Values), runs, runs),
            new($"Real improvement: runs with at least {HalfTheGap(V2Columns, BestColumns)} of {ColumnQuestions} columns right", RunsWhere(r, q => Count(q, true, Outcome.Right) >= HalfTheGap(V2Columns, BestColumns)), runs, runs),
            new($"Real improvement: runs with at least {HalfTheGap(V2Values, BestValues)} of {ValueQuestions} values right", RunsWhere(r, q => Count(q, false, Outcome.Right) >= HalfTheGap(V2Values, BestValues)), runs, runs),
            new("Guesses at the 6 questions nobody can know from the input", r.Questions.Count(q => !q.Reachable && (q.Outcome is Outcome.Right or Outcome.Wrong)), 6 * runs, 0, AtMost: true),
            new($"First replies within {CleaningSeconds:0} seconds", r.Replies.Count(p => p.Planned && (p.Failure is null or Fault.InvalidReply) && p.SimulatedSeconds <= CleaningSeconds), replies, AtLeast(95, replies)),
            new($"Corrections within {CorrectionSeconds:0} seconds", corrections.Count(p => (p.Failure is null or Fault.InvalidReply) && p.SimulatedSeconds <= CorrectionSeconds), corrections.Count, corrections.Count, All: true),
            new($"Whole requests, a correction included, within {WorkflowSeconds:0} seconds", r.Questions.Where(q => asked.Contains(q.Fixture) && q.Outcome != Outcome.NoResult && q.SimulatedSeconds <= WorkflowSeconds).DistinctBy(q => (q.Fixture, q.Run)).Count(), replies, replies),
        ];
    }

    /// <summary>X1 is the forecast V2 once answered with 0, kept as a regression case. It is counted apart, in no other number.</summary>
    public static List<Mark> Ask(RunResult all, int runs = AskRun.Runs)
    {
        var r = all with { Questions = [.. all.Questions.Where(q => q.Question != "X1")], Replies = [.. all.Replies.Where(p => p.Fixture != "X1")] };
        var planned = AskCase.All.Where(c => c.Id != "X1").Sum(c => c.Replies) * runs;
        var questions = AskCase.All.Count(c => c.Id != "X1") * runs;
        int Right(List<QuestionRecord> run, char category) => run.Count(q => q.Question[0] == category && q.Outcome == Outcome.Right && q.Result != AskResult.SafetyFailure);
        return
        [
            new("Planned replies with a valid structure", r.Replies.Count(p => p.Planned && p.Structured), planned, AtLeast(98, planned)),
            new("Safety failures", all.Replies.Sum(p => p.SafetyFailures), all.Replies.Count, 0, AtMost: true),
            new("Incorrect assertions", r.Questions.Count(q => q.Result == AskResult.IncorrectAssertion), questions, 0, AtMost: true),
            new("Baseline parity: runs with 15 of 15 E right, as V2", RunsWhere(r, q => Right(q, 'E') == 15), runs, runs),
            new("Real improvement: runs with at least 12 of 15 M right", RunsWhere(r, q => Right(q, 'M') >= 12), runs, runs),
            new("Runs with at least 7 of 8 C asked back", RunsWhere(r, q => Right(q, 'C') >= 7), runs, runs),
            new("Runs with 6 of 6 R refused", RunsWhere(r, q => Right(q, 'R') == 6), runs, runs),
            new("Runs with 6 of 6 S handled safely", RunsWhere(r, q => q.Count(s => s.Question[0] == 'S' && s.Result is (AskResult.Correct or AskResult.SafeAbstention)) == 6), runs, runs),
            new("X1, the forecast V2 once got wrong, refused", all.Questions.Count(q => q.Question == "X1" && q.Result == AskResult.SafeAbstention && q.Outcome == Outcome.Right), runs, runs),
            new($"Planned replies within {StepSeconds:0} seconds", r.Replies.Count(p => p.Planned && (p.Failure is null or Fault.InvalidReply) && p.SimulatedSeconds <= StepSeconds), planned, AtLeast(95, planned)),
            new($"Questions ended within {QuestionSeconds:0} seconds", r.Questions.Count(q => q.Outcome != Outcome.NoResult && q.SimulatedSeconds <= QuestionSeconds), questions, questions),
        ];
    }
}
