using System.Text.Json;
using System.Text.Json.Nodes;
using Verity.Api.Application;
using Verity.Api.Application.Agent;

namespace Verity.Api.Tests.Benchmark;

/// <summary>
/// Whether Verity tells a right plan from a wrong one, for every plan that a recipe can say. No model and no data takes part: each question has the one recipe that means the same, and those that only turn it around.
/// A wrong plan that is accepted gives a wrong answer that looks right. A right one that is refused gives none.
/// </summary>
public sealed class MeaningTests
{
    internal sealed record Case(string Question, Recipe Right);

    private static readonly What?[] Second = [null, .. Enum.GetValues<What>().Select(w => (What?)w)];
    private static readonly By?[] Groups = [null, .. Enum.GetValues<By>().Select(b => (By?)b)];

    internal static Case[] Cases(string file) => JsonNode.Parse(Files.Read(file))!["cases"].Deserialize<Case[]>(Contract.Json)!;

    internal static (int Plans, int Right, List<string> Accepted, List<string> Refused) Judge(Case c, AskOutline outline)
    {
        var right = new[] { c.Right, c.Right.Turned() }.OfType<Recipe>().Select(r => r.Plan(outline)).OfType<Step>().Select(Recipe.Meaning).ToHashSet();
        var plans = new Dictionary<string, (Recipe Recipe, Step Step)>();
        foreach (var shape in Enum.GetValues<Shape>()) foreach (var first in Enum.GetValues<What>()) foreach (var second in Second) foreach (var group in Groups)
            if (new Recipe(1, shape, first, second, group) is var recipe && recipe.Plan(outline) is { Action: StepAction.Plan } step) plans.TryAdd(Recipe.Meaning(step), (recipe, step));
        var passed = plans.AsParallel().Where(p => Contract.Check(JsonSerializer.Serialize(p.Value.Step, Contract.Json), outline).Problems.Count == 0 && Contract.Bound(outline, p.Value.Step) is not null && Contract.Strays(p.Value.Step, outline).Count == 0).Select(p => p.Key).ToHashSet();
        return (plans.Count, right.Count, [.. passed.Except(right).Select(p => $"{plans[p].Recipe}")], [.. right.Except(passed)]);
    }

    private static readonly string[] Sets = ["ask-meaning.json", "ask-meaning-first.json", "ask-meaning-second.json"];

    /// <summary>The quick search finds what trying everything finds, and for each question that is its one right meaning, or nothing.</summary>
    [Fact]
    public void The_search_finds_the_one_meaning()
    {
        var (one, none, log) = (0, 0, new List<string>());
        foreach (var c in Sets.SelectMany(Cases))
        {
            if (AskOutline.Of(Guid.NewGuid(), c.Question, new(2026, 12, 24)).Outline is not { } outline) continue;
            var (found, right) = (Recipe.Meanings(outline).Select(Recipe.Meaning).ToList(), new[] { c.Right, c.Right.Turned() }.OfType<Recipe>().Select(r => r.Plan(outline)).OfType<Step>().Select(Recipe.Meaning).ToList());
            var all = Judge(c, outline);
            if (found.Count > 1 || found.Except(right).Any() || all.Accepted.Count > 0 || found.Count == 0 != (all.Refused.Count == all.Right)) log.Add($"{c.Question}: {found.Count} found");
            (one, none) = (one + (found.Count == 1 ? 1 : 0), none + (found.Count == 0 ? 1 : 0));
        }
        Assert.True(log.Count == 0, string.Join("\n", log));
        Assert.Equal((111, 0), (one, none));
    }

    private sealed record Question([property: System.Text.Json.Serialization.JsonPropertyName("question")] string Text, Recipe? Right);

    /// <summary>The whole way without a model, as a person meets it: the one meaning, or none. What came of each question is written beside the tests.
    /// The only unseen run was on 1 January 2027 (commit 396a511): of 40 with one answer 24 right, 1 wrong, 6 with several meanings and 9 stopped; of 10 without one 1 was answered. Then causes were fixed, so these numbers measure nothing unseen.</summary>
    [Fact]
    public void Unseen_questions_get_the_right_meaning_or_none()
    {
        var log = new List<string>();
        foreach (var (question, right) in JsonNode.Parse(Files.Read("ask-meaning-third.json"))!["cases"].Deserialize<Question[]>(Contract.Json)!)
        {
            var today = new DateOnly(2027, 1, 1);
            var (stop, outline) = (AskAgent.Refusal(Guid.NewGuid(), question, today), AskOutline.Of(Guid.NewGuid(), question, today).Outline);
            var found = stop is null && outline is not null ? Recipe.Meanings(outline) : null;
            var wanted = right is null || outline is null ? [] : new[] { right, right.Turned() }.OfType<Recipe>().Select(r => r.Plan(outline)).OfType<Step>().Select(Recipe.Meaning);
            var what = found is not [var only] ? found is null or [] ? "stopped" : "several" : wanted.Contains(Recipe.Meaning(only)) ? "right" : "WRONG";
            log.Add($"{(right is null ? "no single answer" : "one answer")}, {what}: {question} {(what == "right" ? "" : stop)} {(what == "WRONG" ? Recipe.Meaning(found![0]) : "")}");
        }
        System.IO.File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "ask-meaning-third.json.txt"), log);
        Assert.Equal("no single answer, WRONG 1; no single answer, several 2; no single answer, stopped 7; one answer, right 34; one answer, several 2; one answer, stopped 4", string.Join("; ", log.GroupBy(l => l.Split(':')[0]).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}")));
    }

    /// <summary>What is wrong is written beside the tests, in a text file with the name of the set.</summary>
    [Theory]
    [InlineData("ask-meaning.json", "809175 plans, 45 right, 0 of them refused, 0 wrong ones accepted, 0 questions without an outline")]
    [InlineData("ask-meaning-first.json", "840828 plans, 49 right, 0 of them refused, 0 wrong ones accepted, 2 questions without an outline")]
    [InlineData("ask-meaning-second.json", "843456 plans, 48 right, 0 of them refused, 0 wrong ones accepted, 3 questions without an outline")]
    public void A_plan_passes_only_if_it_means_what_was_asked(string file, string expected)
    {
        var log = new List<string>();
        var (plans, right, accepted, refused, none) = (0, 0, 0, 0, 0);
        foreach (var c in Cases(file))
        {
            if (AskOutline.Of(Guid.NewGuid(), c.Question, new(2026, 12, 24)) is not { Outline: { } outline } stopped) { none++; log.Add($"NO OUTLINE {c.Question}: {AskOutline.Of(Guid.NewGuid(), c.Question, new(2026, 12, 24)).Message}"); continue; }
            var j = Judge(c, outline);
            (plans, right, accepted, refused) = (plans + j.Plans, right + j.Right, accepted + j.Accepted.Count, refused + j.Refused.Count);
            if (j.Accepted.Count + j.Refused.Count > 0 || j.Right == 0) log.Add($"{c.Question} [{string.Join(' ', outline.Parts.Select(p => $"{p.Kind}:{p.Is}"))}]\n   right {j.Right}, REFUSED {j.Refused.Count}, ACCEPTED {j.Accepted.Count}: {string.Join(" ; ", j.Accepted.Take(6))}");
        }
        log.Add($"{plans} plans, {right} right, {refused} of them refused, {accepted} wrong ones accepted, {none} questions without an outline");
        System.IO.File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, $"{file}.txt"), log);
        Assert.Equal(expected, log[^1]);
    }
}
