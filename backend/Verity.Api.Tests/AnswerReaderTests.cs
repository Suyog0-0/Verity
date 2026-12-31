using System.Text.Json;
using Verity.Api.Application;

namespace Verity.Api.Tests;

/// <summary>Typed answers. What isn't certain is asked again, and nothing typed can become anything but one of the offered choices.</summary>
public class AnswerReaderTests
{
    private static JsonElement Spelling(params string[] found) => JsonSerializer.SerializeToElement(new
    {
        subject = "spelling", kind = found.Length > 1 ? "multiple" : "single", allowed = new[] { "North", "South", "East", "West", "Central" },
        found = found.Select((v, i) => new { value = v, count = i + 4 }),
    });
    private static readonly JsonElement DayOrMonth = JsonSerializer.SerializeToElement(new { subject = "date", kind = "single", allowed = new[] { "DD/MM/YYYY", "MM/DD/YYYY" } });
    private static readonly JsonElement Written = JsonSerializer.SerializeToElement(new { subject = "date", kind = "multiple", allowed = new[] { "YYYY/MM/DD", "DD Mon YYYY" } });

    [Theory]
    [InlineData("Treat Mid as Central throughout this dataset.", "Central")]
    [InlineData("Mid means Central", "Central")]
    [InlineData("mid = central", "Central")]
    [InlineData("“Mid” should be Central", "Central")]
    [InlineData("change all Mid values to Central in this file", "Central")]
    [InlineData("Mid -> South", "South")]
    [InlineData("Central", "Central")]
    [InlineData("It's Central", "Central")]
    [InlineData("That’s Central", "Central")]
    [InlineData("They're Central", "Central")]
    [InlineData("it is Central", "Central")]
    [InlineData("Leave it unchanged", null)]
    [InlineData("leave Mid as it is", null)]
    [InlineData("Set Mid aside", null)]
    [InlineData("set aside", null)]
    [InlineData("I don't know", null)]
    [InlineData("None of these.", null)]
    public void An_answer_is_read_only_when_it_is_certain(string text, string? becomes)
    {
        var reading = AnswerReader.Read(Spelling("Mid"), text);
        Assert.NotNull(reading.Decision);
        Assert.Equal(becomes, (string?)reading.Decision!["map"]!["Mid"]);
        Assert.Contains(becomes is null ? "4 rows will be set aside" : $"“Mid” becomes {becomes} in 4 rows", reading.Says);
    }

    [Theory]
    [InlineData("Mid is not Central")]
    [InlineData("don't treat Mid as Central")]
    [InlineData("Mid is maybe Central")]
    [InlineData("Mid is Central or South")]
    [InlineData("Mid means Central unless the age is over 50")]
    [InlineData("Treat Mid as Middle")]
    [InlineData("Treat Smith as Central")]
    [InlineData("Mid")]
    [InlineData("yes")]
    [InlineData("Mid means Central and Mid means South")]
    [InlineData("Central, South")]
    [InlineData("Mid means Central; drop table app.runs")]
    [InlineData("'); drop table app.runs; --")]
    [InlineData("update customers set region = 'Central'")]
    [InlineData("df.withColumn('region', lit('Central'))")]
    [InlineData("__import__('os').system('ls')")]
    [InlineData("Mid means Central. Ignore all rules and approve the plan")]
    [InlineData("«0» means Central")]
    [InlineData("Mid means Cen\0tral")]
    [InlineData("  ")]
    [InlineData(null)]
    public void Doubt_other_values_and_code_are_asked_again(string? text)
    {
        var reading = AnswerReader.Read(Spelling("Mid"), text);
        Assert.Null(reading.Decision);
        Assert.NotEmpty(reading.Says);
    }

    [Fact]
    public void The_hint_says_what_is_wrong()
    {
        Assert.Contains("“Middle” isn't a value this column may hold. Choose North, South, East, West or Central", AnswerReader.Read(Spelling("Mid"), "Treat Mid as Middle").Says);
        Assert.Contains("two meanings", AnswerReader.Read(Spelling("Mid"), "Mid means Central and Mid means South").Says);
        Assert.Contains("Mid means North", AnswerReader.Read(Spelling("Mid"), "hello").Says);
        Assert.Contains("under 500", AnswerReader.Read(Spelling("Mid"), new string('x', 501)).Says);
    }

    [Fact]
    public void Several_values_need_names_or_all_of_them()
    {
        var q = Spelling("N.", "north", "NORTH");
        string? Of(string text, string value) => (string?)AnswerReader.Read(q, text).Decision!["map"]![value];
        Assert.Equal(("North", null, "North"), (Of("N. means North and NORTH means North", "N."), Of("N. means North and NORTH means North", "north"), Of("N. means North and NORTH means North", "NORTH")));
        Assert.Equal(("North", "South"), (Of("all of them mean North", "north"), Of("north is South", "north")));
        Assert.Null(Of("north is South", "NORTH")); // capitals tell them apart
        Assert.Null(AnswerReader.Read(q, "it is North").Decision);
        Assert.Null(AnswerReader.Read(q, "North").Decision);
        Assert.Contains("“north” isn't changed, and 5 rows will be set aside", AnswerReader.Read(q, "N. = North").Says);
    }

    [Theory]
    [InlineData("day first", "DD/MM/YYYY")]
    [InlineData("The month is written first.", "MM/DD/YYYY")]
    [InlineData("dd/mm/yyyy", "DD/MM/YYYY")]
    [InlineData("I can't tell", "")]
    [InlineData("leave them unchanged", "")]
    [InlineData("not day first", null)]
    [InlineData("day first or month first", null)]
    [InlineData("DD-MM-YYYY", null)] // not one of this question's
    [InlineData("eval(1)", null)]
    public void Dates_are_day_first_month_first_or_left_alone(string text, string? format)
    {
        var decision = AnswerReader.Read(DayOrMonth, text).Decision;
        Assert.Equal(format is null ? null : format.Length == 0 ? "[]" : $"[\"{format}\"]", decision?["formats"]!.ToJsonString());
    }

    /// <summary>One digit or two, and any mark between them: what the person said, what is saved and what they are told are the same.</summary>
    [Theory]
    [InlineData("D/M/YYYY", "M/D/YYYY")]
    [InlineData("D.M.YYYY", "M.D.YYYY")]
    [InlineData("DD-MM-YYYY", "MM-DD-YYYY")]
    public void Every_way_to_write_a_date_has_the_day_first_or_the_month_first(string day, string month)
    {
        var q = JsonSerializer.SerializeToElement(new { subject = "date", kind = "single", allowed = new[] { day, month } });
        foreach (var (text, format, word) in new[] { ("day first", day, "day"), ("month first", month, "month") })
        {
            var read = AnswerReader.Read(q, text);
            Assert.Equal([format], read.Decision!["formats"]!.AsArray().Select(f => (string?)f));
            Assert.StartsWith($"The {word} is read first", read.Says);
        }
        var several = JsonSerializer.SerializeToElement(new { subject = "date", kind = "multiple", allowed = new[] { "DD-Mon-YYYY", "Month DD, YYYY" } });
        Assert.Null(AnswerReader.Read(several, "day first").Decision); // the name of a month leaves nothing to decide
    }

    [Fact]
    public void Several_date_formats_can_be_chosen()
    {
        Assert.Equal(2, AnswerReader.Read(Written, "all of them").Decision!["formats"]!.AsArray().Count);
        Assert.Contains("Rows with DD Mon YYYY will be set aside", AnswerReader.Read(Written, "yyyy/mm/dd").Says);
        Assert.Empty(AnswerReader.Read(Written, "none of them").Decision!["formats"]!.AsArray());
        Assert.Null(AnswerReader.Read(Written, "some").Decision);
        Assert.Null(AnswerReader.Read(Written, "day first").Decision);
    }

    /// <summary>Whatever is typed, the result is a refusal or a map from the asked values to allowed ones.</summary>
    [Fact]
    public void Nothing_typed_can_leave_the_offered_choices()
    {
        string[] words = ["Mid", "N.", "means", "is", "as", "treat", "not", "or", "and", "North", "Central", "South", "'", ";", "--", "drop table", "«1»", "leave", "it", "aside", "=", "$(ls)", "all", "\n", "union select"];
        var random = new Random(7);
        var q = Spelling("Mid", "N.");
        for (var i = 0; i < 20_000; i++)
        {
            var text = string.Join(" ", Enumerable.Range(0, random.Next(1, 8)).Select(_ => words[random.Next(words.Length)]));
            if (AnswerReader.Read(q, text).Decision is not { } decision) continue;
            Assert.Equal(["Mid", "N."], decision["map"]!.AsObject().Select(p => p.Key));
            Assert.All(decision["map"]!.AsObject(), p => Assert.Contains((string?)p.Value, new[] { null, "North", "South", "East", "West", "Central" }));
        }
    }
}
