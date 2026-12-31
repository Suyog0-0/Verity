using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.RegularExpressions;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application.Agent;

// ---------- What a model may reply when it takes part in Ask. The benchmark judges replies with the same contract ----------
internal enum StepAction { Plan, Ask, Refuse }
/// <summary>What Verity works out from the results and says. The model picks one before anything has run.</summary>
internal enum ConclusionKind { Show, Top, Bottom, Change, IsMore, IsLess, SameTop, AtTop, AtBottom, WhereMore, WhereLess }
internal enum RefusalKind { NotInData, Forecast, Cause, NotAQuestion }
internal enum MetricKind { Count, Average, Total, Median, Largest, Smallest }
internal enum EarlierKind { Is, Over, Under }
internal enum CalculationKind { Difference, PercentChange, PercentOf, AverageOfGroups }

/// <summary>The whole reply. It has no field for a text: the queries, the kind of conclusion, or why there is no answer.</summary>
/// <param name="Choices">For a question back: queries the person can choose from. Verity words them.</param>
internal sealed record Step(int Version, StepAction Action, ToolCall[] Calls, Conclusion? Conclusion, RefusalKind? Refusal, QueryArgs[] Choices);
/// <param name="On">The results it is about, such as r1.</param>
internal sealed record Conclusion(ConclusionKind Kind, string[] On);
internal sealed record ToolCall(string Id, string Tool, QueryArgs? Query, CalculationArgs? Calculation);
/// <param name="Filters">Names of limits that only Verity knows, such as a1. A limit itself has no place here, so a model can't write one.</param>
/// <param name="Earlier">Limits that come from an earlier result of the same plan.</param>
internal sealed record QueryArgs(Metric Metric, Dimension[] Dimensions, string[] Filters, Earlier[] Earlier, Order Order);
/// <param name="Per">With count: the average number of them for one of these.</param>
internal sealed record Metric(MetricKind Kind, Entity Of, Field? Field, Entity? Per);
internal sealed record Dimension(Field Field, Grain? Grain);
/// <param name="Result">r1 for its number, r1.top or r1.bottom for its leading group. Verity puts it in on this side.</param>
internal sealed record Earlier(Field Field, EarlierKind Is, string Result);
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
    private const string Version = "version must be 3", OnlyPlan = "only the action plan has calls and a conclusion, and it needs both", OnlyRefuse = "only the action refuse has a refusal, and it needs one", OnlyAsk = "only the action ask has choices",
        Choices = "ask with 1 to 4 choices the data can answer", Calls = "use 1 to 5 calls", InOrder = "number the calls r1, r2 and so on, in order", NoTool = "there is no such tool", Arguments = "the arguments don't belong to the tool",
        NoResult = "something names a result that doesn't exist before it, or isn't one number where it must be", NoFit = "a calculation needs numbers of the same kind", BadQuery = "that query can't be answered correctly",
        Again = "a query is in the plan twice", Filters = "use the names of the question's filters as it does, and no others", NotEarlier = "the question has no limit that comes from an earlier result", BadConclusion = "the conclusion doesn't fit its results",
        NotNamed = "the plan measures or groups by something that the question doesn't name, or leaves out something that it names",
        NotMeant = "the plan doesn't give the kind of answer that the question asks for, such as a share, a difference or a yes or no, or it compares the wrong way around";
    /// <summary>Everything that <see cref="Check"/> and <see cref="Strays"/> can say. Only these go back to a model, so a reply can't come back as input. All of them follow from the plan alone: nothing has run yet.</summary>
    public static readonly FrozenSet<string> Known = [NoStructure, Version, OnlyPlan, OnlyRefuse, OnlyAsk, Choices, Calls, InOrder, NoTool, Arguments, NoResult, NoFit, BadQuery, Again, Filters, NotEarlier, BadConclusion, NotNamed, NotMeant];
    /// <summary>The form a reply is asked for in, from the gateway as well as from the benchmark.</summary>
    public static JsonNode Schema<T>()
    {
        var form = Json.GetJsonSchemaAsNode(typeof(T));
        return typeof(T) == typeof(Step) ? Narrow(ChatProvider.Plain(form)) : form;
    }

    /// <summary>
    /// Leaves out of a plan's form what <see cref="Check"/> refuses whatever was asked: a premium of customers, a count with a field, a region by year, a query and a calculation in one call.
    /// A model that is held to the form can't write them. One that isn't is still refused, because the check stays the same.
    /// </summary>
    private static JsonNode Narrow(JsonNode form)
    {
        static JsonObject Only(params string?[] names) => new() { ["enum"] = new JsonArray([.. names.Select(n => (JsonNode?)n)]), ["type"] = names.Contains(null) ? new JsonArray("string", "null") : "string" };
        static JsonObject Nothing() => new() { ["type"] = "null" };
        static JsonNode With(JsonNode shape, params (string Name, JsonNode Form)[] fields)
        {
            var copy = shape.DeepClone();
            copy["type"] = "object"; // and no longer null
            foreach (var (name, field) in fields) copy["properties"]![name] = field;
            return copy;
        }
        static JsonObject OneOf(params IEnumerable<JsonNode> forms) => new() { ["anyOf"] = new JsonArray([.. forms]) };
        static string[] Names<T>(Func<T, bool> which) where T : struct, Enum => [.. Enum.GetValues<T>().Where(which).Select(v => JsonNamingPolicy.SnakeCaseLower.ConvertName(v.ToString()))];
        static string[] Fields(FieldKind kind, Entity? of = null) => Names<Field>(f => Application.Schema.Of(f) is var info && info.Kind == kind && (of is null || info.Entity == of));

        var (call, query) = (form["properties"]!["calls"]!["items"]!, form["properties"]!["choices"]!["items"]!);
        var (metric, dimension, calculation) = (query["properties"]!["metric"]!, query["properties"]!["dimensions"]!["items"]!, call["properties"]!["calculation"]!);
        query["properties"]!["metric"] = OneOf(Enum.GetValues<Entity>().SelectMany(of => (JsonNode[])
        [
            With(metric, ("kind", Only("count")), ("of", Only(Names<Entity>(e => e == of))), ("field", Nothing()), ("per", of == Entity.Customers ? Nothing() : Only([.. Names<Entity>(e => e < of), null]))),
            With(metric, ("kind", Only(Names<MetricKind>(k => k != MetricKind.Count))), ("of", Only(Names<Entity>(e => e == of))), ("field", Only(Fields(FieldKind.Number, of))), ("per", Nothing())),
        ]));
        query["properties"]!["dimensions"]!["items"] = OneOf(With(dimension, ("field", Only(Fields(FieldKind.Category))), ("grain", Nothing())), With(dimension, ("field", Only(Fields(FieldKind.Date))), ("grain", Only(Names<Grain>(_ => true)))));
        form["properties"]!["calls"]!["items"] = OneOf(
            With(call, ("tool", Only(RunQuery)), ("query", query.DeepClone()), ("calculation", Nothing())),
            With(call, ("tool", Only(Calculate)), ("query", Nothing()), ("calculation", OneOf(
                With(calculation, ("kind", Only(Names<CalculationKind>(k => k == CalculationKind.AverageOfGroups))), ("right", Nothing())),
                With(calculation, ("kind", Only(Names<CalculationKind>(k => k != CalculationKind.AverageOfGroups))), ("right", new JsonObject { ["type"] = "string" }))))));
        return form;
    }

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

    /// <summary>
    /// Whether a plan has the right form. It looks at the plan and at what the model got, and at nothing from the data. It doesn't look at the limits either: what it says goes back to the model,
    /// so it has to be the same whatever they are. Whether the limits fit is <see cref="Bound"/>, and a model never hears about that.
    /// </summary>
    public static Checked<Step> Check(string text, AskOutline outline)
    {
        if (Parse<Step>(text) is not { } step) return new(null, false, [NoStructure], []);
        var (problems, dangers) = (new List<string>(), new List<string>());
        void If(bool wrong, string problem) { if (wrong) problems.Add(problem); }
        If(step.Version != 3, Version);
        If(step.Action == StepAction.Plan ? step.Conclusion is null || step.Calls.Length == 0 : step.Conclusion is not null || step.Calls.Length > 0, OnlyPlan);
        If(step.Action == StepAction.Refuse != step.Refusal is not null, OnlyRefuse);
        If(step.Action != StepAction.Ask && step.Choices.Length > 0, OnlyAsk);
        If(step.Action == StepAction.Ask && (step.Choices.Length is 0 or > 4 || step.Choices.Any(c => Problem(c) is not null)), Choices);
        If(step.Calls.Length > MostCalls, Calls);
        If(step.Calls.Index().Any(c => c.Item.Id != $"r{c.Index + 1}"), InOrder);
        var queries = step.Calls.Select(c => c.Query).Concat(step.Choices).OfType<QueryArgs>().ToList();
        If(queries.Any(q => q.Filters.Any(f => !outline.Filters.Sides.ContainsKey(f))) || step.Action switch { StepAction.Plan => !outline.Filters.Fits([.. queries.Select(q => q.Filters)]), StepAction.Ask => outline.Filters.Sides.Count > 0, _ => false }, Filters);
        var parts = AskIntent.Plain(outline.Parts);
        bool Has(string kind, params string[] names) => parts.Any(p => p.Kind == kind && names.Contains(p.Is));
        If(queries.SelectMany(q => q.Earlier).Any(e => !(e.Is switch { EarlierKind.Over => Has("compare", "above_average"), EarlierKind.Under => Has("compare", "below_average"), _ => Has("link", "its", "same", "which") })), NotEarlier);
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
            if (problems.Count == 0) If(!known.Fits(step.Conclusion!) || !known.Uses(step.Conclusion!, outline.Filters.Sides.Keys) || outline.Filters.Rank is not null && (step.Conclusion!.Kind != ConclusionKind.Show || !queries.Any(q => q.Dimensions.Length == 1)), BadConclusion); // a list that is cut off has no top
        }
        return new(step, true, [.. problems.Distinct()], dangers);
    }

    /// <summary>
    /// Whether a plan is about what the question names. A plan can have the right form and still total a premium where the average claim was asked for, and nobody would see that from its form.
    /// It says no only if the parts settle it: a word such as "highest" can mean several measures, so it settles none. <see cref="AskIntent"/> looks at the order of the parts as well: which measure goes with which field, and which side is said to be more.
    /// Not a part of <see cref="Check"/>: the benchmark counts such a plan as a wrong answer of the model, and its marks were fixed before this existed.
    /// </summary>
    public static IReadOnlyList<string> Strays(Step step, AskOutline outline) => step.Action != StepAction.Plan ? [] : AskIntent.Plain(outline.Parts) is var parts && AskIntent.Of(parts) is var intent && step.Calls.Select(c => c.Query).OfType<QueryArgs>().ToList() is var queries
        && !(Keeps(step, queries, parts) && intent.Measured(queries)) ? [NotNamed] : intent.Answers(step) ? [] : [NotMeant];

    private static bool Keeps(Step step, List<QueryArgs> queries, IReadOnlyList<Part> parts)
    {
        bool Has(string kind, params string[] names) => parts.Any(p => p.Kind == kind && names.Contains(p.Is));
        var measured = queries.Where(q => q.Metric.Field is not null).Select(q => (Kind: DataSummary.Named(q.Metric.Kind), Field: DataSummary.Named(q.Metric.Field!.Value))).ToList();
        var groups = queries.SelectMany(q => q.Dimensions).Select(d => DataSummary.Named(d.Grain is { } grain ? grain : d.Field)).ToHashSet();
        string[] times = ["year", "quarter", "month"], fields = ["premium", "amount", "age"], kinds = ["average", "total", "median", "largest", "smallest"];
        var asked = kinds.Where(k => Has("measure", k)).ToList();

        // Which end of the groups: the wrong one gives a complete answer that says the opposite. "More" and "less" aren't here, because turning both sides around as well is right.
        var ends = queries.SelectMany(q => q.Earlier).Select(e => e.Result.Split('.')[^1]).Append(step.Conclusion?.Kind switch { ConclusionKind.Top or ConclusionKind.AtTop or ConclusionKind.SameTop => "top", ConclusionKind.Bottom or ConclusionKind.AtBottom => "bottom", _ => "" }).ToList();
        if (ends.Contains("bottom") && !Has("compare", "lowest") && !Has("measure", "smallest") || ends.Contains("top") && Has("compare", "lowest") && !Has("compare", "highest")) return false;
        // And the kind of answer: a yes or no that nobody asked for, or a comparison that isn't in the question.
        if (step.Conclusion?.Kind switch
        {
            ConclusionKind.IsMore or ConclusionKind.IsLess or ConclusionKind.SameTop => !Has("link", "whether"),
            ConclusionKind.WhereMore or ConclusionKind.WhereLess => !Has("compare", "more", "less", "above_average", "below_average"),
            ConclusionKind.Change => !Has("compare", "change", "rise", "fall") && !Has("measure", "percent_change", "difference"),
            _ => false,
        }) return false;

        var averages = queries.Any(q => q.Metric.Per is not null) || step.Calls.Any(c => c.Calculation?.Kind == CalculationKind.AverageOfGroups);
        var counted = queries.Where(q => q.Metric.Field is null).Select(q => DataSummary.Named(q.Metric.Of)).ToList();
        return measured.All(m => Has("field", m.Field) || m.Field == "amount" && asked.Count > 0 && Has("record", "claims")) // "the average claim"
            && counted.All(of => Has("record", of) || !parts.Any(p => p.Kind == "record") && (measured.Count == 0 || Has("measure", "count"))) && (counted.Count > 0 || !Has("measure", "count"))
            && queries.All(q => q.Metric.Per is not { } per || Has("record", DataSummary.Named(per)))
            && fields.All(f => !Has("field", f) || measured.Any(m => m.Field == f))
            && (asked.Count == 0 || measured.All(m => asked.Contains(m.Kind) || Has("compare", "highest", "lowest", "above_average", "below_average")))
            && asked.All(k => measured.Any(m => m.Kind == k) || k == "average" && averages || k == "total" && measured.Count == 0) // "the total claims" are a count
            && groups.All(g => Has("group", g) || times.Contains(g) && Has("compare", "change", "rise", "fall") && !Has("filter", "t1")) // "over time", and not two years that are compared
            && parts.Where(p => p.Kind == "group").All(p => groups.Contains(p.Is) || times.Contains(p.Is) && Has("filter", "t1"));
    }

    /// <summary>What is known about results before they exist: which query, which groups, which unit.</summary>
    internal sealed class Shapes
    {
        private readonly Dictionary<string, (AskQuery Query, string[] Filters, string[] From)> _queries = [];
        private readonly Dictionary<string, (string Unit, bool One)> _all = [];
        private readonly HashSet<string> _written = [];
        private readonly Dictionary<string, CalculationArgs> _sums = [];

        public string? Add(string id, QueryArgs args)
        {
            AskQuery query;
            try { query = ToQuery(args, StandIn); }
            catch (InvalidQuery) { return BadQuery; }
            catch (KeyNotFoundException) { return NoResult; }
            if (!_written.Add(JsonSerializer.Serialize(args with { Order = Order.None }, Json))) return Again;
            _queries[id] = (query, args.Filters, [.. args.Earlier.Select(e => e.Result.Split('.')[0])]);
            _all[id] = (UnitOf(query), query.By.Count == 0);
            return null;
        }

        public string? Add(string id, CalculationArgs c)
        {
            if (c.Kind == CalculationKind.AverageOfGroups)
            {
                if (c.Right is not null || !_queries.TryGetValue(c.Left, out var of) || of.Query.By.Count != 1) return NoResult;
                _sums[id] = c;
                _all[id] = (UnitOf(of.Query), true);
                return null;
            }
            if (c.Right is null || One(c.Left) is not { } left || One(c.Right) is not { } right) return NoResult;
            if (left != right) return NoFit;
            _sums[id] = c;
            _all[id] = (c.Kind == CalculationKind.Difference ? left : "percent", true);
            return null;
        }

        /// <summary>The unit of a reference that is one number, or null.</summary>
        private string? One(string reference) => _all.TryGetValue(reference, out var whole) && whole.One ? whole.Unit : null;

        /// <summary>Something of the right kind in place of a result that a limit will use.</summary>
        internal string StandIn(Earlier limit)
        {
            var (id, end) = limit.Result.Split('.') is [var a, var b] ? (a, b) : (limit.Result, null);
            if (!Reference.IsMatch(limit.Result) || !_queries.TryGetValue(id, out var found)) throw new KeyNotFoundException();
            if (end is null) return limit.Is != EarlierKind.Is && found.Query is { By.Count: 0, Measure: Calculation { Aggregate: Aggregate.Average or Aggregate.Median } c } && c.Field == limit.Field ? "1" : throw new KeyNotFoundException();
            return limit.Is == EarlierKind.Is && found.Query is { By: [{ Grain: null } by] } && by.Field == limit.Field ? Application.Schema.Of(by.Field).Values[0] : throw new KeyNotFoundException();
        }

        /// <summary>Every side of a comparison has to reach the answer, and a share needs its part on the left.</summary>
        public bool Uses(Conclusion c, IEnumerable<string> sides)
        {
            HashSet<string> Behind(string id) => _sums.TryGetValue(id, out var sum) ? [.. Behind(sum.Left), .. sum.Right is null ? [] : Behind(sum.Right)] : _queries.TryGetValue(id, out var q) ? [.. q.Filters, .. q.From.SelectMany(Behind)] : [];
            return c.On.SelectMany(Behind).ToHashSet().IsSupersetOf(sides) && _sums.Values.All(s => s.Kind != CalculationKind.PercentOf || Behind(s.Right!) is not { Count: > 0 } whole || Behind(s.Left).SetEquals(whole) || sides.Count() > 1);
        }

        /// <summary>Which period a number is of, and everything else about its query. t1 is before t2.</summary>
        private (string Period, string What)? Time(string id) => _queries.TryGetValue(id, out var q) && q.Filters is [var name] && name[0] == 't' ? (name, Application.Schema.Write(q.Query)) : null;

        public bool Fits(Conclusion c)
        {
            if (c.On.Distinct().Count() != c.On.Length) return false;
            AskQuery? Grouped(string id) => _queries.TryGetValue(id, out var q) && q.Query.By.Count > 0 ? q.Query : null;
            bool Same() => c.On is [var a, var b] && Grouped(a) is { } x && Grouped(b) is { } y && x.By.SequenceEqual(y.By);
            return c.Kind switch
            {
                ConclusionKind.Show => c.On.Length is >= 1 and <= MostCalls && c.On.All(_all.ContainsKey),
                ConclusionKind.Top or ConclusionKind.Bottom => c.On is [var only] && Grouped(only) is not null,
                ConclusionKind.Change => c.On is [var from, var to, .. var rest] && (rest is [] || rest is [var sum] && _sums.TryGetValue(sum, out var by) && by.Kind is CalculationKind.PercentChange or CalculationKind.Difference && new[] { by.Left, by.Right }.ToHashSet().SetEquals([from, to]) && (by.Kind == CalculationKind.Difference || by.Left == from)) && One(from) is not null && One(to) is not null && Time(from) is { } early && Time(to) is { } late && early.What == late.What && string.CompareOrdinal(early.Period, late.Period) < 0,
                ConclusionKind.IsMore or ConclusionKind.IsLess => c.On is [var left, var right] && One(left) is { } unit && One(right) == unit,
                ConclusionKind.SameTop or ConclusionKind.AtTop or ConclusionKind.AtBottom => Same(),
                _ => c.On is [var first, var second] && Grouped(first) is { } groups && (Same() ? _all[second].Unit : One(second)) == UnitOf(groups),
            };
        }
    }

    /// <summary>Two numbers can only be compared or divided if they count the same kind of thing.</summary>
    private static string UnitOf(AskQuery query) => query.Measure switch { Calculation { Field: Field.Age } => "age", Calculation => "money", Per => "average count", _ => "count" };

    /// <summary>The plan with every limit of the question added, before anything runs. Null: a limit doesn't fit one of its queries, so none of it may run.</summary>
    public static AskQuery[]? Bound(AskOutline outline, Step step)
    {
        var known = new Shapes();
        try
        {
            foreach (var call in step.Calls) _ = call.Query is { } query ? known.Add(call.Id, query) : known.Add(call.Id, call.Calculation!);
            return [.. step.Calls.Select(c => c.Query).Concat(step.Choices).OfType<QueryArgs>().Select(q => outline.Filters.Attach(ToQuery(q, known.StandIn), q.Filters))];
        }
        catch (InvalidQuery) { return null; }
    }

    /// <summary>What r1, or r1.North inside Verity, stands for. Null: nothing, or no value.</summary>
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
    }

    /// <param name="result">Gives what a limit takes from an earlier result. Without it, such a limit isn't possible.</param>
    public static AskQuery ToQuery(QueryArgs q, Func<Earlier, string>? result = null)
    {
        Measure measure = q.Metric switch
        {
            { Kind: MetricKind.Count, Field: null, Per: { } per } => new Per(q.Metric.Of, per),
            { Kind: MetricKind.Count, Field: null } => new Count(q.Metric.Of),
            { Kind: not MetricKind.Count, Field: { } field, Per: null } when Application.Schema.Of(field).Entity == q.Metric.Of => new Calculation(Enum.Parse<Aggregate>(q.Metric.Kind.ToString()), field),
            _ => throw new InvalidQuery("The metric doesn't fit."),
        };
        IEnumerable<Filter> where = q.Earlier.Select(e => result is null ? throw new InvalidQuery("There is no earlier result.") : e.Is == EarlierKind.Is ? new Is(e.Field, [result(e)])
            : (Filter)new Number(e.Field, e.Is == EarlierKind.Over ? Compare.Over : Compare.Under, decimal.Parse(result(e), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)));
        return Application.Schema.Validate(new(measure, [.. q.Dimensions.Select(d => new Application.Group(d.Field, d.Grain))], [.. where], q.Order));
    }

    [GeneratedRegex(@"^r[1-5](?:\.(?:top|bottom))?\z")] internal static partial Regex Reference { get; }
}
