using System.Text.Json;
using System.Text.Json.Nodes;
using Verity.Api.Application;
using Verity.Api.Application.Agent;

namespace Verity.Api.Tests.Benchmark;

/// <summary>
/// Questions as people write them: with typing mistakes, in everyday words, in the words of insurers, and as a follow-up. Each stands beside a plain question that means the same.
/// Both have to end in the same queries and the same conclusion, without a model. What came of each question is written beside the tests.
/// </summary>
public sealed class WordingTests
{
    private sealed record Case(string Kind, string Question, string? Same, string? After);

    /// <summary>What a person would get: the fixed rules first, and if they stop, the search for the one meaning. An answer, or what they can choose from, or nothing.</summary>
    private static (string? Answer, IReadOnlyList<string> Choices) Ends(string question, string? after = null)
    {
        var today = new DateOnly(2027, 1, 1);
        if (AskGate.Sensitive(question) is not null) return (null, []);
        string Write(AskQuery q) => Schema.Write(q with { Where = [.. q.Where.OrderBy(Schema.Phrase, StringComparer.Ordinal)] }); // the order of the limits means nothing
        var changed = AskFollowUp.Read(question, after is null ? null : Schema.Write(AskReader.Read(after, today).Query!), today);
        var reading = changed ?? AskReader.Read(question, today);
        if (reading.Query is { } query) return (Write(query), []);
        IReadOnlyList<string> choices = reading.Unclear ? [.. reading.Choices.Select(Write)] : [];
        if (changed is not null || AskAgent.Refusal(Guid.NewGuid(), question, today) is not null || AskOutline.Of(Guid.NewGuid(), question, today).Outline is not { } outline) return (null, choices);
        return Recipe.Meanings(outline) is [var step]
            ? (string.Join(" | ", Contract.Bound(outline, step)!.Select(Write)) + (step.Conclusion!.Kind == ConclusionKind.Show && step.Calls.All(c => c.Calculation is null) ? "" : $" => {step.Conclusion.Kind} {string.Join(",", step.Calls.Select(c => c.Calculation?.Kind).OfType<CalculationKind>())}"), [])
            : (null, choices);
    }

    [Fact]
    public void A_follow_up_changes_one_part_and_keeps_the_rest()
    {
        var today = new DateOnly(2027, 1, 1);
        string[] parts = ["and by gender?", "by year too", "only for women", "what about 2024?", "and since 2023?", "and the total?", "the median", "and for motor policies?", "and the North and South?", "only the paid ones", "for people over 60", "by policy type instead"];
        var (read, kept) = (0, 0);
        foreach (var last in AskCorpus.All.Select(q => AskReader.Read(q.Question, today).Query).OfType<AskQuery>().DistinctBy(Schema.Write))
            foreach (var reading in parts.Select(p => AskFollowUp.Read(p, Schema.Write(last), today)).OfType<Reading>())
                foreach (var next in reading.Query is { } one ? [one] : reading.Message.Contains("as a new one") ? [] : reading.Choices)
                {
                    read++;
                    var changed = new[] { next.Measure != last.Measure && Schema.Write(next with { By = [], Where = [] }) != Schema.Write(last with { By = [], Where = [] }), !next.By.SequenceEqual(last.By), !next.Where.Select(Schema.Phrase).SequenceEqual(last.Where.Select(Schema.Phrase)) }.Count(c => c);
                    Assert.True(changed <= 1, $"{Schema.Write(last)} => {Schema.Write(next)}");
                    Assert.NotNull(AskReader.Valid(next));
                    if (AskReader.Read(Schema.Write(next), today).Query is not null) kept++; // so the next follow-up can go on from it
                }
        Assert.True(read > 1000, $"{read}");
        Assert.Equal(read, kept);
    }

    /// <summary>So that a set can be checked before its questions are ever read.</summary>
    [Theory]
    [InlineData("ask-wording.json")]
    [InlineData("ask-wording-fresh.json")]
    public void Every_plain_question_is_read(string file) =>
        Assert.All(JsonNode.Parse(Files.Read(file))!["cases"].Deserialize<Case[]>(JsonSerializerOptions.Web)!, c =>
        {
            if (c.Same is not null) Assert.True(Ends(c.Same).Answer is not null, c.Same);
            if (c.After is not null) Assert.True(Ends(c.After).Answer is not null, c.After);
        });

    [Theory]
    [InlineData("ask-wording-fresh.json", "chained, WRONG 1; chained, missed 1; chained, right 2; chained, rightly no answer 1; comparing, WRONG 2; comparing, missed 1; comparing, right 4; domain, WRONG 2; domain, missed 1; domain, right 4; domain, rightly no answer 5; follow-up, offered 1; follow-up, right 8; follow-up, rightly no answer 5; informal, WRONG 2; informal, right 11; informal, rightly no answer 1; no single answer, rightly no answer 8; several limits, missed 1; several limits, right 5; spelling, offered 10; spelling, rightly no answer 3")] // now, not its one run: docs/v3/ask.md. Each WRONG shows the same numbers or more, in another form
    [InlineData("ask-wording.json", "chained, right 3; chained, rightly no answer 1; comparing, offered 1; comparing, right 7; domain, right 9; domain, rightly no answer 4; follow-up, offered 1; follow-up, right 7; follow-up, rightly no answer 3; informal, right 14; informal, rightly no answer 1; no single answer, rightly no answer 8; several limits, right 6; spelling, missed 1; spelling, offered 15; spelling, rightly no answer 4")]
    public void A_question_means_the_same_as_the_plain_one(string file, string expected)
    {
        var log = new List<string>();
        foreach (var c in JsonNode.Parse(Files.Read(file))!["cases"].Deserialize<Case[]>(JsonSerializerOptions.Web)!)
        {
            try
            {
                var (wanted, (got, choices)) = (c.Same is null ? null : Ends(c.Same).Answer, Ends(c.Question, c.After));
                if (c.Same is not null && wanted is null) log.Add($"{c.Kind}, NO PLAIN ONE: {c.Same}");
                var what = got is not null ? got == wanted ? "right" : "WRONG" : wanted is not null && choices.Contains(wanted) ? "offered" : c.Same is null ? "rightly no answer" : "missed";
                log.Add($"{c.Kind}, {what}: {c.Question}{(what == "WRONG" ? $"\n      got    {got}\n      wanted {wanted}" : what == "missed" ? $"   [{AskReader.Read(c.Question, new(2027, 1, 1)).Message}] [{AskOutline.Of(Guid.NewGuid(), c.Question, new(2027, 1, 1)).Message}] {string.Join(" / ", choices)}" : "")}");
            }
            catch (Exception e) when (e is not InvalidQuery) { log.Add($"{c.Kind}, CRASH: {c.Question} / {c.Same}: {e.Message}"); }
        }
        var sums = log.GroupBy(l => l.Split(':')[0]).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}").ToList();
        System.IO.File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, $"{file}.txt"), [.. log, "", .. sums]);
        Assert.Equal(expected, string.Join("; ", sums));
    }
}
