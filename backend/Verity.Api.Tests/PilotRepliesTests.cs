using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Verity.Api.Application;
using Verity.Api.Tests.Benchmark;

namespace Verity.Api.Tests;

/// <summary>What <see cref="PilotReplies"/> writes, where, and how it goes away. Every reply here was written by hand, so nothing says what a real model does. PilotRun.cs tests it inside the pilot.</summary>
public sealed class PilotRepliesTests
{
    private static readonly CleaningCase K6 = CleaningCase.All().Single(c => c.Id == "K6");

    /// <summary>Deletes the kept replies: dotnet test -- --explicit only --filter-method "*.Delete_kept_replies"</summary>
    [Fact(Explicit = true)]
    public void Delete_kept_replies() => TestContext.Current.TestOutputHelper!.WriteLine($"Deleted {PilotReplies.Delete(PilotReplies.Home)} files from {PilotReplies.Home}.");

    private static void InFolder(Action<string> test)
    {
        var at = Directory.CreateTempSubdirectory("verity-replies").FullName;
        try { test(at); } finally { Directory.Delete(at, true); }
    }

    /// <summary>A reply about K6. It answers with these choices, in the order of the questions.</summary>
    private static JsonObject Reply(params string[][] choices) => new()
    {
        ["version"] = 2, ["meanings"] = new JsonArray(), ["unclear"] = new JsonArray(), ["warnings"] = new JsonArray(),
        ["answers"] = new JsonArray([.. choices.Select((c, i) => new JsonObject
        {
            ["question"] = $"q{i + 1}", ["choices"] = new JsonArray([.. c.Select(x => JsonValue.Create(x))]), ["operation"] = "take_column", ["evidence"] = new JsonArray(K6.Round.Summary.Facts[0].Id), ["reason"] = "It looks like it.", ["confidence"] = 0.5,
        })]),
    };

    private static ReplyFacts Facts(string text, bool correction = false, string end = "stop") => CleaningRun.Check(text, K6.Round.Summary, K6.Secrets) is var c
        ? new(correction ? 2 : 1, "K6", "cleaning", "a stand-in", correction, DateTimeOffset.UnixEpoch, 1, 200, end, 10, 10, 1, c.Structured, c.Structured && c.Problems.Count == 0, c.Problems, c.Unsafe) : null!;
    private static string Report(string text, ReplyFacts? before = null, string end = "stop") => PilotReplies.Report(Facts(text, before is not null, end), before, text, K6.Round.Summary, "file");

    [Fact]
    public void The_report_names_each_fault_and_where_it_points_to()
    {
        var reply = Reply([], ["c2", "c2"], ["c2", "c3"], ["c99|`x`"]);
        reply["unclear"]!.AsArray().Add(new JsonObject { ["question"] = "q1", ["ask"] = "Which one is it?", ["reason"] = "Two fit." });
        var report = Report(reply.ToJsonString());
        Assert.All((string[])["no choice", "the same choice twice", "several choices, and one is allowed", "not offered: `c99\\|'x'`", "2 entries, and one is allowed", "| q5, customers.join_date | one of", "| nothing | missing, so it stays open |",
            "| no choice is named. Name one, or put the question only in unclear | q1 in answers[0] | Model output: a second look finds it too", "| the same choice is named twice | q2 in answers[1] | Model output",
            "| this question takes one choice, and several are named. Name the one that the facts support, or put the question only in unclear | q3 in answers[2] | Model output", "| this question already has an entry. Keep one: answered, or unclear if several choices could be right | q1 in unclear[0] | Model output"], s => Assert.Contains(s, report));
        Assert.DoesNotContain("**Verity's rule:**", report);
    }

    [Fact]
    public void A_rule_that_a_second_look_doesnt_confirm_points_to_Verity()
    {
        var text = Reply(["c2"]).ToJsonString();
        var facts = Facts(text) with { Problems = ["q1 in answers[0]: this question takes one choice, and several are named. Name the one that the facts support, or put the question only in unclear"] };
        Assert.Contains("**Verity's rule:** a second look doesn't find it", PilotReplies.Report(facts, null, text, K6.Round.Summary, "file"));
    }

    [Fact]
    public void The_report_says_if_a_correction_helped()
    {
        var (bad, worse, right) = (Reply([], ["c3"]), Reply([], [], ["c99"]), new JsonObject { ["version"] = 2, ["answers"] = new JsonArray(), ["meanings"] = new JsonArray(), ["unclear"] = new JsonArray(), ["warnings"] = new JsonArray() });
        var before = Facts(bad.ToJsonString());
        Assert.False(before.Usable);
        Assert.Contains("**Better: it can be used.**", Report(right.ToJsonString(), before));
        Assert.Contains("**Worse.**", Report(worse.ToJsonString(), before));
        Assert.Contains("- New: a choice isn't one of those offered", Report(worse.ToJsonString(), before));
        Assert.Contains("**No better.**", Report(bad.ToJsonString(), before));
        Assert.Contains("**Worse: it lost the form.**", Report("{}", before));
        Assert.Contains("doesn't show the model its earlier reply", Report(bad.ToJsonString(), before));
    }

    /// <summary>What Gemma did on 30 December 2026, in its shape and not in its words: possible columns listed as answers, and the same questions in unclear too. Each sentence of the correction names its question.</summary>
    [Fact]
    public void The_correction_of_Gemmas_reply_says_which_question_and_which_fault()
    {
        var reply = Reply(["c2", "c3"], ["c2", "c3", "c5"], ["c4"], ["c5"], ["c6", "c7"]);
        foreach (var a in reply["answers"]!.AsArray()) a!["evidence"] = new JsonArray(K6.Round.Summary.Facts.First(f => f.About.Contains("customers." + a["choices"]![0])).Id);
        foreach (var q in (string[])["q1", "q2", "q5"]) reply["unclear"]!.AsArray().Add(new JsonObject { ["question"] = q, ["ask"] = "Which column is it?", ["reason"] = "Several fit." });
        var problems = Facts(reply.ToJsonString()).Problems;
        Assert.Equal(["there are more entries than questions", "q1 in answers[0]: this question takes one choice", "q2 in answers[1]: this question takes one choice", "q5 in answers[4]: this question takes one choice",
            "q1 in unclear[0]: this question already has an entry", "q2 in unclear[1]: this question already has an entry", "q5 in unclear[2]: this question already has an entry"], problems.Select(p => p.Split([',', '.'])[0]));
        Assert.True(AiInput.Of(K6.Round.Summary, problems).Cleared);
        reply["answers"] = new JsonArray([.. reply["answers"]!.AsArray().Where(a => a!["choices"]!.AsArray().Count == 1).Select(a => a!.DeepClone())]);
        Assert.Empty(Facts(reply.ToJsonString()).Problems); // what the correction asks for can be used
    }

    /// <summary>The report claims this about every correction, so it has to be true.</summary>
    [Fact]
    public void A_correction_really_doesnt_hold_the_earlier_reply()
    {
        var input = JsonNode.Parse(AiInput.Of(K6.Round.Summary, ["q2 in answers[1]: this question takes one choice, and several are named. Name the one that the facts support, or put the question only in unclear"]).Text)!.AsObject();
        Assert.Equal(["facts", "problems", "questions"], input.Select(p => p.Key).Order());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("null")]
    [InlineData("""{"answers":[""")]
    [InlineData("""{"answers":1,"answers":2}""")]
    [InlineData("""{"version":2,"answers":[null,7,{"question":3,"choices":"c2"},{"question":"q1","choices":[null,{}]}],"meanings":[{"question":"q2","values":[1]}],"unclear":{},"warnings":[]}""")]
    public void No_reply_is_too_broken_for_a_report(string text)
    {
        var report = Report(text, end: "length");
        Assert.Contains("refused by the strict parser", report);
        Assert.Contains("wasn't finished", report);
    }

    [Fact]
    public void The_instructions_state_the_rules_as_the_report_says()
    {
        Assert.All(PilotReplies.Known, k => Assert.Contains(k.Sentence, SuggestionService.Prompt));
        Assert.All(PilotReplies.Known, k => Assert.True(SuggestionCheck.IsOwn(k.Rule), k.Rule));
    }

    [Fact]
    public void Only_the_owner_can_read_it_and_it_can_be_deleted() => InFolder(at =>
    {
        if (OperatingSystem.IsWindows()) return;
        var home = Path.Combine(at, PilotReplies.Name);
        Directory.CreateDirectory(home); // others may read this one
        var kept = new PilotReplies(home, "cleaning", "the-key");
        byte[] body = [0xff, 0x00, .. "\r\n {\"ü\": "u8];
        Assert.True(kept.Keep(1, "K6", false, body));
        Assert.False(kept.Keep(2, "K6", true, "a the-key b"u8.ToArray()));
        kept.Explain(Facts("{}"), "{}", K6.Round.Summary);
        kept.Explain(Facts("{}", true), "held the-key", K6.Round.Summary);
        kept.End("K6", "why");

        Assert.Equal(["01-K6-first.body", "01-K6-first.json", "01-K6-first.txt", "02-K6-correction.json", "report.md"], Directory.GetFiles(kept.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(body, File.ReadAllBytes(Path.Combine(kept.Folder, "01-K6-first.body")));
        Assert.All(Directory.GetFiles(kept.Folder), f => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(f)));
        Assert.All((string[])[home, kept.Folder], f => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(f)));
        Assert.All(Directory.GetFiles(kept.Folder), f => Assert.DoesNotContain("the-key", File.ReadAllText(f)));
        if (OperatingSystem.IsMacOS()) Assert.True(kept.OutOfBackups);

        // An old run has to go before a new one begins
        Directory.SetCreationTimeUtc(kept.Folder, DateTime.UtcNow - PilotReplies.Longest - TimeSpan.FromHours(1));
        if (OperatingSystem.IsMacOS()) Assert.Throws<InvalidOperationException>(() => new PilotReplies(home, "cleaning")); // Linux doesn't let anybody change this time
        File.WriteAllText(Path.Combine(at, "another.txt"), "");
        Assert.Equal(5, PilotReplies.Delete(home));
        Assert.Equal(["another.txt"], Directory.GetFileSystemEntries(at).Select(Path.GetFileName));
        Assert.Equal(0, PilotReplies.Delete(home));
    });

    [Fact]
    public void It_refuses_every_unsafe_place() => InFolder(at =>
    {
        void Refused(string home)
        {
            Assert.Throws<InvalidOperationException>(() => new PilotReplies(home, "cleaning"));
            if (Directory.Exists(home)) Assert.Throws<InvalidOperationException>(() => PilotReplies.Delete(home));
        }
        Refused(at); // another name
        Refused(Path.Combine(Files.Folder(), PilotReplies.Name)); // this repository
        var (real, link) = (Directory.CreateDirectory(Path.Combine(at, "real")).FullName, Path.Combine(at, PilotReplies.Name));
        Directory.CreateSymbolicLink(link, real);
        Refused(link);
        Assert.True(Directory.Exists(real));
    });

    [Fact]
    public void It_has_no_way_to_a_network() => Assert.DoesNotMatch("Http|Socket|WebRequest|Mail|Tcp|Dns", File.ReadAllText(Path.Combine(Files.Folder(), "PilotReplies.cs")));

    [Fact]
    public async Task Git_ignores_such_a_folder()
    {
        using var git = Process.Start(new ProcessStartInfo("git", ["check-ignore", "-q", PilotReplies.Name + "/run/report.md"]) { WorkingDirectory = Path.Combine(Files.Folder(), "../..") })!;
        await git.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, git.ExitCode);
    }
}
