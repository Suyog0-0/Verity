namespace Verity.Api.Application.Agent;

/// <summary>One measure that a question names. No kind: the question doesn't say which, as in "claim amounts by region".</summary>
/// <param name="At">Where it stands in the question, so that the two sides of a comparison can be told apart.</param>
/// <param name="Needed">False: it may be part of the answer, as the policies of "policies with claims" may.</param>
internal sealed record Wanted(MetricKind? Kind, Entity Of, Field? Field, int At, bool Needed = true, Entity? Per = null)
{
    public bool Is(QueryArgs q) => q.Metric is var m && (Kind is null || Kind == m.Kind) && (Of, Field, Per) == (m.Of, m.Field, m.Per);
}

/// <summary>One side of a comparison: a measure, a part of the records, or both.</summary>
/// <param name="Filter">The name of its limit. Null: all records.</param>
internal sealed record Operand(Wanted? Measure, string? Filter, bool ByFilter)
{
    public bool Is(QueryArgs? q) => q is not null && (Measure is null || Measure.Is(q)) && (!ByFilter || (Filter is null ? q.Filters.Length == 0 : q.Filters.Contains(Filter)));
}

/// <summary>
/// What a question asks for, worked out from its parts alone: which measures, what kind of answer, and which side is said to be more. A plan has to agree with it.
/// A model reads the same parts, and can still total where the average was asked for, or turn "more" into "less". That plan is well formed, so only this can see it.
/// Nothing here leaves Verity. What the parts don't settle is left open, and isn't refused.
/// </summary>
internal sealed record AskIntent(IReadOnlyList<Wanted> Measures, bool Settled, IReadOnlyList<Part> Parts)
{
    private bool Has(string kind, params string[] names) => Parts.Any(p => p.Kind == kind && names.Contains(p.Is));
    private int Find(string kind, params string[] names) => Parts.Index().FirstOrDefault(p => p.Item.Kind == kind && names.Contains(p.Item.Is), (-1, null!)).Index;

    /// <summary>
    /// Two ways to write one thing: "the price of a policy" is its premium, "more claims than the average" and "claims above the average claim amount" are claims above the average,
    /// and "the lowest premium by type" is the smallest one of each type. "Which type has the lowest premium" stays: it could be the lowest total as well.
    /// </summary>
    public static IReadOnlyList<Part> Plain(IReadOnlyList<Part> parts)
    {
        List<Part> plain = [.. parts.Select((p, i) => p is { Kind: "field", Is: "value" } && i + 1 < parts.Count
            ? parts[i + 1] switch { { Kind: "record", Is: "policies" } => new("field", "premium"), { Kind: "record", Is: "claims" } => new Part("field", "amount"), _ => p } : p)];
        static bool Value(Part? p) => p is { Kind: "field", Is: "premium" or "amount" or "age" };
        if (plain.FindLastIndex(p => p is { Kind: "measure", Is: "average" }) is > 0 and var last && plain.ElementAtOrDefault(last + 1) is not { Kind: "field" or "record" } && plain.FindIndex(Value) is >= 0 and var field && field < last
            && !plain[..last].Any(p => p.Kind == "measure") && plain.Count(Value) == 1) // "how old are our customers on average"
        {
            plain.RemoveAt(last);
            plain.Insert(field, new("measure", "average"));
        }
        if (plain.Any(p => p is { Kind: "measure", Is: "count" }) && !plain.Any(Value)) // "how many claims in total", "how many policies per customer on average"
            plain.RemoveAll(p => p is { Kind: "measure", Is: "total" } || p is { Kind: "measure", Is: "average" } && plain.Any(q => q is { Kind: "link", Is: "per" }));
        for (var i = 0; i + 2 < plain.Count; i++) // "more expensive than"
            if (plain[i] is { Kind: "compare", Is: "highest" or "lowest" } end && Value(plain[i + 1]) && plain[i + 2] is { Kind: "link", Is: "than" }) (plain[i], plain[i + 1]) = (plain[i + 1], new("compare", end.Is == "highest" ? "more" : "less"));
        var (more, than) = (plain.FindIndex(p => p is { Kind: "compare", Is: "more" or "less" }), plain.FindIndex(p => p is { Kind: "link", Is: "than" }));
        if (more >= 0 && than > more && plain.ElementAtOrDefault(than + 1) is { Kind: "measure", Is: "average" } && plain.ElementAtOrDefault(than + 2) is not { Kind: "field" or "record" or "measure" or "filter" })
        {
            plain[more] = new("compare", plain[more].Is == "more" ? "above_average" : "below_average");
            plain.RemoveRange(than, 2);
        }
        more = plain.FindIndex(p => p is { Kind: "compare", Is: "more" or "less" });
        var average = more < 0 ? -1 : more + (plain.ElementAtOrDefault(more + 1) is { Kind: "link", Is: "than" } ? 2 : 1);
        if (more > 0 && plain.ElementAtOrDefault(average) is { Kind: "measure", Is: "average" } && plain.ElementAtOrDefault(average + 1) is { Kind: "field" } of
            && plain[..more] is var said && said.Any(p => p is { Kind: "measure", Is: "count" }) && !said.Any(p => p.Kind == "field" && p != of || p is { Kind: "link", Is: "whether" }))
        {
            plain[more] = new("compare", plain[more].Is == "more" ? "above_average" : "below_average");
            plain.RemoveRange(more + 1, average + 1 - more);
            if (!said.Contains(of)) plain.Insert(more, of);
        }
        var grouped = plain.FindIndex(p => p.Kind == "group");
        var two = plain.Any(p => p is { Kind: "compare", Is: "more" or "less" }); // "is the largest claim higher than the largest premium"
        if (!plain.Any(p => p is { Kind: "rank" } or { Kind: "link", Is: "which" } || p is { Kind: "link", Is: "whether" } && !two) && (grouped < 0 || plain.ElementAtOrDefault(grouped - 1) is { Kind: "link", Is: "by" or "per" }))
            for (var i = plain.Count - 2; i >= 0; i--)
                if (plain[i] is { Kind: "compare", Is: "highest" or "lowest" } && (Value(plain[i + 1]) || plain[i + 1] is { Kind: "link", Is: "and" } && plain.ElementAtOrDefault(i + 2) is { Kind: "measure" })) plain[i] = new("measure", plain[i].Is == "highest" ? "largest" : "smallest");
        return plain;
    }

    /// <summary>Whether the difference of two numbers is asked for. "Compare 2023 and 2024" asks for both, and "how does A compare with B" for the gap as well.</summary>
    public static bool Gap(IReadOnlyList<Part> parts) => parts.Any(p => p is { Kind: "measure", Is: "difference" }) || parts.Any(p => p is { Kind: "compare", Is: "compare" }) && !parts.Any(p => p.Kind == "filter");

    /// <summary>"Which region has the most claims" asks for the name of one end. Null: no end, or more than one thing is asked.</summary>
    public static Shape? End(IReadOnlyList<Part> parts) => !parts.Any(p => p is { Kind: "link", Is: "which" }) || parts.Any(p => p is { Kind: "rank" } or { Kind: "link", Is: "its" or "same" or "whether" }) ? null
        : parts.Where(p => p is { Kind: "compare" }).Select(p => p.Is).Distinct().ToList() switch { ["highest"] => Shape.Highest, ["lowest"] => Shape.Lowest, _ => null };

    public static AskIntent Of(IReadOnlyList<Part> parts)
    {
        var (found, around, kinds, settled, averaged) = (new List<Wanted>(), new List<Wanted>(), new List<MetricKind>(), true, false);
        for (var i = 0; i < parts.Count; i++)
        {
            var (part, before) = (parts[i], i > 0 ? parts[i - 1] : new("", ""));
            if (part.Kind == "measure" && Enum.TryParse<MetricKind>(part.Is, true, out var kind)) kinds.Add(kind);
            else if (part is { Kind: "field", Is: "premium" or "amount" or "age" })
            {
                var field = Enum.Parse<Field>(part.Is, true);
                var of = Application.Schema.Of(field).Entity;
                if (kinds.Contains(MetricKind.Count)) settled = false;
                found.AddRange(kinds.Count > 0 ? kinds.Select(k => new Wanted(k, of, field, i)) : [new Wanted(null, of, field, i)]);
                if (kinds.Count > 0 && before is { Kind: "compare", Is: "highest" or "lowest" }) found.Add(new(null, of, field, i, false)); // "the average and the highest premium"
                kinds.Clear();
            }
            else if (part.Kind == "record")
            {
                var of = Enum.Parse<Entity>(part.Is, true);
                if (before is { Kind: "link", Is: "per" })
                {
                    if (found.Count > 0 && found[^1].Field is null) (found[^1], averaged) = (found[^1] with { Per = of }, false);
                    else settled = false;
                }
                else if (kinds.Contains(MetricKind.Count))
                {
                    found.Add(new(MetricKind.Count, of, null, i));
                    averaged = kinds.Count > 1; // "the average number of claims", which needs a "per"
                }
                else if (kinds.Count > 0) settled = false; // "the average claims": their number or their amount
                else if (before is { Kind: "field" or "filter" } or { Kind: "link", Is: "of" or "all" or "by" or "its" }) around.Add(new(MetricKind.Count, of, null, i));
                else found.Add(new(MetricKind.Count, of, null, i, before is { Kind: "compare" } or { Kind: "link", Is: "than" } && !parts.Take(i).Contains(part))); // "customers in the North … than customers in the South" are the same ones
                kinds.Clear();
            }
        }
        if (found.Count == 0) found = around;
        if (!found.Any(w => w.Needed)) found = found.ConvertAll(w => w with { Needed = found.Count == 1 }); // "claims by region" has nothing else to count
        found = [.. found.GroupBy(w => w with { At = 0, Needed = true }).Select(same => same.First() with { Needed = same.Any(w => w.Needed) })];
        return new(found, settled && kinds.Count == 0 && !averaged && found.Count > 0, parts);
    }

    /// <summary>The measures of a plan are those of the question: none is missing, and there is no other.</summary>
    public bool Measured(IReadOnlyList<QueryArgs> queries) => !Settled || queries.All(q => Measures.Any(w => w.Is(q))) && Measures.All(w => !w.Needed || queries.Any(w.Is));

    /// <summary>The kind of answer is the one that was asked for, the right way around.</summary>
    public bool Answers(Step step)
    {
        if (step.Conclusion is not { } end) return true;
        QueryArgs? Query(string? id) => step.Calls.FirstOrDefault(c => c.Id == id)?.Query;
        var sums = step.Calls.Select(c => c.Calculation).OfType<CalculationArgs>().ToList();
        bool Sum(CalculationKind kind) => sums.Any(s => s.Kind == kind);
        var (grouped, whether, needed) = (Parts.Any(p => p.Kind == "group"), Has("link", "whether"), Measures.Where(w => w.Needed).ToList());
        var (share, change, both) = (Has("measure", "share"), Has("compare", "change", "rise", "fall"), Has("filter", "t1") && Has("filter", "t2"));

        // Each calculation has to be asked for, and each that is asked for has to be there
        if (Sum(CalculationKind.PercentOf) && !Has("measure", "share", "percent") || share && !Sum(CalculationKind.PercentOf)) return false;
        if (Sum(CalculationKind.PercentChange) && !change && !Has("measure", "percent_change", "percent") || Has("measure", "percent_change") && !Sum(CalculationKind.PercentChange)) return false;
        if (Sum(CalculationKind.Difference) && !change && !Gap(Parts) && !Has("compare", "compare")) return false;
        if (Gap(Parts) && (Has("measure", "difference") || needed.Count == 2) && !grouped && !Sum(CalculationKind.Difference) && !Sum(CalculationKind.PercentChange) && end.Kind != ConclusionKind.Change) return false;
        if (change && both && end.Kind != ConclusionKind.Change && !Has("measure", "difference", "percent_change")) return false;
        // "the claims as a share of the premiums": what stands before it is the part
        if (share && Settled && needed is [var part, var whole] && Find("measure", "share") is var of && part.At < of && of < whole.At && sums.Any(s => s.Kind == CalculationKind.PercentOf && !(part.Is(Query(s.Left)!) && whole.Is(Query(s.Right)!)))) return false;

        var ends = end.Kind is ConclusionKind.Top or ConclusionKind.Bottom or ConclusionKind.SameTop or ConclusionKind.AtTop or ConclusionKind.AtBottom;
        var extreme = Has("compare", "highest", "lowest") || Has("measure", "largest", "smallest") || Parts.Any(p => p.Kind == "rank");
        if (ends && !extreme) return false;
        // "The average age in the region with the most policies": the second measure chooses the group
        var with = Parts.Index().Any(p => p.Item.Kind == "group" && Parts.Skip(p.Index + 1).Take(2).ToArray() is [{ Kind: "link", Is: "with" }, { Kind: "compare", Is: "highest" or "lowest" }]);
        if (whether && grouped && extreme && (Has("link", "same") || with && needed.Count == 2)) return end.Kind == ConclusionKind.SameTop;
        if (!whether && with && !Has("link", "its", "which") && Settled && needed is [var shown, var chooses])
            return end.Kind is ConclusionKind.AtTop or ConclusionKind.AtBottom && chooses.Is(Query(end.On[0])!) && shown.Is(Query(end.On[1])!);
        // "Which type has the largest claim, and what is its average premium": the group comes from the first measure
        if (!whether && grouped && extreme && Has("link", "its") && Settled && needed is [var first, var other])
            return end.Kind is ConclusionKind.AtTop or ConclusionKind.AtBottom ? first.Is(Query(end.On[0])!) && other.Is(Query(end.On[1])!) : step.Calls.Any(c => c.Query?.Earlier.Any(e => e.Is == EarlierKind.Is) == true);

        var compared = Parts.Where(p => p is { Kind: "compare", Is: "more" or "less" or "above_average" or "below_average" }).Select(p => p.Is).Distinct().ToList();
        if (compared is not [var word] || Has("measure", "difference", "percent_change")) return true;
        var (more, average) = (word is "more" or "above_average", word is "above_average" or "below_average");
        if (whether && !grouped) return end.Kind is ConclusionKind.IsMore or ConclusionKind.IsLess && Fits(end.Kind == ConclusionKind.IsMore);
        // "How many policies have a premium above the average": the records are counted, and the average is of that field.
        if (average && !whether && Has("measure", "count") && Parts.FirstOrDefault(p => p is { Kind: "field", Is: "premium" or "amount" or "age" }) is { } value)
            return step.Calls.All(c => c.Query is { } q && (q.Earlier.Length > 0 ? q.Metric.Kind == MetricKind.Count && end.On.Contains(c.Id) : q.Metric.Kind == MetricKind.Average && DataSummary.Named(q.Metric.Field!.Value) == value.Is))
                && step.Calls.Any(c => c.Query!.Earlier.Length > 0);
        if (grouped && !whether && average) return end.Kind is ConclusionKind.WhereMore or ConclusionKind.WhereLess && (Query(end.On[1]) is not null || end.Kind == ConclusionKind.WhereMore == more);
        if (grouped && !whether && needed.Count == 2 && Sides(false) is not null) return end.Kind is ConclusionKind.WhereMore or ConclusionKind.WhereLess && Fits(end.Kind == ConclusionKind.WhereMore);
        return true;

        // "A is more than B" may also be planned as "B is less than A"
        bool Fits(bool says) => Sides(average) is not var (left, right) || (says == more ? left.Is(Query(end.On[0])) && right.Is(Query(end.On[1])) : left.Is(Query(end.On[1])) && right.Is(Query(end.On[0])));
    }

    /// <summary>What stands before "than" and what stands after it. Null: the parts don't settle it.</summary>
    private (Operand Left, Operand Right)? Sides(bool average)
    {
        var at = average ? Find("compare", "above_average", "below_average") : Find("link", "than") is >= 0 and var than ? than : Find("compare", "more", "less"); // "is A above B"
        var filters = Parts.Index().Where(p => p.Item.Kind == "filter").Select(p => (Name: p.Item.Is, At: p.Index)).ToList();
        if (at < 0 || !Settled) return null;
        return (Measures.Where(w => w.Needed).ToList(), filters) switch
        {
            ([var a, var b], []) when a.At < at && at < b.At => (new(a, null, false), new(b, null, false)),
            ([var same], [var a, var b]) when a.At < at && at < b.At && a.Name != b.Name => (new(same, a.Name, true), new(same, b.Name, true)),
            ([var same], [var only]) when only.At < at => (new(same, only.Name, true), new(same, null, true)),
            _ => null,
        };
    }
}
