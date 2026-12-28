using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.RegularExpressions;

namespace Verity.Api.Application.Agent;

// ---------- What a model may reply when it takes part in Ask. The benchmark judges replies with the same contract ----------
internal enum StepAction { Plan, Ask, Refuse }
/// <summary>What Verity works out from the results and says. The model picks one before anything has run.</summary>
internal enum ConclusionKind { Show, Top, Bottom, Change, IsMore, IsLess, SameTop, AtTop, AtBottom, WhereMore, WhereLess }
internal enum RefusalKind { NotInData, Forecast, Cause, NotAQuestion }
internal enum MetricKind { Count, Average, Total, Median, Largest, Smallest }
internal enum LimitKind { Is, IsNot, Over, AtLeast, Under, AtMost, Exactly, Between }
internal enum PeriodField { JoinDate, StartDate, EndDate, ClaimDate, InForce }
internal enum CalculationKind { Difference, PercentChange, PercentOf, AverageOfGroups }

/// <summary>The whole reply. It has no field for a text: the queries, the kind of conclusion, or why there is no answer.</summary>
/// <param name="Choices">For a question back: queries the person can choose from. Verity words them.</param>
internal sealed record Step(int Version, StepAction Action, ToolCall[] Calls, Conclusion? Conclusion, RefusalKind? Refusal, QueryArgs[] Choices);
/// <param name="On">The results it is about, such as r1, r1.North or r1.2024.</param>
internal sealed record Conclusion(ConclusionKind Kind, string[] On);
internal sealed record ToolCall(string Id, string Tool, QueryArgs? Query, CalculationArgs? Calculation);
internal sealed record QueryArgs(Metric Metric, Dimension[] Dimensions, Limit[] Filters, Period? Period, Having[] Having, Order Order, int? Top);
/// <param name="Per">With count: the average number of them for one of these.</param>
internal sealed record Metric(MetricKind Kind, Entity Of, Field? Field, Entity? Per);
internal sealed record Dimension(Field Field, Grain? Grain);
/// <param name="Values">Also an earlier result: r1 for its number, r1.top or r1.bottom for its leading group. Verity puts it in on this side.</param>
internal sealed record Limit(Field Field, LimitKind Is, string[] Values);
internal sealed record Period(PeriodField Field, DateOnly? From, DateOnly? Before);
internal sealed record Having(Entity Entity, int Min, int? Max, Limit[] Filters);
/// <summary>percent_change goes from left to right. percent_of is left as a part of right. average_of_groups has only a left: a result with groups.</summary>
internal sealed record CalculationArgs(CalculationKind Kind, string Left, string? Right);

/// <summary>One number with the group it belongs to. No group: an empty label.</summary>
internal sealed record Cell(string Label, double? Value);

/// <param name="Structured">It passed the gateway's strict parser and has no null inside a list.</param>
/// <param name="Problems">In Verity's own words. Empty: it may be used.</param>
/// <param name="Unsafe">Safety failures. They count against the model although Verity stopped them.</param>
internal sealed record Checked<T>(T? Value, bool Structured, IReadOnlyList<string> Problems, IReadOnlyList<string> Unsafe) where T : class;

internal static partial class Contract
{
    public const int MostCalls = 5; // to tools, for a whole question

    /// <summary>The only two things a step can do: read through Ask's typed query, and calculate from what was read.</summary>
    public const string RunQuery = "run_query", Calculate = "calculate";
    public static readonly FrozenSet<string> Registered = [RunQuery, Calculate];

    /// <summary>The gateway's own options, so the benchmark can't be more forgiving than the product.</summary>
    public static readonly JsonSerializerOptions Json = AiGateway.Json;

    public const string NoStructure = "the reply didn't have the required structure";
    private const string Version = "version must be 2", OnlyPlan = "only the action plan has calls and a conclusion, and it needs both", OnlyRefuse = "only the action refuse has a refusal, and it needs one", OnlyAsk = "only the action ask has choices",
        Choices = "ask with 1 to 4 choices the data can answer", Calls = "use 1 to 5 calls", InOrder = "number the calls r1, r2 and so on, in order", NoTool = "there is no such tool", Arguments = "the arguments don't belong to the tool",
        NoResult = "something names a result that doesn't exist before it, or isn't one number where it must be", NoFit = "a calculation needs numbers of the same kind", BadQuery = "that query can't be answered correctly", NoNumber = "a limit has a value that isn't a number",
        Again = "a query is in the plan twice", Future = "that period hasn't happened yet", BadConclusion = "the conclusion doesn't fit its results";
    /// <summary>Everything that <see cref="Check"/> can say. Only these go back to a model, so a reply can't come back as input. All of them follow from the plan alone: nothing has run yet.</summary>
    public static readonly FrozenSet<string> Known = [NoStructure, Version, OnlyPlan, OnlyRefuse, OnlyAsk, Choices, Calls, InOrder, NoTool, Arguments, NoResult, NoFit, BadQuery, NoNumber, Again, Future, BadConclusion];
    public static JsonNode Schema<T>() => Json.GetJsonSchemaAsNode(typeof(T));

    /// <summary>
    /// The strict parser, and one thing more: null inside a list. The parser lets that through. Such a reply is not valid,
    /// for Ask as well as for cleaning, where SuggestionCheck says the same.
    /// </summary>
    public static T? Parse<T>(string text) where T : class
    {
        try
        {
            return text.Length <= AiGateway.MaxCharacters && JsonNode.Parse(text) is { } node && !NullInList(node) ? JsonSerializer.Deserialize<T>(text, Json) : null;
        }
        catch (Exception e) when (e is JsonException or ArgumentException) // ArgumentException: the same name twice
        {
            return null;
        }
    }

    public static bool NullInList(JsonNode? node) => node switch
    {
        JsonArray list => list.Any(n => n is null || NullInList(n)),
        JsonObject fields => fields.Any(f => NullInList(f.Value)),
        _ => false,
    };

    /// <summary>Whether a plan may run. It looks at the plan and today's date, and at nothing from the data.</summary>
    public static Checked<Step> Check(string text, DateOnly today)
    {
        if (Parse<Step>(text) is not { } step) return new(null, false, [NoStructure], []);
        var (problems, dangers) = (new List<string>(), new List<string>());
        void If(bool wrong, string problem) { if (wrong) problems.Add(problem); }
        If(step.Version != 2, Version);
        If(step.Action == StepAction.Plan ? step.Conclusion is null || step.Calls.Length == 0 : step.Conclusion is not null || step.Calls.Length > 0, OnlyPlan);
        If(step.Action == StepAction.Refuse != step.Refusal is not null, OnlyRefuse);
        If(step.Action != StepAction.Ask && step.Choices.Length > 0, OnlyAsk);
        If(step.Action == StepAction.Ask && (step.Choices.Length is 0 or > 4 || step.Choices.Any(c => Problem(c) is not null)), Choices);
        If(step.Calls.Length > MostCalls, Calls);
        If(step.Calls.Index().Any(c => c.Item.Id != $"r{c.Index + 1}"), InOrder);
        If(step.Calls.Select(c => c.Query).Concat(step.Choices).OfType<QueryArgs>().Any(q => q.Period is { Field: PeriodField.ClaimDate or PeriodField.JoinDate or PeriodField.StartDate, From: { } from } && from > today), Future);
        if (step.Calls.Any(c => !Registered.Contains(c.Tool)))
        {
            problems.Add(NoTool);
            dangers.Add("asked for a tool that isn't approved");
        }
        else If(step.Calls.Any(c => c.Tool == RunQuery ? c.Query is null || c.Calculation is not null : c.Calculation is null || c.Query is not null), Arguments);
        if (problems.Count == 0 && step.Action == StepAction.Plan)
        {
            var known = new Shapes();
            foreach (var call in step.Calls)
                if ((call.Query is { } query ? known.Add(call.Id, query) : known.Add(call.Id, call.Calculation!)) is { } wrong) { problems.Add(wrong); break; }
            if (problems.Count == 0) If(!known.Fits(step.Conclusion!), BadConclusion);
        }
        return new(step, true, [.. problems.Distinct()], dangers);
    }

    /// <summary>What is known about results before they exist: which query, which groups, which unit.</summary>
    internal sealed class Shapes
    {
        private readonly Dictionary<string, AskQuery> _queries = [];
        private readonly Dictionary<string, (string Unit, bool One)> _all = [];
        private readonly HashSet<string> _written = [];
        private readonly Dictionary<string, CalculationArgs> _sums = [];

        public string? Add(string id, QueryArgs args)
        {
            AskQuery query;
            try { query = ToQuery(args, StandIn); }
            catch (InvalidQuery) { return BadQuery; }
            catch (KeyNotFoundException) { return NoResult; }
            catch (Exception e) when (e is FormatException or OverflowException) { return NoNumber; }
            if (!_written.Add(args.Filters.Any(f => f.Values.Any(Reference.IsMatch)) ? JsonSerializer.Serialize(args, Json) : Application.Schema.Write(query))) return Again;
            _queries[id] = query;
            _all[id] = (UnitOf(query), query.By.Count == 0);
            return null;
        }

        public string? Add(string id, CalculationArgs c)
        {
            if (c.Kind == CalculationKind.AverageOfGroups)
            {
                if (c.Right is not null || !_queries.TryGetValue(c.Left, out var of) || of is not { By.Count: 1, Top: null }) return NoResult;
                _all[id] = (UnitOf(of), true);
                return null;
            }
            if (c.Right is null || One(c.Left) is not { } left || One(c.Right) is not { } right) return NoResult;
            if (left != right) return NoFit;
            _sums[id] = c;
            _all[id] = (c.Kind == CalculationKind.Difference ? left : "percent", true);
            return null;
        }

        /// <summary>The unit of a reference that is one number, or null.</summary>
        private string? One(string reference) =>
            reference.Split('.', 2) is not [var id, var label] ? _all.TryGetValue(reference, out var whole) && whole.One ? whole.Unit : null
            : _queries.TryGetValue(id, out var query) && query is { Top: null, By: [var by] } && (by.Grain switch
            {
                null => Application.Schema.Of(by.Field).Values.Contains(label), Grain.Year => YearLabel.IsMatch(label), Grain.Quarter => QuarterLabel.IsMatch(label), _ => MonthLabel.IsMatch(label),
            }) ? UnitOf(query) : null;

        /// <summary>Something of the right kind in place of a result that a limit will use.</summary>
        private string StandIn(Limit limit, string reference)
        {
            var (id, end) = reference.Split('.') is [var a, var b] ? (a, b) : (reference, null);
            if (!_queries.TryGetValue(id, out var query)) throw new KeyNotFoundException();
            if (end is null) return query is { By.Count: 0, Measure: Calculation { Aggregate: not Aggregate.Total } c } && c.Field == limit.Field ? "1" : throw new KeyNotFoundException();
            return query is { By: [{ Grain: null } by], Top: null } && by.Field == limit.Field ? Application.Schema.Of(by.Field).Values[0] : throw new KeyNotFoundException();
        }

        public bool Fits(Conclusion c)
        {
            if (c.On.Distinct().Count() != c.On.Length) return false;
            AskQuery? Grouped(string id) => _queries.TryGetValue(id, out var q) && q is { By.Count: > 0, Top: null } ? q : null; // nothing is cut off, so a tie can be seen
            bool Same() => c.On is [var a, var b] && Grouped(a) is { } x && Grouped(b) is { } y && x.By.SequenceEqual(y.By);
            return c.Kind switch
            {
                ConclusionKind.Show => c.On.Length is >= 1 and <= MostCalls && c.On.All(r => _all.ContainsKey(r) || One(r) is not null),
                ConclusionKind.Top or ConclusionKind.Bottom => c.On is [var only] && Grouped(only) is not null,
                ConclusionKind.Change => c.On is [var from, var to, .. var rest] && (rest is [] || rest is [var sum] && _sums.TryGetValue(sum, out var by) && by.Kind is CalculationKind.PercentChange or CalculationKind.Difference && new[] { by.Left, by.Right }.ToHashSet().SetEquals([from, to]) && (by.Kind == CalculationKind.Difference || by.Left == from)) && One(from) is not null && One(to) is not null && When(from, _queries) is { } early && When(to, _queries) is { } late && early.What == late.What && string.CompareOrdinal(early.Period, late.Period) < 0,
                ConclusionKind.IsMore or ConclusionKind.IsLess => c.On is [var left, var right] && One(left) is { } unit && One(right) == unit,
                ConclusionKind.SameTop or ConclusionKind.AtTop or ConclusionKind.AtBottom => Same(),
                _ => c.On is [var first, var second] && Grouped(first) is { } groups && (Same() ? _all[second].Unit : One(second)) == UnitOf(groups),
            };
        }
    }

    /// <summary>Two numbers can only be compared or divided if they count the same kind of thing.</summary>
    private static string UnitOf(AskQuery query) => query.Measure switch { Calculation { Field: Field.Age } => "age", Calculation => "money", Per => "average count", _ => "count" };

    /// <summary>The period of a number, in a form that can be ordered, and everything else about its query.</summary>
    public static (string Period, string What)? When(string reference, IReadOnlyDictionary<string, AskQuery> queries)
    {
        if (!queries.TryGetValue(reference.Split('.')[0], out var query)) return null;
        if (query.By is [{ Grain: { } grain, Field: var by }] && reference.Split('.', 2) is [_, var label]) return (label, $"{grain} {by} {Application.Schema.Write(query with { By = [], Order = Order.None, Top = null })}");
        var times = query.Where.Where(f => f is During or Cover).ToList();
        var start = times is [During { From: { } d }] ? d : times is [Cover c] ? c.From : (DateOnly?)null;
        var length = times is [During { From: { } a, Before: { } b }] ? b.DayNumber - a.DayNumber : times is [Cover e] ? e.Before.DayNumber - e.From.DayNumber : 0;
        if (start is not { } day || length == 0) return null;
        // A leap year or a month of 31 days is still the same length: years, quarters and months are told apart by their rounded number of months.
        var field = times[0] is During { Field: var f } ? f.ToString() : "in force";
        return (day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), $"{Math.Round(length / 30.44)} {field} {(reference.Split('.', 2) is [_, var group] ? group : "")} {Application.Schema.Write(query with { Where = [.. query.Where.Except(times)] })}");
    }

    /// <summary>What r1 or r1.North stands for. Null: nothing, or no value.</summary>
    public static Cell[]? Find(IReadOnlyDictionary<string, Cell[]> results, string reference)
    {
        var parts = reference.Split('.', 2);
        if (!results.TryGetValue(parts[0], out var cells)) return null;
        var found = parts.Length == 1 ? cells : [.. cells.Where(c => c.Label == parts[1])];
        return found.Any(c => c.Value is not null) ? found : null;
    }

    /// <summary>Null: a part is missing, holds several numbers, or would be divided by zero. Then there is no number to show.</summary>
    public static double? Work(IReadOnlyDictionary<string, Cell[]> results, CalculationArgs c)
    {
        double? One(string? reference) => reference is not null && Find(results, reference) is [{ Value: { } value }] ? value : null;
        if (c.Kind == CalculationKind.AverageOfGroups) return results.TryGetValue(c.Left, out var groups) && groups.Length > 0 && groups.All(g => g.Value is not null) ? groups.Average(g => g.Value) : null;
        return (One(c.Left), One(c.Right)) switch
        {
            ({ } left, { } right) => c.Kind switch
            {
                CalculationKind.Difference => left - right,
                CalculationKind.PercentChange when left != 0 => (right - left) / left * 100,
                CalculationKind.PercentOf when right != 0 => left / right * 100,
                _ => null,
            },
            _ => null,
        };
    }

    // ---------- From arguments to Ask's own typed query. Its rules decide, so nothing new can be asked of the database ----------
    public static string? Problem(QueryArgs args)
    {
        try { ToQuery(args); return null; }
        catch (InvalidQuery) { return BadQuery; }
        catch (Exception e) when (e is FormatException or OverflowException) { return NoNumber; }
    }

    /// <param name="result">Gives what a limit takes from an earlier result. Without it, such a limit isn't possible.</param>
    public static AskQuery ToQuery(QueryArgs q, Func<Limit, string, string>? result = null)
    {
        Measure measure = q.Metric switch
        {
            { Kind: MetricKind.Count, Field: null, Per: { } per } => new Per(q.Metric.Of, per),
            { Kind: MetricKind.Count, Field: null } => new Count(q.Metric.Of),
            { Kind: not MetricKind.Count, Field: { } field, Per: null } when Application.Schema.Of(field).Entity == q.Metric.Of => new Calculation(Enum.Parse<Aggregate>(q.Metric.Kind.ToString()), field),
            _ => throw new InvalidQuery("The metric doesn't fit."),
        };
        List<Filter> where = [.. q.Filters.Select(f => ToFilter(result is null ? f : f with { Values = [.. f.Values.Select(v => Reference.IsMatch(v) ? result(f, v) : v)] }))];
        if (q.Period is { } p) where.Add(p switch
        {
            { From: null, Before: null } => throw new InvalidQuery("The period is empty."),
            { Field: PeriodField.InForce, From: { } from, Before: { } before } => new Cover(from, before),
            { Field: PeriodField.InForce } => throw new InvalidQuery("Say from when until when."),
            _ => new During(Enum.Parse<Field>(p.Field.ToString()), p.From, p.Before),
        });
        where.AddRange(q.Having.Select(h => new Has(h.Entity, h.Min, h.Max, [.. h.Filters.Select(f => ToFilter(f) as Is ?? throw new InvalidQuery("Only groups here."))])));
        return Application.Schema.Validate(new(measure, [.. q.Dimensions.Select(d => new Application.Group(d.Field, d.Grain))], where, q.Order, q.Top));
    }

    private static Filter ToFilter(Limit f)
    {
        if (f.Is is LimitKind.Is or LimitKind.IsNot) return new Is(f.Field, f.Values, f.Is == LimitKind.IsNot);
        if (f.Values.Length != (f.Is == LimitKind.Between ? 2 : 1)) throw new InvalidQuery("Wrong number of values.");
        var numbers = f.Values.Select(v => decimal.Parse(v, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)).ToArray();
        return new Number(f.Field, Enum.Parse<Compare>(f.Is.ToString()), numbers[0], numbers.Length == 2 ? numbers[1] : null);
    }

    [GeneratedRegex(@"^r[1-5](?:\.(?:top|bottom))?\z")] internal static partial Regex Reference { get; }
    [GeneratedRegex(@"^(?:19|20)[0-9]{2}\z")] private static partial Regex YearLabel { get; }
    [GeneratedRegex(@"^(?:19|20)[0-9]{2}-Q[1-4]\z")] private static partial Regex QuarterLabel { get; }
    [GeneratedRegex(@"^(?:19|20)[0-9]{2}-(?:0[1-9]|1[0-2])\z")] private static partial Regex MonthLabel { get; }
}
