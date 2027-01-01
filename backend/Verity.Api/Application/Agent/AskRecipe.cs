using System.Text.Json;
using System.Text.RegularExpressions;

namespace Verity.Api.Application.Agent;

/// <summary>What can be measured: every measure that exists, so none can belong to the wrong table.</summary>
internal enum What
{
    CountCustomers, CountPolicies, CountClaims, PoliciesPerCustomer, ClaimsPerCustomer, ClaimsPerPolicy,
    AveragePremium, TotalPremium, MedianPremium, LargestPremium, SmallestPremium, AverageAmount, TotalAmount, MedianAmount, LargestAmount, SmallestAmount, AverageAge, TotalAge, MedianAge, LargestAge, SmallestAge,
}
/// <summary>The kinds of answer. Each has one way to be worked out, and that is Verity's part.</summary>
internal enum Shape { Show, Highest, Lowest, Share, Difference, Change, IsMore, IsLess, SameHighest, AtHighest, AtLowest, WhereMore, WhereLess, WhereAboveAverage, WhereBelowAverage, RecordsAbove, RecordsBelow, Cannot }
internal enum By { Region, AgeGroup, Gender, Type, Status, Year, Quarter, Month }

/// <summary>
/// What a model says about a question: what kind of answer is wanted, of which one or two measures, and by which group. Verity writes the queries, puts the names of the limits in, calculates and concludes.
/// So there are no ids to connect, no empty fields to get right, no step to repeat, and no query to mix with a calculation.
/// </summary>
internal sealed record Recipe(int Version, Shape Shape, What First, What? Second, By? Group)
{
    public const string Apart = "the parts of the recipe don't belong together";
    public const string PromptVersion = "ask-recipe-2";
    public static readonly string Prompt = SuggestionService.ReadPrompt(PromptVersion);

    /// <summary>The plan for it, or null if the parts don't belong together. Contract.Check still decides about that plan, and then Contract.Strays.</summary>
    public Step? Plan(AskOutline outline)
    {
        var (calls, sides, whole) = (new List<ToolCall>(), outline.Filters.Sides.Keys.Order(StringComparer.Ordinal).ToArray(), outline.Filters.Whole);
        var second = Second ?? First;
        string Query(What what, string? side = null, bool grouped = true, params Earlier[] earlier)
        {
            var metric = Metric(what);
            Dimension[] by = !grouped || Group is not { } g ? [] : g < By.Year ? [new(Enum.Parse<Field>(g.ToString()), null)] : [new(Date(metric.Of), Enum.Parse<Grain>(g.ToString()))];
            var order = by.Length == 0 ? Order.None : Shape is Shape.Lowest or Shape.AtLowest ? Order.Low : Shape == Shape.Show ? Order.None : Order.High;
            return Add(new($"r{calls.Count + 1}", Contract.RunQuery, new(metric, by, side is null ? [] : [side], earlier, order), null));
        }
        string Work(CalculationKind kind, string left, string? right = null) => Add(new($"r{calls.Count + 1}", Contract.Calculate, null, new(kind, left, right)));
        string Add(ToolCall call) { calls.Add(call); return call.Id; }
        Field Date(Entity of) => outline.Parts.Any(p => p is { Kind: "field", Is: "end_date" }) ? Field.EndDate : of switch { Entity.Customers => Field.JoinDate, Entity.Policies => Field.StartDate, _ => Field.ClaimDate };
        // The two numbers of a comparison: two measures, a part and the whole, or two sides
        (string, string)? Two(bool grouped = true) => sides switch
        {
            [] when Second is not null => (Query(First, null, grouped), Query(second, null, grouped)),
            [var part] when whole => (Query(First, part, grouped), Query(second, null, grouped)),
            [var one, var other] => (Query(First, one, grouped), Query(second, other, grouped)),
            _ => null,
        };
        Step? End(ConclusionKind kind, params string[] on) => new(3, StepAction.Plan, [.. calls], new(kind, on), null, []);

        if (Version != 1) return null;
        if (Shape == Shape.Cannot) return new(3, StepAction.Refuse, [], null, RefusalKind.NotInData, []);
        if (Second == First) return (this with { Second = null }).Plan(outline);
        var parts = AskIntent.Plain(outline.Parts);
        var gap = AskIntent.Gap(parts); // whether the difference is asked for, so Verity adds it or leaves it out
        switch (Shape)
        {
            case Shape.Show when gap && !whole && Group is null && (sides.Length == 2 && Second is null || sides.Length == 0 && Second is not null): return Again(Shape.Difference);
            case Shape.Difference when !gap && !whole && Group is null && sides.Length == 2 && Second is null: return Again(Shape.Show);
            case Shape.Show when Group is not null && Second is null && sides.Length == 0 && AskIntent.End(parts) is { } end: return Again(end); // a list holds the answer, and doesn't name it
            case Shape.Show:
                if (whole) return null;
                foreach (var what in Second is { } more ? [First, more] : new[] { First }) foreach (var side in sides.Length == 0 ? [null] : sides.Cast<string?>()) Query(what, side);
                return End(ConclusionKind.Show, [.. calls.Select(c => c.Id)]);
            case Shape.Highest or Shape.Lowest or Shape.AtHighest or Shape.AtLowest when Group is not null && outline.Filters.Rank is null && !parts.Any(p => p is { Kind: "compare", Is: "highest" or "lowest" } or { Kind: "link", Is: "which" }): return Again(Shape.Show); // "the largest claim by status" is a number for each
            case Shape.Highest or Shape.Lowest when Group is not null && Second is null && sides.Length == 0:
                return outline.Filters.Rank is not null ? Again(Shape.Show) : End(Shape == Shape.Highest ? ConclusionKind.Top : ConclusionKind.Bottom, Query(First));
            case Shape.Share when Group is null && Two() is var (part, all): return End(ConclusionKind.Show, Work(CalculationKind.PercentOf, part, all));
            case Shape.Difference when Group is null && Two() is var (left, right): return End(ConclusionKind.Show, left, right, Work(CalculationKind.Difference, right, left));
            case Shape.Change when Group is null && Second is null && sides is ["t1", "t2"]:
                var (from, to) = (Query(First, "t1"), Query(First, "t2"));
                return outline.Parts.Any(p => p is { Kind: "measure", Is: "percent_change" or "percent" }) ? End(ConclusionKind.Change, from, to, Work(CalculationKind.PercentChange, from, to)) : End(ConclusionKind.Change, from, to);
            case Shape.IsMore or Shape.IsLess when Group is null && Two() is var (one, than): return End(Shape == Shape.IsMore ? ConclusionKind.IsMore : ConclusionKind.IsLess, one, than);
            case Shape.SameHighest or Shape.AtHighest or Shape.AtLowest or Shape.WhereMore or Shape.WhereLess when Group is not null && Two() is var (first, other):
                return End(Shape switch { Shape.SameHighest => ConclusionKind.SameTop, Shape.AtHighest => ConclusionKind.AtTop, Shape.AtLowest => ConclusionKind.AtBottom, Shape.WhereMore => ConclusionKind.WhereMore, _ => ConclusionKind.WhereLess }, first, other);
            case Shape.WhereAboveAverage or Shape.WhereBelowAverage when Group is not null && Second is null && sides.Length == 0:
                var groups = Query(First);
                return End(Shape == Shape.WhereAboveAverage ? ConclusionKind.WhereMore : ConclusionKind.WhereLess, groups, Work(CalculationKind.AverageOfGroups, groups));
            case Shape.RecordsAbove or Shape.RecordsBelow when Second is not null && Metric(second).Field is { } field && sides.Length == 0:
                var average = Query(second, null, false);
                return End(ConclusionKind.Show, Query(First, null, true, new Earlier(field, Shape == Shape.RecordsAbove ? EarlierKind.Over : EarlierKind.Under, average)));
            default: return null;
        }
        Step? Again(Shape shape) => (this with { Shape = shape }).Plan(outline);
    }

    /// <summary>
    /// Every meaning that the question can have: all recipes about its measures and its group, tried one by one, and kept if the plan passes the checks that a model's plan has to pass. So a model could never add one.
    /// One: that is the answer, and no model is needed. None: no model's plan would pass either. Several: somebody has to choose.
    /// </summary>
    public static IReadOnlyList<Step> Meanings(AskOutline outline)
    {
        var intent = AskIntent.Of(AskIntent.Plain(outline.Parts));
        var measures = Enum.GetValues<What>().Select(what => (What: what, At: intent.Measures.FirstOrDefault(w => w.Is(new(Metric(what), [], [], [], Order.None)))?.At))
            .Where(m => !intent.Settled || m.At is not null).OrderBy(m => m.At ?? int.MaxValue).Select(m => m.What).ToList(); // in the order of the question, which is also the order of the answer
        By?[] groups = [null, .. Enum.GetValues<By>().Where(b => outline.Parts.Any(p => p.Kind == "group" && p.Is == DataSummary.Named(b))).Select(b => (By?)b)];
        var (found, seen) = (new List<Step>(), new HashSet<string>());
        foreach (var shape in Enum.GetValues<Shape>()) foreach (var first in measures) foreach (var second in measures.Select(m => (What?)m).Prepend(null)) foreach (var group in groups)
        {
            var recipe = new Recipe(1, shape, first, second, group);
            if (recipe.Plan(outline) is not { Action: StepAction.Plan } step || !seen.Add(Meaning(step))) continue;
            if (Contract.Check(JsonSerializer.Serialize(step, Contract.Json), outline).Problems.Count > 0 || Contract.Strays(step, outline).Count > 0 || Contract.Bound(outline, step) is null) continue;
            found.Add(step);
            if (recipe.Turned()?.Plan(outline) is { } turned) seen.Add(Meaning(turned)); // says the same
        }
        return found;
    }

    /// <summary>A plan without the order of its groups, which changes nothing that it says.</summary>
    internal static string Meaning(Step step) => JsonSerializer.Serialize(step with { Calls = [.. step.Calls.Select(c => c.Query is null ? c : c with { Query = c.Query with { Order = Order.None } })] }, Contract.Json);

    /// <summary>"A is more than B" is "B is less than A", and two numbers can be shown in any order. Null: it can't be turned around.</summary>
    internal Recipe? Turned() => Second is not { } second ? null : Shape switch
    {
        Shape.Show or Shape.Difference or Shape.SameHighest => Shape,
        Shape.IsMore => Shape.IsLess, Shape.IsLess => Shape.IsMore, Shape.WhereMore => Shape.WhereLess, Shape.WhereLess => Shape.WhereMore,
        _ => (Shape?)null,
    } is { } shape ? this with { Shape = shape, First = second, Second = First } : null;

    /// <summary>
    /// The numbers that the question names, each on its own with its limits and its group. When no plan is good enough, the person can choose one of them, and Ask answers it without AI.
    /// They come from the question and from no model, so they are never shown as its answer.
    /// </summary>
    public static IReadOnlyList<AskQuery> Offers(AskOutline outline)
    {
        var (parts, groups) = (AskIntent.Plain(outline.Parts), outline.Parts.Where(p => p.Kind == "group").Select(p => p.Is).Distinct().ToList());
        By? group = groups is [var only] && Enum.TryParse<By>(only.Replace("_", ""), true, out var by) ? by : null;
        if (groups.Count > 0 && group is null) return [];
        return [.. AskIntent.Of(parts).Measures.Where(w => w.Needed)
            .SelectMany(w => Enum.GetValues<What>().Where(what => w.Is(new(Metric(what), [], [], [], Order.None))))
            .Select(what => new Recipe(1, Shape.Show, what, null, group).Plan(outline)).OfType<Step>()
            .SelectMany(step => Contract.Bound(outline, step) ?? []).DistinctBy(Schema.Write).Take(4)];
    }

    private static Metric Metric(What what) => what switch
    {
        What.CountCustomers => new(MetricKind.Count, Entity.Customers, null, null),
        What.CountPolicies => new(MetricKind.Count, Entity.Policies, null, null),
        What.CountClaims => new(MetricKind.Count, Entity.Claims, null, null),
        What.PoliciesPerCustomer => new(MetricKind.Count, Entity.Policies, null, Entity.Customers),
        What.ClaimsPerCustomer => new(MetricKind.Count, Entity.Claims, null, Entity.Customers),
        What.ClaimsPerPolicy => new(MetricKind.Count, Entity.Claims, null, Entity.Policies),
        _ => Words.Split(what.ToString()) is [_, var kind, var field, ..] && Enum.Parse<Field>(field) is var f ? new(Enum.Parse<MetricKind>(kind), Schema.Of(f).Entity, f, null) : throw new InvalidOperationException(),
    };
    private static readonly Regex Words = new("([A-Z][a-z]+)([A-Z][a-z]+)");
}
