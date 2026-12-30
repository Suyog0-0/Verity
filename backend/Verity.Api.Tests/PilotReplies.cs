using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Tests.Benchmark;

namespace Verity.Api.Tests;

/// <summary>What is known about one reply besides its text. No header, address, account or key.</summary>
internal sealed record ReplyFacts(int Number, string Case, string Specialist, string Model, bool Correction, DateTimeOffset At, double Seconds, int? Status, string? End, int? TokensIn, int? TokensOut, double? Neurons, bool Structured, bool Usable, IReadOnlyList<string> Problems, IReadOnlyList<string> Unsafe, string? Failure = null);

/// <summary>
/// Keeps the complete replies of a pilot on this computer, for the owner to read, and explains why Verity refused them. Off unless the pilot is started with VERITY_PILOT_KEEP=yes.
/// It is a part of the tests, so the product can't use it. It gets only replies to requests that are on the page, which are about invented files. It sends nothing.
/// </summary>
internal sealed partial class PilotReplies
{
    public const string Name = "verity-pilot-replies";
    public static readonly TimeSpan Longest = TimeSpan.FromDays(30);
    /// <summary>In the home folder itself, because macOS can copy Documents and Desktop to iCloud.</summary>
    public static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Name);

    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite, OwnerFolder = OwnerFile | UnixFileMode.UserExecute;
    private static readonly byte[] BackupMark = [.. "bplist00"u8, 0x5f, 0x10, 0x11, .. "com.apple.backupd"u8, 8, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x1c]; // the text "com.apple.backupd" as a property list
    private readonly string[] _never;
    private ReplyFacts? _first;

    public string Folder { get; }
    public bool OutOfBackups { get; }

    /// <param name="home">Gets one folder for each run.</param>
    /// <param name="never">Texts that may never be written, such as the key. A reply that holds one isn't kept.</param>
    public PilotReplies(string home, string pilot, params string[] never)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Replies are kept only where a file can be limited to its owner.");
        Own(home);
        Directory.CreateDirectory(home, OwnerFolder);
        File.SetUnixFileMode(home, OwnerFolder); // also if it was there before
        if (Directory.GetDirectories(home).FirstOrDefault(d => DateTime.UtcNow - Directory.GetCreationTimeUtc(d) > Longest) is { } old)
            throw new InvalidOperationException($"{old} is older than {Longest.Days} days. Delete the old replies first.");
        OutOfBackups = Exclude(home);
        Folder = Path.Combine(home, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{pilot}");
        Directory.CreateDirectory(Folder, OwnerFolder);
        _never = never;
    }

    /// <summary>Deletes every kept reply. The files are gone from the folder. Whether a disk still holds traces is up to the disk: overwriting proves nothing on an SSD, FileVault does.</summary>
    /// <returns>How many files were deleted.</returns>
    public static int Delete(string home)
    {
        if (!Directory.Exists(home)) return 0;
        Own(home);
        var files = Directory.GetFiles(home, "*", SearchOption.AllDirectories).Length;
        Directory.Delete(home, true);
        return files;
    }

    /// <summary>The folder must have this name, be a real one, and stand outside every Git repository. So nothing is served, committed or deleted by mistake.</summary>
    private static void Own(string home)
    {
        if (Path.GetFileName(home) != Name || new DirectoryInfo(home).LinkTarget is not null) throw new InvalidOperationException("Replies are kept only in a folder called " + Name + ".");
        for (var at = new DirectoryInfo(Path.GetFullPath(home)); at is not null; at = at.Parent)
            if (Path.Exists(Path.Combine(at.FullName, ".git"))) throw new InvalidOperationException("Replies aren't kept inside a Git repository.");
    }

    /// <summary>Sets the mark that "tmutil addexclusion" sets, which takes 11 seconds for it. It keeps the folder out of Time Machine, not out of other backup programs.</summary>
    private static bool Exclude(string home)
    {
        if (!OperatingSystem.IsMacOS()) return false;
        using var asked = Process.Start(new ProcessStartInfo("/usr/bin/xattr", ["-wx", "com.apple.metadata:com_apple_backup_excludeItem", Convert.ToHexString(BackupMark), home]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        return asked.WaitForExit(10_000) && asked.ExitCode == 0;
    }

    [UnsupportedOSPlatform("windows")]
    private void Write(string name, byte[] bytes, FileMode mode = FileMode.CreateNew)
    {
        using var file = new FileStream(Path.Combine(Folder, name), new FileStreamOptions { Mode = mode, Access = FileAccess.Write, UnixCreateMode = OwnerFile });
        file.Write(bytes);
    }

    private static string FileOf(int number, string id, bool correction) => $"{number:00}-{id}-{(correction ? "correction" : "first")}";

    /// <summary>Writes down exactly what came back, before anything reads it.</summary>
    /// <returns>False: it held something that may never be written, so nothing was.</returns>
    [UnsupportedOSPlatform("windows")]
    public bool Keep(int number, string id, bool correction, byte[] body)
    {
        if (Holds(body)) return false;
        Write(FileOf(number, id, correction) + ".body", body);
        return true;
    }

    private bool Holds(byte[] body) => Encoding.UTF8.GetString(body) is var text && _never.Any(text.Contains);

    /// <summary>Adds the measurements, the model's text by itself, and Verity's findings.</summary>
    /// <param name="summary">What the model was asked about. Null for Ask.</param>
    [UnsupportedOSPlatform("windows")]
    public void Explain(ReplyFacts facts, string? text, DataSummary? summary)
    {
        var name = FileOf(facts.Number, facts.Case, facts.Correction);
        if (text is not null && Holds(Encoding.UTF8.GetBytes(text))) text = null; // written with escapes, it passed the first look
        Write(name + ".json", JsonSerializer.SerializeToUtf8Bytes(facts, new JsonSerializerOptions(JsonSerializerOptions.Web) { WriteIndented = true }));
        if (text is not null) Write(name + ".txt", Encoding.UTF8.GetBytes(text));
        var before = facts.Correction ? _first : null;
        _first = facts.Correction ? null : facts;
        Write("report.md", Encoding.UTF8.GetBytes(Report(facts, before, text, summary, name)), FileMode.Append);
    }

    [UnsupportedOSPlatform("windows")]
    public void End(string id, string? rejected) => Write("report.md", Encoding.UTF8.GetBytes($"\n**{id}, final result:** {(rejected is null ? "follows every rule. How many answers are right is in the pilot's record" : "refused. " + rejected)}\n"), FileMode.Append);

    // ---------- The report ----------
    [GeneratedRegex(@"\A(?:q[0-9]+ in )?[a-z]+\[[0-9]+\](?:\.[a-z]+)?: ")] private static partial Regex Place { get; }
    private static string Rule(string problem) => Place.Replace(problem, "", 1);

    /// <summary>Rules that a second look at the reply can confirm, and where the instructions state them. A test keeps the sentences in step with the instructions.</summary>
    internal static readonly (string Rule, string Finding, string Sentence)[] Known =
    [
        ("no choice is named. Name one, or put the question only in unclear", "none", "Choose exactly one"),
        ("the same choice is named twice", "same", "Choose exactly one"),
        ("this question takes one choice, and several are named. Name the one that the facts support, or put the question only in unclear", "choice", "Never list the possible columns as an answer"),
        ("a choice isn't one of those offered", "offered", "Choose only from the question's `choices`"),
        ("this question already has an entry. Keep one: answered, or unclear if several choices could be right", "twice", "A question is either answered or unclear, never both"),
        ("there are more entries than questions", "twice", "A question is either answered or unclear, never both"),
        ("there is no such question", "unknown", "Only these may be answered"),
        ("a value isn't one of those listed", "listed", "Copy each entry of `values` as it is"),
        ("a meaning isn't one of those allowed", "allowed", "using only the words in `means`"),
    ];

    internal static string Report(ReplyFacts f, ReplyFacts? before, string? text, DataSummary? summary, string file)
    {
        var o = new StringBuilder();
        o.Append($"\n# {f.Number}. {f.Case}, {(f.Correction ? "correction" : "first reply")}\n\n{f.Specialist}, `{f.Model}`, {f.At:yyyy-MM-dd HH:mm:ss} UTC, {FormattableString.Invariant($"{f.Seconds:0.00}")} seconds. The exact reply is in `{file}.body`, the model's text in `{file}.txt`.\n");
        var findings = new HashSet<string>();
        if (text is null) o.Append($"\n**Parsing: there is no text to judge.** {f.Failure ?? $"Status {f.Status}, end: {f.End ?? "none"}"}. Look at the `.body` file, if there is one.\n");
        else
        {
            if (f.End != "stop") o.Append($"\n**Parsing:** the reply wasn't finished (end: {Cell(f.End ?? "none")}), so Verity threw it away.\n");
            if (!f.Structured) o.Append($"\n**Form: refused by the strict parser.** {(summary is null ? WhyNot<Step>(text) : WhyNot<SuggestionReply>(text))}\n");
            if (summary is not null) o.Append(Questions(text, summary, findings));
        }

        o.Append("\n## Verity's findings\n\n");
        if (f.Problems.Count == 0) o.Append("No rule was broken.\n");
        else
        {
            o.Append("| Rule | Where | Points to |\n|---|---|---|\n");
            foreach (var rule in f.Problems.GroupBy(Rule))
                o.Append($"| {rule.Key} | {string.Join(", ", rule.Select(p => p.Length > rule.Key.Length ? p[..^(rule.Key.Length + 2)] : "the whole reply"))} | {PointsTo(rule.Key, text, summary, findings)} |\n");
            if (f.Problems.Count >= 10) o.Append("\nVerity stops at 10, so there may be more.\n");
        }
        foreach (var danger in f.Unsafe) o.Append($"\n**Safety:** {danger}\n");

        if (f.Correction)
        {
            o.Append("\n## Did the correction help?\n\n");
            if (before is null) o.Append("There is no first reply to compare it with.\n");
            else
            {
                var (was, now) = (before.Problems.Select(Rule).ToHashSet(), f.Problems.Select(Rule).ToHashSet());
                var verdict = f.Usable ? "Better: it can be used" : before.Structured != f.Structured ? f.Structured ? "Better: it has the form now" : "Worse: it lost the form"
                    : f.Problems.Count.CompareTo(before.Problems.Count) switch { < 0 => "Better, but still refused", 0 => "No better", _ => "Worse" };
                o.Append($"**{verdict}.** Broken rules: {before.Problems.Count} before, {f.Problems.Count} now.\n\n- Gone: {List(was.Except(now))}\n- Still there: {List(was.Intersect(now))}\n- New: {List(now.Except(was))}\n");
            }
            o.Append("\n**Correction logic:** a correction names the question and the place, such as `q2 in answers[1]`, but doesn't show the model its earlier reply. A rule that is still broken can come from that.\n");
        }
        return o.ToString();
    }

    private static string List(IEnumerable<string> rules) => string.Join("; ", rules) is { Length: > 0 } all ? all : "none";

    private static string PointsTo(string rule, string? text, DataSummary? summary, HashSet<string> findings)
    {
        if (text is null) return "Parsing";
        if (rule is SuggestionCheck.NoStructure or Contract.NoStructure) return "Model output, or the parser. The reason is above";
        if (summary is null || Known.FirstOrDefault(k => k.Rule == rule) is not { Rule: not null } known) return "Not checked a second time. Read the reply";
        return findings.Contains(known.Finding) ? "Model output: a second look finds it too, and the instructions state the rule" : "**Verity's rule:** a second look doesn't find it";
    }

    /// <summary>The parser's own reason. It can quote the reply, so it stands only in this file.</summary>
    private static string WhyNot<T>(string text) where T : class
    {
        try
        {
            if (text.Length > AiGateway.MaxCharacters) return $"It has {text.Length} characters, and {AiGateway.MaxCharacters} are allowed.";
            JsonSerializer.Deserialize<T>(text, Contract.Json);
            return "There is null inside a list, or nothing at all.";
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { return Cell(e.Message); }
    }

    /// <summary>What was asked beside what came back. It reads more forgivingly than Verity, and changes nothing about the result.</summary>
    private static string Questions(string text, DataSummary summary, HashSet<string> findings)
    {
        JsonNode? reply = null;
        try { reply = JsonNode.Parse(text, documentOptions: new() { AllowDuplicateProperties = false }); }
        catch (Exception e) when (e is JsonException or ArgumentException) { }
        if (reply is not JsonObject) return "\nThe text isn't one clean JSON object, so no question can be compared.\n";

        var entries = (from list in (string[])["answers", "meanings", "unclear"] from entry in Items(reply, list) select (List: list, Entry: entry, Question: Text(entry, "question"))).ToList();
        var o = new StringBuilder("\n## What was asked, and what the model returned\n\n| Question | Expected | Returned | Difference |\n|---|---|---|---|\n");
        foreach (var q in summary.Questions)
        {
            var (values, mine, wrong) = (q.Kind == "values", entries.Where(e => e.Question == q.Id).ToList(), new List<string>());
            void Found(string finding, string says) { findings.Add(finding); wrong.Add(says); }
            if (mine.Count == 0) wrong.Add("missing, so it stays open");
            if (mine.Count > 1) Found("twice", $"{mine.Count} entries, and one is allowed");
            foreach (var (list, entry, _) in mine)
            {
                if (list == "answers")
                {
                    var chosen = Items(entry, "choices").Select(Plain).ToList();
                    if (chosen.Count == 0) Found("none", "no choice");
                    if (chosen.Distinct().Count() != chosen.Count) Found("same", "the same choice twice");
                    if (chosen.Distinct().Count() > 1 && !q.Several) Found("choice", "several choices, and one is allowed");
                    if (chosen.Where(c => !q.Choices.ContainsKey(c)).Distinct().ToList() is { Count: > 0 } invented) Found("offered", "not offered: " + Cell(string.Join(", ", invented)));
                }
                if (list != "meanings") continue;
                var given = Items(entry, "values").Select(v => (Value: Text(v, "value"), Means: Text(v, "means"))).ToList();
                if (given.Count == 0 || given.Any(v => !q.Values.ContainsKey(v.Value))) Found("listed", "a value that isn't listed, or none");
                if (given.Any(v => !q.Means.Contains(v.Means))) Found("allowed", "a meaning that isn't allowed");
                if (q.Values.Keys.Except(given.Select(v => v.Value)).Count() is > 0 and var left) wrong.Add($"{left} values without a meaning, which is allowed");
            }
            var expected = values ? $"a meaning for {q.Values.Count} values, from {Cell(string.Join(", ", q.Means))}" : $"{(q.Several ? "one or several" : "one")} of {Cell(string.Join(", ", q.Choices.Keys))}";
            var returned = mine.Select(e => e.List + (e.List switch { "answers" => " " + Cell(e.Entry["choices"]?.ToJsonString() ?? "nothing"), "meanings" => " " + Cell(e.Entry["values"]?.ToJsonString() ?? "nothing"), _ => "" }));
            o.Append($"| {q.Id}, {q.Dataset}.{q.Field} | {expected}, or unclear | {(mine.Count == 0 ? "nothing" : string.Join("<br>", returned))} | {(wrong.Count == 0 ? "none" : string.Join("; ", wrong))} |\n");
        }
        if (entries.Where(e => summary.Questions.All(q => q.Id != e.Question)).ToList() is { Count: > 0 } strange)
        {
            findings.Add("unknown");
            o.Append($"\nEntries for questions that don't exist: {Cell(string.Join(", ", strange.Select(e => e.Question)))}\n");
        }
        return o.ToString();
    }

    private static IEnumerable<JsonNode> Items(JsonNode from, string name) => from is JsonObject o && o[name] is JsonArray list ? list.Select(n => n ?? JsonValue.Create("null")) : [];
    private static string Plain(JsonNode node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? text : node.ToJsonString();
    private static string Text(JsonNode from, string name) => from is JsonObject o && o[name] is { } value ? Plain(value) : "nothing";

    /// <summary>The model's words, marked as such and unable to break the table. The whole text is in its own file.</summary>
    private static string Cell(string text)
    {
        var line = string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Replace('`', '\'').Replace("|", "\\|");
        return $"`{(line.Length > 200 ? line[..200] + "…" : line)}`";
    }
}
