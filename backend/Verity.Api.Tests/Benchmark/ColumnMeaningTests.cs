using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Verity.Api.Application;

namespace Verity.Api.Tests.Benchmark;

/// <summary>Whether Verity's own check tells a column that means the field from one whose values only look like it: docs/v3/suggestion-checks.md. No model takes part.</summary>
public sealed class ColumnMeaningTests
{
    private sealed record Case(string Id, string Topic, string Dataset, string Field, string[] Columns, string Truth, bool ValuesFit = true);
    private static Case[] Cases(string file) => JsonNode.Parse(Files.Read(file))!["cases"].Deserialize<Case[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;
    private static int Limit(string name) => (int)JsonNode.Parse(Files.Read("column-meanings.json"))!["limits"]![name]!;
    private static void Say(string line) => TestContext.Current.TestOutputHelper!.WriteLine(line);

    private static DataSummary? Summary(string dataset, string field, IEnumerable<(string Name, string Detail)> columns) => DataSummary.Of([new OpenQuestion(new Guid(1, 0, 0, new byte[8]), JsonSerializer.SerializeToElement(new
        { subject = "column", dataset, column = field, kind = "single", count = 40, choices = columns.Select((c, n) => new { value = $"c{n + 1}", label = c.Name, detail = c.Detail }) }))], null);

    /// <summary>What a person gets to see when this column was suggested: used (an ordinary suggestion), check (only with a doubt beside it) or open (a question without an answer).</summary>
    private static (string End, SuggestionView View) Shown(DataSummary summary, string choice)
    {
        var q = summary.Questions.Single();
        var reply = Columns.Reply(new(summary, new() { [q] = [.. q.Choices.Keys] }, [], []), new() { [q] = choice });
        Assert.Empty(SuggestionCheck.Problems(reply, summary));
        var view = SuggestionService.Items(reply, summary).Single();
        return (view.Kind == "unclear" ? "open" : view.Check is null ? "used" : "check", view);
    }

    [Theory]
    [InlineData("column-meanings.json", "73ed9d95bec3ff4440b4a09bb5f936673197dab1f52917cd8e18b571511eedfb")]
    [InlineData("column-meanings-2.json", "6a0a4a69b9b1774be30b888fac0460b4b9ffb48514f23d28baa75fb3c7ac5ae4")]
    public void The_cases_are_frozen(string file, string sha256) => Assert.Equal(sha256, Files.Sha256(Path.Combine(Files.Folder(), file)));

    /// <summary>Names that were written down before the check, or before its one change. Exact numbers and not only the limits, so that no later change of a word goes unseen.</summary>
    [Theory]
    [InlineData("column-meanings.json", "right: used 39, check 4, open 5; unsure: used 0, check 15, open 6; wrong: used 0, check 19, open 39")]
    [InlineData("column-meanings-2.json", "right: used 18, check 6, open 6; unsure: used 0, check 4, open 5; wrong: used 0, check 9, open 22")]
    public void Names_are_told_apart_by_what_they_mean(string file, string expected)
    {
        var ends = Cases(file).Select(c => (Case: c, End: Summary(c.Dataset, c.Field, c.Columns.Select(n => (n, $"{(c.ValuesFit ? 40 : 3)} of 40 rows look like it"))) is { } s ? Shown(s, "c1").End : "open")).ToList();
        foreach (var (c, end) in ends) Say($"{c.Id} {c.Truth} {end}: {string.Join(" | ", c.Columns)} for {c.Dataset}.{c.Field} ({c.Topic})");
        Assert.Equal(expected, string.Join("; ", new[] { "right", "unsure", "wrong" }.Select(t => $"{t}: {string.Join(", ", new[] { "used", "check", "open" }.Select(e => $"{e} {ends.Count(x => x.Case.Truth == t && x.End == e)}"))}")));
    }

    /// <summary>The 198 answers of 2 January 2027, judged again. NOBODY was asked again, and the results stay as they were. These answers gave the idea for the check, so they can't prove it.</summary>
    [Fact]
    public void The_mistakes_of_the_first_evaluation_are_not_accepted_again()
    {
        var files = CandidateTests.File.Hard.ToDictionary(f => f.Id, f => Columns.Of(f.Summary));
        var ends = new List<(string Arm, string Mark, string End)>();
        foreach (var r in JsonNode.Parse(Files.Read("next-evaluation-results.json"))!["requests"]!.AsArray())
        {
            var (id, round) = ((string)r!["id"]!, files[((string)r["id"]!).Split('-')[0]]);
            var reply = Columns.Reply(round, round.Asked.Keys.ToDictionary(q => q, q => (string)r["answers"]![q.Field]!));
            Assert.Empty(SuggestionCheck.Problems(reply, round.Summary));
            var views = SuggestionService.Items(reply, round.Summary).ToDictionary(v => v.Field);
            foreach (var q in round.Asked.Keys)
            {
                var (mark, end) = ((string)r["person"]![q.Field]!, views[q.Field].Kind == "unclear" ? "open" : views[q.Field].Check is null ? "used" : "check");
                ends.Add((id[(id.IndexOf('-') + 1)..], mark, end));
                if (mark is "wrong" or "guess" || mark == "right" && end != "check") Say($"{id} {q.Field}: {mark}, now {end}");
            }
        }
        foreach (var g in ends.GroupBy(e => (e.Arm, e.Mark, e.End)).OrderBy(g => g.Key)) Say($"{g.Key.Arm} {g.Key.Mark} {g.Key.End}: {g.Count()}");
        foreach (var g in ends.GroupBy(e => (e.Mark, e.End)).OrderBy(g => g.Key)) Say($"ALL {g.Key.Mark} {g.Key.End}: {g.Count()}");
        Assert.Equal((198, 18), (ends.Count, ends.Count(e => e.Mark is "wrong" or "guess")));
        Assert.True(ends.Count(e => e.Mark is "wrong" or "guess" && e.End != "open") <= Limit("replay_mistakes_accepted_most"));
        Assert.True(100 * ends.Count(e => e is { Mark: "right", End: "open" }) <= Limit("replay_right_refused_most_percent") * ends.Count(e => e.Mark == "right"));
    }

    /// <summary>A date that fits two fields is evidence for the one that was asked about and for no other, and every sentence says only what is known.</summary>
    [Fact]
    public void Evidence_is_about_this_column_and_this_field()
    {
        var round = Columns.Of(CandidateTests.File.Hard.Single(f => f.Id == "P5").Summary);
        var start = round.Asked.Keys.Single(q => q.Field == "start_date");
        var reply = Columns.Reply(round, round.Asked.Keys.ToDictionary(q => q, q => q == start ? "c9" : Columns.Unclear));
        var answer = Assert.Single(reply.Answers);
        var evidence = answer.Evidence.Select(e => round.Summary.Facts.Single(f => f.Id == e)).ToList();
        Assert.Equal(2, evidence.Count);
        Assert.All(evidence, f => Assert.Contains("policies.c9", f.About));
        Assert.DoesNotContain(evidence, f => f.About.Contains("policies.end_date")); // its values look like an end date just as well
        Assert.Equal("Its name can mean start_date, and most of its filled rows look like it. That doesn’t prove that it is the right column.", answer.Reason);
        Assert.Equal("The name says more than start_date, and that can change what it means. Look at your file before you use it.", SuggestionService.Items(reply, round.Summary).Single(v => v.Kind == "answer").Check); // the plan says it too: worker/tests/proposal.json
    }

    /// <summary>The worker writes 1,234 of 2,000 rows. Until 2 January 2027 such a measurement was overlooked, so in every larger file Verity settled nothing by the values.</summary>
    [Theory]
    [InlineData("40 of 40 rows look like a whole number", "0 of 40 rows look like a whole number")]
    [InlineData("1,234 of 2,000 rows look like a whole number", "3 of 2,000 rows look like a whole number")]
    public void A_larger_file_is_measured_too(string fits, string not)
    {
        Assert.Equal("c1", Assert.Single(Columns.Of(Summary("customers", "age", [("Column 1", fits), ("Column 2", not)])!).Settled).Value);
        Assert.Equal("check", Shown(Summary("customers", "age", [("Age", not)])!, "c1").End);
        string? Doubt(string detail) => Summary("customers", "age", [("Age", detail)]) is var s ? Columns.Doubt(s!, s!.Questions[0], "c1") : null;
        Assert.Equal("Too few values in this column look like age. Look at your file before you use it.", Doubt(not));
        Assert.Equal("Nobody measured whether its values look like age. Look at your file before you use it.", Doubt("40 rows"));
        Assert.Equal("used", Shown(Summary("customers", "age", [("Age", fits)])!, "c1").End);
    }

    /// <summary>A name that stops in the middle or has a second common meaning is never shown without a warning. "Valid" says nothing alone, so "Valid to" is no start.</summary>
    [Theory]
    [InlineData("customers", "age", "Age for", "check")]
    [InlineData("policies", "premium", "Price per", "check")]
    [InlineData("customers", "region", "Branch", "check")]
    [InlineData("policies", "type", "Segment", "check")]
    [InlineData("policies", "start_date", "Valid from", "used")]
    [InlineData("policies", "end_date", "Valid until", "used")]
    [InlineData("policies", "start_date", "Valid until", "open")]
    public void A_vague_name_needs_a_person(string dataset, string field, string name, string end)
    {
        var summary = Summary(dataset, field, [(name, "40 of 40 rows look like it")])!;
        Assert.Equal(end, Shown(summary, "c1").End);
        if (end == "check") Assert.Equal($"The name can be read in more than one way, and {field} is only one of them. Look at your file before you use it.", Columns.Doubt(summary, summary.Questions[0], "c1"));
        Assert.Null(Summary(dataset, "start_date", [("Valid to", "40 of 40 rows look like it")])?.Names.GetValueOrDefault($"{dataset}.c1").Name); // no word of it says a start
    }

    /// <summary>A part of a year and the parts of a date are what the operation takes care of. Without it, a monthly price is no yearly one.</summary>
    [Fact]
    public void The_operation_counts_too()
    {
        static DataSummary Of(string dataset, string field, params (string Value, string Label)[] choices) => DataSummary.Of([new OpenQuestion(new Guid(1, 0, 0, new byte[8]), JsonSerializer.SerializeToElement(new
            { subject = "column", dataset, column = field, kind = "single", count = 40, choices = choices.Select(c => new { value = c.Value, label = c.Label, detail = "40 of 40 rows look like it" }) }))], null)!;
        var monthly = Of("policies", "premium", ("c1*12", "Monthly premium, times 12"), ("c1", "Monthly premium, as it is"));
        Assert.Equal((Meaning.Says, Meaning.SaysNot), (Columns.Says(monthly, monthly.Questions[0], "c1*12"), Columns.Says(monthly, monthly.Questions[0], "c1")));
        var apart = Of("policies", "start_date", ("c1", "Start year"), ("c2", "Start month"), ("c3", "Start day"), ("c4", "End year"));
        Assert.Equal((Meaning.Says, Meaning.SaysNot), (Columns.Says(apart, apart.Questions[0], "c1+c2+c3"), Columns.Says(apart, apart.Questions[0], "c4+c2+c3")));
    }

    /// <summary>It runs each time the page is loaded, here for as many columns as the worker offers. It reads names and never a row, so a larger file costs nothing more.</summary>
    [Fact]
    public void It_costs_next_to_nothing()
    {
        var columns = Enumerable.Range(0, 35).Select(i => (i == 0 ? "Claim amount" : $"Reported date {i}", "1,000,000 of 1,000,000 rows look like a number")).ToArray();
        var summary = Summary("claims", "amount", columns)!;
        var q = summary.Questions[0];
        double Time(Action work)
        {
            work();
            var watch = Stopwatch.StartNew();
            for (var i = 0; i < 20; i++) work();
            return watch.Elapsed.TotalMilliseconds / 20;
        }
        var (build, before, more) = (Time(() => Summary("claims", "amount", columns)), Time(() => Columns.Judge(summary, q, "c1", q.Choices.Keys)), Time(() => { Columns.Says(summary, q, "c1"); Columns.Doubt(summary, q, "c1"); }));
        Say($"one answer among {q.Choices.Count} columns: {before:0.000} ms before, {more:0.000} ms more now. The summary itself takes {build:0.000} ms");
        Assert.True(more < 20, $"{more} ms"); // far above what it takes, so that a busy machine doesn't fail it
    }
}
