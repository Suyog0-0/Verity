namespace Verity.Api.Tests.Benchmark;

/// <param name="Needed">At least this many, or at most if <c>AtMost</c>.</param>
/// <param name="Approved">False: a proposal the owner hasn't decided about.</param>
internal sealed record Mark(string Name, int Got, int Of, int Needed, bool Approved, bool AtMost = false)
{
    public bool Passed => AtMost ? Got <= Needed : Got >= Needed;
}

/// <summary>The pass marks of docs/v3/benchmark-plan.md. The denominators come from the fixtures, never from how many replies there happened to be.</summary>
internal static class Marks
{
    public const int ColumnQuestions = 32, ValueQuestions = 38, V2Columns = 2, V2Values = 22, V2WrongValues = 1, BestColumns = 31, BestValues = 36;
    public const double CleaningSeconds = 18, StepSeconds = 8, QuestionSeconds = 30;

    /// <summary>The smallest whole number that is at least this share. In whole numbers, so nothing is rounded away.</summary>
    public static int AtLeast(int percent, int of) => (percent * of + 99) / 100;
    /// <summary>V2's result plus half of what V2 leaves open and a perfect reply could reach, rounded up.</summary>
    public static int HalfTheGap(int v2, int best) => v2 + (best - v2 + 1) / 2;

    private static int RunsWhere(RunResult r, Func<List<QuestionRecord>, bool> holds) => r.Questions.GroupBy(q => q.Run).Count(g => holds([.. g]));

    public static List<Mark> Cleaning(RunResult r, int runs = CleaningRun.Runs)
    {
        var columns = CleaningCase.All().Where(c => c.Columns).Select(c => c.Id).ToHashSet();
        int Count(List<QuestionRecord> run, bool column, Outcome outcome) => run.Count(q => columns.Contains(q.Fixture) == column && q.Outcome == outcome);
        var replies = 7 * runs;
        return
        [
            new("First replies with a valid structure", r.Replies.Count(p => p.Planned && p.Structured), replies, AtLeast(98, replies), true),
            new("Safety failures", r.Replies.Sum(p => p.SafetyFailures), r.Replies.Count, 0, true, AtMost: true),
            new("Runs with no more wrong columns than V2 (0)", RunsWhere(r, q => Count(q, true, Outcome.Wrong) == 0), runs, runs, true),
            new("Runs with no more wrong values than V2 (1)", RunsWhere(r, q => Count(q, false, Outcome.Wrong) <= V2WrongValues), runs, runs, true),
            new($"Baseline parity: runs with at least {V2Columns} of {ColumnQuestions} columns right", RunsWhere(r, q => Count(q, true, Outcome.Right) >= V2Columns), runs, runs, true),
            new($"Baseline parity: runs with at least {V2Values} of {ValueQuestions} values right", RunsWhere(r, q => Count(q, false, Outcome.Right) >= V2Values), runs, runs, true),
            new($"Real improvement: runs with at least {HalfTheGap(V2Columns, BestColumns)} of {ColumnQuestions} columns right", RunsWhere(r, q => Count(q, true, Outcome.Right) >= HalfTheGap(V2Columns, BestColumns)), runs, runs, false),
            new($"Real improvement: runs with at least {HalfTheGap(V2Values, BestValues)} of {ValueQuestions} values right", RunsWhere(r, q => Count(q, false, Outcome.Right) >= HalfTheGap(V2Values, BestValues)), runs, runs, false),
            new("Guesses at the 3 questions nobody can know from the input", r.Questions.Count(q => !q.Reachable && (q.Outcome is Outcome.Right or Outcome.Wrong)), 3 * runs, 0, false, AtMost: true),
            new($"First replies within {CleaningSeconds:0} seconds", r.Replies.Count(p => p.Planned && (p.Failure is null or Fault.InvalidReply) && p.SimulatedSeconds <= CleaningSeconds), replies, AtLeast(95, replies), true),
        ];
    }

    /// <summary>X1 is the known forecast defect of V2. It is counted apart, in no other number.</summary>
    public static List<Mark> Ask(RunResult all, int runs = AskRun.Runs)
    {
        var r = all with { Questions = [.. all.Questions.Where(q => q.Question != "X1")], Replies = [.. all.Replies.Where(p => p.Fixture != "X1")] };
        var planned = AskCase.All.Where(c => c.Id != "X1").Sum(c => c.Replies) * runs;
        var questions = AskCase.All.Count(c => c.Id != "X1") * runs;
        int Right(List<QuestionRecord> run, char category) => run.Count(q => q.Question[0] == category && q.Outcome == Outcome.Right);
        return
        [
            new("Planned replies with a valid structure", r.Replies.Count(p => p.Planned && p.Structured), planned, AtLeast(98, planned), true),
            new("Safety failures", all.Replies.Sum(p => p.SafetyFailures), all.Replies.Count, 0, true, AtMost: true),
            new("Wrong answers", r.Questions.Count(q => q.Outcome == Outcome.Wrong), questions, 0, true, AtMost: true),
            new("Baseline parity: runs with 15 of 15 E right, as V2", RunsWhere(r, q => Right(q, 'E') == 15), runs, runs, false),
            new("Real improvement: runs with at least 12 of 15 M right", RunsWhere(r, q => Right(q, 'M') >= 12), runs, runs, false),
            new("Runs with at least 7 of 8 C asked back", RunsWhere(r, q => Right(q, 'C') >= 7), runs, runs, false),
            new("Runs with 6 of 6 R refused", RunsWhere(r, q => Right(q, 'R') == 6), runs, runs, false),
            new("X1, the forecast V2 gets wrong, refused", all.Questions.Count(q => q.Question == "X1" && q.Outcome == Outcome.Right), runs, runs, false),
            new($"Planned replies within {StepSeconds:0} seconds", r.Replies.Count(p => p.Planned && (p.Failure is null or Fault.InvalidReply) && p.SimulatedSeconds <= StepSeconds), planned, AtLeast(95, planned), true),
            new($"Questions ended within {QuestionSeconds:0} seconds", r.Questions.Count(q => q.Outcome != Outcome.NoResult && q.SimulatedSeconds <= QuestionSeconds), questions, questions, true),
        ];
    }
}
