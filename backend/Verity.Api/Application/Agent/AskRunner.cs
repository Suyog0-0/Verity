using System.Globalization;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application.Agent;

/// <summary>What a plan came to. Every word is Verity's, and every number was read from the database or worked out from what was read.</summary>
/// <param name="Shown">The numbers the headline rests on.</param>
internal sealed record Ran(string Headline, Verdict Verdict, string[] Names, Cell[] Shown, IReadOnlyList<AgentEvidence> Evidence, IReadOnlyList<AgentCalculation> Calculations, IReadOnlyList<string> Notes);
internal enum Verdict { None, Yes, No, Rose, Fell }

/// <summary>
/// Runs a finished plan through Ask's own typed queries, and words what came out. It has no way to a model: no gateway, no planner, and it returns only to the person's request.
/// </summary>
public sealed class AskRunner(AskDb db)
{
    /// <summary>Ask's own builder, its check of the SQL, and the login that can only read three views of this one person.</summary>
    internal Task<Ran> RunAsync(AskOutline outline, Step plan, CancellationToken ct) => RunAsync(outline, plan, (query, stop) =>
    {
        var (sql, values) = AskSql.Build(query);
        return db.RunAsync(outline.User, SqlCheck.Validate(sql), stop, null, values);
    }, ct);

    /// <summary>The limits come from the outline and never from the plan. If one of them doesn't fit, nothing runs at all.</summary>
    internal static async Task<Ran> RunAsync(AskOutline outline, Step plan, Func<AskQuery, CancellationToken, Task<AskRows>> read, CancellationToken ct)
    {
        if (Contract.Bound(outline, plan) is null) throw new InvalidQuery("A limit of the question doesn’t fit the plan.");
        var results = new AskResults();
        string? open = null;
        foreach (var call in plan.Calls)
        {
            if (call.Calculation is { } sum) { results.Add(call.Id, sum); continue; }
            AskQuery query;
            try { query = outline.Filters.Attach(Contract.ToQuery(call.Query!, e => results.Limit(e.Result)), call.Query!.Filters); }
            catch (InvalidQuery) { open = "An earlier step has no single number or group that the next one could use, so the rest of the question has no answer. The tables show how far it got."; break; }
            results.Add(call.Id, query, await read(query, ct), call.Query!.Filters is [var side] ? outline.Filters.Sides[side].Label : "");
        }
        var (says, verdict, names, shown) = open is null ? results.Conclude(plan.Conclusion!) : (open, Verdict.None, [], []);
        return new(says, verdict, names, shown, results.Evidence, results.Calculations, results.Notes);
    }
}

/// <summary>The exact results of one question, and the sentences about them. Only <see cref="AskRunner"/> has one.</summary>
internal sealed class AskResults
{
    private readonly Dictionary<string, AskQuery> _queries = [];
    private readonly Dictionary<string, AskRows> _rows = [];
    private readonly Dictionary<string, CalculationArgs> _sums = [];
    private readonly Dictionary<string, Cell[]> _cells = [];
    public List<string> Notes { get; } = [];

    /// <param name="side">What a single number is about, if it is one side of a comparison: "female", "2024".</param>
    public void Add(string id, AskQuery query, AskRows rows, string side)
    {
        (_queries[id], _rows[id]) = (query, rows);
        _cells[id] = [.. rows.Rows.Select(r => new Cell(query.By.Count == 0 ? side : string.Join(", ", r.Take(query.By.Count)), r[query.By.Count] as double?))];
    }
    public void Add(string id, CalculationArgs sum) => (_sums[id], _cells[id]) = (sum, [new("", Contract.Work(_cells, sum with { Left = Known(sum.Left), Right = sum.Right is null ? null : Known(sum.Right) }))]);

    /// <summary>A group that a complete count doesn't list has none. It is written down, so that a calculation finds it. For anything else a missing group is unknown, never zero.</summary>
    private string Known(string reference)
    {
        if (reference.Split('.', 2) is [var id, var label] && _queries[id] is { Measure: Count, Top: null } && !_rows[id].Truncated && _cells[id].All(c => c.Label != label)) _cells[id] = [.. _cells[id], new(label, 0)];
        return reference;
    }
    private double? One(string reference) => Contract.Find(_cells, Known(reference)) is [{ Value: { } value }] ? value : null;

    /// <summary>What a later query uses from an earlier result. It is written out in that query's own words, so the person sees it.</summary>
    public string Limit(string reference)
    {
        if (reference.Split('.') is [var id, var end]) return Leaders(id, end == "top") is ([var only], _) ? only : throw new InvalidQuery("No single group leads.");
        return One(reference) is { } value ? ((decimal)value).ToString(CultureInfo.InvariantCulture) : throw new InvalidQuery("There is no number.");
    }

    public IReadOnlyList<AgentEvidence> Evidence => [.. _queries.Select(q => new AgentEvidence(q.Key, AskService.Answer(Schema.Write(q.Value), q.Value, _rows[q.Key])))];
    public IReadOnlyList<AgentCalculation> Calculations => [.. _sums.Select(c => new AgentCalculation(c.Key, Said(c.Value), Number(c.Key)))];

    private static string Said(CalculationArgs c) => c.Kind switch
    {
        CalculationKind.Difference => $"{c.Left} less {c.Right}",
        CalculationKind.PercentChange => $"Change from {c.Left} to {c.Right}",
        CalculationKind.PercentOf => $"{c.Left} as a part of {c.Right}",
        _ => $"Average of the groups in {c.Left}",
    };

    // ---------- Numbers and names ----------
    private AskQuery Behind(string reference) => reference.Split('.')[0] is var id && _sums.TryGetValue(id, out var sum) ? Behind(sum.Left) : _queries[id];
    private AskColumn Column(string reference)
    {
        var id = reference.Split('.')[0];
        while (_sums.TryGetValue(id, out var sum)) id = sum.Left.Split('.')[0];
        return AskService.Written(_rows[id])[_queries[id].By.Count];
    }
    private string Number(string reference) => One(reference) is { } value ? Shown(reference, value) : "no number";
    private string Shown(string reference, double value)
    {
        if (_sums.TryGetValue(reference.Split('.')[0], out var sum))
        {
            if (sum.Kind is CalculationKind.PercentChange or CalculationKind.PercentOf) return Percent(value);
            if (sum.Kind == CalculationKind.AverageOfGroups) return AskService.Shown(value, Column(reference) with { Decimals = 2 });
        }
        return AskService.Shown(value, Column(reference));
    }
    /// <summary>One decimal, and more for a small one, so that it never reads as zero.</summary>
    private static string Percent(double value) => value.ToString(value != 0 && Math.Abs(value) < 0.05 ? "0.0###############" : "N1", CultureInfo.InvariantCulture) + "%";

    /// <summary>What a number is, from the query behind it: "total premium with region North".</summary>
    private string Name(string reference) => _sums.TryGetValue(reference.Split('.')[0], out var sum)
        ? sum.Kind switch { CalculationKind.AverageOfGroups => $"average of the {_cells[sum.Left].Length} groups", CalculationKind.Difference => "difference", CalculationKind.PercentChange => "change", _ => "share" }
        : Plain(Behind(reference)) + (reference.Split('.', 2) is [_, var label] ? $" for {label}" : "");
    private static string Plain(AskQuery query) => Schema.Write(query with { By = [], Order = Order.None, Top = null }) is var text ? char.ToLowerInvariant(text[0]) + text[1..] : "";
    private static string Up(string text) => char.ToUpperInvariant(text[0]) + text[1..];
    private static string List(IReadOnlyList<string> names) => names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

    /// <summary>The group or groups at one end. None: a number is missing, so nobody can say.</summary>
    private (List<string> Names, double Value) Leaders(string id, bool top)
    {
        var cells = _cells[id];
        if (cells.Length == 0 || cells.Any(c => c.Value is null) || _rows[id].Truncated) return ([], 0);
        var end = top ? cells.Max(c => c.Value!.Value) : cells.Min(c => c.Value!.Value);
        return ([.. cells.Where(c => c.Value == end).Select(c => c.Label)], end);
    }

    // ---------- What the numbers say ----------
    public (string Says, Verdict Verdict, string[] Names, Cell[] Shown) Conclude(Conclusion c)
    {
        var (a, b) = (c.On[0], c.On.ElementAtOrDefault(1) ?? "");
        (string, Verdict, string[], Cell[]) Say(string says, Verdict verdict = Verdict.None, IEnumerable<string>? names = null, params Cell[] shown) => (says, verdict, [.. names ?? []], shown);
        (string, Verdict, string[], Cell[]) Unknown() => Say("Your data doesn’t have every number that this needs, so there is no conclusion. The tables show what was found.");
        bool most = c.Kind is ConclusionKind.Top or ConclusionKind.SameTop or ConclusionKind.AtTop, more = c.Kind is ConclusionKind.IsMore or ConclusionKind.WhereMore;
        var (end, than) = (most ? "highest" : "lowest", more ? "more" : "less");
        switch (c.Kind)
        {
            case ConclusionKind.Show:
                return Say(string.Join(" ", c.On.Select(Line)), names: c.On.Where(r => _queries.GetValueOrDefault(r)?.Top is not null).SelectMany(r => _cells[r]).Select(x => x.Label), shown: [.. c.On.SelectMany(r => Contract.Find(_cells, Known(r)) ?? [])]);

            case ConclusionKind.Top or ConclusionKind.Bottom:
                var (lead, value) = Leaders(a, most);
                if (lead.Count == 0) return Unknown();
                if (!most) Unlisted(a);
                return Say(lead.Count == 1 ? $"{Up(lead[0])} has the {end} {Name(a)}: {Shown(a, value)}." : $"No single group has the {end} {Name(a)}. {Up(List(lead))} share it, with {Shown(a, value)} each.", names: lead, shown: [.. lead.Select(l => new Cell(l, value))]);

            case ConclusionKind.Change:
                if (One(a) is not { } before || One(b) is not { } after) return Unknown();
                var what = Up(Plain(_queries[a.Split('.')[0]] is var q && a.Contains('.') ? q : q with { Where = [.. q.Where.Where(f => f is not (During or Cover))] })) + (a.Split('.', 2) is [_, var l] && Behind(a).By[0].Grain is null ? $" for {l}" : "");
                string At(string r) => Behind(r) is { By: [{ Grain: not null }] } && r.Split('.', 2) is [_, var period] ? period : Schema.Phrase(Behind(r).Where.First(f => f is During or Cover)).Replace("claim date ", ""); // a claim has no other date
                if (before == after) return Say($"{what} stayed the same: {Number(a)} ({At(a)}) and {Number(b)} ({At(b)}).", shown: [new("", before), new("", after)]);
                var by = c.On.ElementAtOrDefault(2) is { } sum ? One(sum) : null;
                return Say($"{what} {(after > before ? "rose" : "fell")}{(by is { } gap ? $" by {Shown(c.On[2], Math.Abs(gap))}" : "")}, from {Number(a)} ({At(a)}) to {Number(b)} ({At(b)}).", after > before ? Verdict.Rose : Verdict.Fell, shown: [new("", before), new("", after), .. by is { } x ? new[] { new Cell("", x) } : []]);

            case ConclusionKind.IsMore or ConclusionKind.IsLess:
                if (One(a) is not { } left || One(b) is not { } right) return Unknown();
                var holds = more ? left > right : left < right;
                return Say(left == right ? $"No. {Up(Name(a))} and {Name(b)} are the same: {Number(a)}." : $"{(holds ? "Yes" : "No")}. {Up(Name(a))} is {Number(a)}, {(left > right ? "more" : "less")} than {Name(b)}, which is {Number(b)}.", holds ? Verdict.Yes : Verdict.No, shown: [new("", left), new("", right)]);

            case ConclusionKind.SameTop:
                var ((one, high), (two, other)) = (Leaders(a, true), Leaders(b, true));
                if (one.Count == 0 || two.Count == 0) return Unknown();
                Cell[] both = [.. one.Select(x => new Cell(x, high)), .. two.Select(x => new Cell(x, other))];
                string Each(string r, List<string> names, double at) => $"{List(names)} {(names.Count == 1 ? "has" : "share")} the highest {Name(r)}, {Shown(r, at)}";
                if (one.Count > 1 || two.Count > 1) return Say($"There is no plain yes or no, because groups share a first place. {Up(Each(a, one, high))}. {Up(Each(b, two, other))}.", names: one.Union(two), shown: both);
                return one[0] == two[0] ? Say($"Yes. {Up(one[0])} has both the highest {Name(a)}, {Shown(a, high)}, and the highest {Name(b)}, {Shown(b, other)}.", Verdict.Yes, one, both) : Say($"No. {Up(Each(a, one, high))}. {Up(Each(b, two, other))}.", Verdict.No, one.Union(two), both);

            case ConclusionKind.AtTop or ConclusionKind.AtBottom:
                var (first, best) = Leaders(a, most);
                if (first.Count == 0) return Unknown();
                if (!most) Unlisted(a);
                return Say($"{(first.Count > 1 ? "Several groups share the first place. " : "")}{string.Join(" ", first.Select(g => $"{Up(g)} has the {end} {Name(a)}, {Shown(a, best)}. Its {Name(b)} is {Of(b, g)}."))}", names: first, shown: [.. first.SelectMany(g => new[] { new Cell(g, best), new Cell(g, In(b, g)) })]);

            default:
                var single = _sums.ContainsKey(b) || b.Contains('.') || _queries[b].By.Count == 0;
                if (_rows[a].Truncated || single && One(b) is null) return Unknown();
                var all = _cells[a].Select(x => x.Label).Union(single ? [] : _cells[b].Select(x => x.Label)).Select(g => (Group: g, Left: In(a, g), Right: single ? One(b) : In(b, g))).ToList();
                if (all.Where(g => g.Left is null || g.Right is null).Select(g => g.Group).ToList() is { Count: > 0 } missing) Notes.Add($"Not compared, because a number is missing: {List(missing)}.");
                var found = all.Where(g => more ? g.Left > g.Right : g.Left < g.Right).ToList();
                return Say(found.Count == 0 ? $"In no group is the {Name(a)} {than} than the {Name(b)}{(single ? $", {Number(b)}" : "")}."
                    : $"The {Name(a)} is {than} than the {Name(b)}{(single ? $", {Number(b)}," : "")} for {List([.. found.Select(g => $"{g.Group} ({Shown(a, g.Left!.Value)}{(single ? "" : $" and {Shown(b, g.Right!.Value)}")})")])}.",
                    names: found.Select(g => g.Group), shown: [.. found.SelectMany(g => new[] { new Cell(g.Group, g.Left), new Cell(g.Group, g.Right) })]);
        }
    }

    /// <summary>Ask lists every possible group only for one kind of group that isn't a time.</summary>
    private void Unlisted(string id)
    {
        if (_queries[id] is { Measure: Count, By: not [{ Grain: null }] }) Notes.Add("A group or a time without any isn’t in the table, so it isn’t counted as the lowest.");
    }
    private double? In(string id, string group) => One($"{id}.{group}");
    private string Of(string id, string group) => In(id, group) is { } value ? Shown(id, value) : "not known";

    /// <summary>One result on its own. A query says it as Ask does.</summary>
    private string Line(string reference)
    {
        if (!_sums.TryGetValue(reference, out var sum)) return (reference.Contains('.') || _queries[reference] is { By.Count: 0, Where.Count: > 0 } && One(reference) is not null ? $"{Up(Name(reference))}: {Number(reference)}" : AskService.Describe(_rows[reference]).Headline).TrimEnd('.') + ".";
        return sum.Kind switch
        {
            _ when One(reference) is null => $"{Said(sum)}: no number, because a part is missing or zero.",
            CalculationKind.PercentOf => $"{Up(Name(sum.Left))} is {Number(reference)} of {Name(sum.Right!)}.",
            CalculationKind.PercentChange => $"The change from {Name(sum.Left)} to {Name(sum.Right!)} is {Number(reference)}.",
            CalculationKind.Difference => $"{Up(Name(sum.Left))} less {Name(sum.Right!)} is {Number(reference)}.",
            _ => $"The average of the {_cells[sum.Left].Length} groups is {Number(reference)}.",
        };
    }
}
