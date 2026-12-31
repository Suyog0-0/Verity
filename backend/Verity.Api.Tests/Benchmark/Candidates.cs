using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Verity.Api.Application;
using Verity.Api.Application.Agent;

namespace Verity.Api.Tests.Benchmark;

// Two smaller contracts, tried here before they may replace anything. NO MODEL HAS SEEN THEM and the product doesn't use them. Explained in docs/v3/architecture-reassessment.md.

/// <summary>What a choice of a column rests on, worked out by Verity from the facts and never by the model.</summary>
internal enum Standing { Supported, Ambiguous, Unsupported, Invalid }

/// <summary>
/// Data Preparation. The facts stand under the column they are about, the model only names a column, and Verity adds the evidence. So a fact about another column can't become evidence: there is no place to write one.
/// What Verity can settle itself isn't asked, and neither is a question whose fitting column was kept back.
/// </summary>
internal static partial class Columns
{
    public const string Prompt = "cleaning-columns-1", Unclear = "unclear";

    /// <param name="Asked">What a model would get, with the columns it may choose.</param>
    /// <param name="Settled">Exactly one column of the file holds such values, and they fit no other field.</param>
    /// <param name="Left">The person decides: no choice that remains differs from the others. With those choices, because the comparison of the prompts asks about them too.</param>
    public sealed record Round(DataSummary Summary, Dictionary<SummaryQuestion, string[]> Asked, Dictionary<SummaryQuestion, string> Settled, Dictionary<SummaryQuestion, string[]> Left)
    {
        /// <summary>The same facts and names as today's input, in another order. Nothing else leaves.</summary>
        public string Input => JsonSerializer.Serialize(Asked.GroupBy(a => a.Key.Dataset).Select(d => new
        {
            dataset = d.Key,
            columns = d.SelectMany(a => a.Value).Distinct().Order(StringComparer.Ordinal).ToDictionary(c => c, c => Facts(Summary, d.Key, c).Select(f => f.Says)),
            questions = d.ToDictionary(a => a.Key.Id, a => new { field = a.Key.Field, choices = a.Value }),
        }), Contract.Json);

        /// <summary>Every question has its own field and its own list, so none can be left out, answered twice, or answered with a column that wasn't offered.</summary>
        public JsonObject Form => Object(Asked.Select(a => (a.Key.Id, (JsonNode)new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. a.Value.Append(Unclear).Select(c => (JsonNode)c)]) })));
        private static JsonObject Object(IEnumerable<(string Name, JsonNode Form)> fields) => new()
            { ["type"] = "object", ["properties"] = new JsonObject(fields.Select(f => KeyValuePair.Create(f.Name, (JsonNode?)f.Form))), ["required"] = new JsonArray([.. fields.Select(f => (JsonNode)f.Name)]), ["additionalProperties"] = false };
    }

    private static IEnumerable<SummaryFact> Facts(DataSummary s, string dataset, string choice) => s.Facts.Where(f => Column.Matches(choice).Any(c => f.About.Contains($"{dataset}.{c.Value}")));

    public static Round Of(DataSummary summary)
    {
        // Counted from the question itself, so also for a column that was kept from the model. This stays here.
        var fitting = summary.Questions.ToDictionary(q => q, q => DataSummary.Choices(q.Behind[0]).Where(c => Whole.IsMatch(c.Value) && Fit.Match(c.Detail) is { Success: true } m
            && int.Parse(m.Groups[1].Value) is var n && n >= DataSummary.LeastRows && 2 * n >= int.Parse(m.Groups[2].Value)).Select(c => c.Value).ToArray());
        var settled = fitting.Where(f => f.Value is [var one] && fitting.Count(o => o.Key.Dataset == f.Key.Dataset && o.Value.Contains(one)) == 1).ToDictionary(f => f.Key, f => f.Value[0]);
        var (asked, left) = (new Dictionary<SummaryQuestion, string[]>(), new Dictionary<SummaryQuestion, string[]>());
        foreach (var q in summary.Questions.Where(q => !settled.ContainsKey(q)))
        {
            string[] free = [.. q.Choices.Keys.Where(c => !settled.Any(s => s.Key.Dataset == q.Dataset && Column.Matches(c).Any(m => m.Value == s.Value)))];
            // If something fits, a column that doesn't fit isn't the answer. If all that fits was kept back, the answer isn't among the choices.
            if (fitting[q].Length > 0) free = [.. free.Where(c => !Whole.IsMatch(c) || fitting[q].Contains(c))];
            if (free.Any(c => Judge(summary, q, c, free) == Standing.Supported)) asked[q] = free; else left[q] = free;
        }
        return new(summary, asked, settled, left);
    }

    public static Standing Judge(DataSummary summary, SummaryQuestion q, string choice, IEnumerable<string> offered) => !offered.Contains(choice) ? Standing.Invalid
        : !Facts(summary, q.Dataset, choice).Any() ? Standing.Unsupported
        : summary.Alike(q, choice).Intersect(offered).Any() ? Standing.Ambiguous : Standing.Supported;

    /// <summary>The model's choices, or null for a reply without the required form. The provider holds the model to the form, and this doesn't rely on it.</summary>
    public static Dictionary<SummaryQuestion, string>? Read(string text, Round round)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: new() { AllowDuplicateProperties = false }) is JsonObject o && o.Count == round.Asked.Count
                && round.Asked.All(a => o[a.Key.Id] is JsonValue v && v.TryGetValue(out string? c) && (c == Unclear || a.Value.Contains(c))) ? round.Asked.ToDictionary(a => a.Key, a => o[a.Key.Id]!.GetValue<string>()) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The reply as the product stores it today, for the same check, the same page and the same approval by a person. The evidence and every sentence are Verity's.
    /// A guess between columns with the same facts becomes an open question. So does a column that two questions want.
    /// </summary>
    public static SuggestionReply Reply(Round round, Dictionary<SummaryQuestion, string> picks)
    {
        var (answers, unclear) = (new List<SuggestedAnswer>(), new List<UnclearQuestion>());
        foreach (var (q, choice) in picks)
        {
            var twice = picks.Any(p => p.Key != q && p.Key.Dataset == q.Dataset && p.Value == choice);
            if (choice != Unclear && !twice && Judge(round.Summary, q, choice, round.Asked[q]) == Standing.Supported)
                answers.Add(new(q.Id, [choice], q.Choices[choice], [.. Facts(round.Summary, q.Dataset, choice).Take(12).Select(f => f.Id)], "The facts about this column fit the field best.", 0)); // 0: this form asks for no confidence
            else unclear.Add(new(q.Id, $"Which column holds {q.Field}?", "The facts fit several columns, or none."));
        }
        return new(SuggestionCheck.Version, [.. answers], [], [.. unclear], []);
    }

    [GeneratedRegex("c[0-9]+")] private static partial Regex Column { get; }
    [GeneratedRegex(@"^c[0-9]+\z")] private static partial Regex Whole { get; }
    [GeneratedRegex("^([0-9]+) of ([0-9]+) rows look like")] private static partial Regex Fit { get; }
}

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
/// Ask. The model says what kind of answer is wanted, of which one or two measures, and by which group. Verity writes the queries, puts the names of the limits in, calculates and concludes.
/// So there are no ids to connect, no empty fields to get right, no step to repeat, and no query to mix with a calculation.
/// </summary>
internal sealed record Recipe(int Version, Shape Shape, What First, What? Second, By? Group)
{
    public const string Prompt = "ask-recipe-1";

    /// <summary>The plan of today for it, or null if the parts don't belong together. Contract.Check still decides about that plan, and then Contract.Strays.</summary>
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
        switch (Shape)
        {
            case Shape.Show:
                if (whole) return null;
                foreach (var what in Second is { } more ? [First, more] : new[] { First }) foreach (var side in sides.Length == 0 ? [null] : sides.Cast<string?>()) Query(what, side);
                return End(ConclusionKind.Show, [.. calls.Select(c => c.Id)]);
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
