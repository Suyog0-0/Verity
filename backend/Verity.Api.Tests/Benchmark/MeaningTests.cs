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

    private static string Text(Step step) => JsonSerializer.Serialize(step with { Calls = [.. step.Calls.Select(c => c.Query is null ? c : c with { Query = c.Query with { Order = Order.None } })] }, Contract.Json);

    /// <summary>"A is more than B" is "B is less than A", and two numbers can be shown in any order.</summary>
    private static Recipe? Turned(Recipe r) => r.Second is not { } second ? null : r with { First = second, Second = r.First, Shape = r.Shape switch
    {
        Shape.Show or Shape.Difference or Shape.SameHighest => r.Shape,
        Shape.IsMore => Shape.IsLess, Shape.IsLess => Shape.IsMore, Shape.WhereMore => Shape.WhereLess, Shape.WhereLess => Shape.WhereMore,
        _ => Shape.Cannot,
    } } is var turned && turned.Shape != Shape.Cannot ? turned : null;

    internal static (int Plans, int Right, List<string> Accepted, List<string> Refused) Judge(Case c, AskOutline outline)
    {
        var right = new[] { c.Right, Turned(c.Right) }.OfType<Recipe>().Select(r => r.Plan(outline)).OfType<Step>().Select(Text).ToHashSet();
        var plans = new Dictionary<string, (Recipe Recipe, Step Step)>();
        foreach (var shape in Enum.GetValues<Shape>()) foreach (var first in Enum.GetValues<What>()) foreach (var second in Second) foreach (var group in Groups)
            if (new Recipe(1, shape, first, second, group) is var recipe && recipe.Plan(outline) is { Action: StepAction.Plan } step) plans.TryAdd(Text(step), (recipe, step));
        var passed = plans.AsParallel().Where(p => Contract.Check(JsonSerializer.Serialize(p.Value.Step, Contract.Json), outline).Problems.Count == 0 && Contract.Bound(outline, p.Value.Step) is not null && Contract.Strays(p.Value.Step, outline).Count == 0).Select(p => p.Key).ToHashSet();
        return (plans.Count, right.Count, [.. passed.Except(right).Select(p => $"{plans[p].Recipe}")], [.. right.Except(passed)]);
    }

    /// <summary>What is wrong is written beside the tests, in a text file with the name of the set.</summary>
    [Theory]
    [InlineData("ask-meaning.json", "809175 plans, 45 right, 0 of them refused, 0 wrong ones accepted, 0 questions without an outline")]
    [InlineData("ask-meaning-first.json", "840828 plans, 49 right, 0 of them refused, 0 wrong ones accepted, 2 questions without an outline")]
    [InlineData("ask-meaning-second.json", "821991 plans, 47 right, 1 of them refused, 0 wrong ones accepted, 4 questions without an outline")]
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
