namespace Verity.Api.Application;

public sealed record AskPart(string Label, string Text);

/// <summary>An answer explained in parts: how the question was read, what was worked out, how, and what the number doesn't say.</summary>
public sealed record AskDetail(string Read, IReadOnlyList<AskPart> Calculation, string How, IReadOnlyList<string> Limits);

/// <summary>The words around an answer. They are all written from the query, never from the question, so they describe what was really run.</summary>
public static class AskExplain
{
    public static AskDetail Detail(AskQuery query, bool empty = false) => new(Schema.Write(query), Calculation(query), empty ? Nothing(query) : How(query), Limits(query));

    private static string Name(Measure measure) => measure switch
    {
        Calculation { Field: Field.Premium } c => $"{Word(c.Aggregate)} annual premium",
        Calculation c => $"{Word(c.Aggregate)} {Schema.Of(c.Field).Label}",
        Share s => $"Share of {Schema.Plural(s.Of)} that have {string.Join(" and ", s.Conditions.Select(Schema.Phrase))}",
        Split s => $"Share of all {Schema.Plural(s.Of)}",
        Per p => $"Average number of {Schema.Plural(p.What)} per {Schema.Singular(p.Of)}",
        _ => $"Number of {Schema.Plural(measure.Of)}",
    };
    private static string Word(Aggregate aggregate) => aggregate == Aggregate.StandardDeviation ? "Standard deviation of" : aggregate.ToString();

    private static IReadOnlyList<AskPart> Calculation(AskQuery query)
    {
        List<AskPart> parts = [new("Data", Capital(query.Measure is Per p ? $"{Schema.Plural(p.What)} and {Schema.Plural(p.Of)}" : Schema.Plural(query.Measure.Of))), new("Measure", Name(query.Measure))];
        if (query.By.Count > 0) parts.Add(new("Grouped by", Capital(string.Join(" and ", query.By.Select(Schema.Name)))));
        if (query.Where.Count > 0) parts.Add(new("Limited to", Capital(string.Join(", ", query.Where.Select(Schema.Phrase)))));
        if (query.Order != Order.None) parts.Add(new("Order", query is { Top: { } n } ? $"The {n} {(query.Order == Order.High ? "highest" : "lowest")}" : query.Order == Order.High ? "Highest first" : "Lowest first"));
        return parts;
    }

    private static string How(AskQuery query)
    {
        var (all, one) = (Schema.Plural(query.Measure.Of), Schema.Singular(query.Measure.Of));
        var matching = query.Where.Count > 0 ? "matching " : "";
        var each = query.By.Count > 0 ? $", separately for each {string.Join(" and ", query.By.Select(Schema.Name))}" : "";
        var number = query.Measure is Calculation { Field: var field } ? field == Field.Premium ? "annual premium" : Schema.Of(field).Label : "";
        var how = query.Measure switch
        {
            Calculation { Aggregate: Aggregate.Average } => $"Verity added up the {number} of every {matching}{one} and divided by the number of {all}{each}.",
            Calculation { Aggregate: Aggregate.Total } => $"Verity added up the {number} of every {matching}{one}, each counted once{each}.",
            Calculation { Aggregate: Aggregate.Median } => $"Verity put the {matching}{all} in order of {number} and took the middle one{each}.",
            Calculation { Aggregate: Aggregate.StandardDeviation } => $"The standard deviation says how far the {number} of the {matching}{all} usually lies from their average{each}.",
            Calculation c => $"Verity looked for the {(c.Aggregate == Aggregate.Largest ? "highest" : "lowest")} {number} among the {matching}{all}{each}.",
            Share => $"Verity counted the {matching}{all}{each}, and worked out how many out of every hundred meet the condition.",
            Split => $"Verity counted the {matching}{all} in each group and divided by the number of all {matching}{all}.",
            Per p => $"Verity divided the number of {Schema.Plural(p.What)} by the number of {all}, including {all} without any{each}.",
            _ => $"Verity counted every {matching}{one} once{each}.",
        };
        // "claims by region": the region is the customer's
        if (query.By.Select(g => Schema.Of(g.Field)).FirstOrDefault(f => f.Entity < query.Measure.Of) is { } above) how += $" The {above.Label} is that of the {Schema.Singular(above.Entity)} the {one} belongs to.";
        if (query.Top is not null) how += " Groups with the same number share a place, so there can be more of them.";
        return how;
    }

    /// <summary>Nothing was found. That is a different thing from a question about something the data doesn't have.</summary>
    private static string Nothing(AskQuery query) => query.Where.Count > 0
        ? $"Verity understood the question and ran the query, but none of your loaded {Schema.Plural(query.Measure.Of)} meet all of these limits: {string.Join(", ", query.Where.Select(Schema.Phrase))}. Try fewer or wider limits."
        : $"Verity understood the question and ran the query, but you have no loaded {Schema.Plural(query.Measure.Of)} yet. Data can be asked about once a batch has been approved and loaded.";

    private static IReadOnlyList<string> Limits(AskQuery query)
    {
        List<string> text = [];
        if ((query.Where.OfType<During>().Any(d => d.Field == Field.ClaimDate) || query.By.Any(g => g.Field == Field.ClaimDate))
            && query.Where.Concat(query.Measure is Share s ? s.Conditions : []).OfType<Is>().Any(f => f.Field == Field.Status))
            text.Add("The time is that of the claim. The data doesn’t say when it was decided or paid.");
        if (query.Measure is Calculation { Field: Field.Premium })
        {
            text.Add("Premium means the agreed price for one year of an insurance policy, not proof of payment. The data doesn’t say what was collected or is still owed.");
            if (!query.Where.Any(f => f is Cover)) text.Add("Policies that have already ended are included. Add “active today” to leave them out.");
        }
        if (query.Measure is Calculation { Field: Field.Premium or Field.Amount }) text.Add("The data doesn’t name a currency.");
        if (query.Measure is Share) text.Add("The share is worked out from the number of records, not from amounts.");
        if (query.Measure is Count && query.By.Any(g => Schema.Of(g.Field).Entity > query.Measure.Of)) text.Add($"One {Schema.Singular(query.Measure.Of)} can be in several groups, so the groups can add up to more than the total.");
        if (query.By.Any(g => g.Grain is not null) || query.By.Count > 1 || query is { By.Count: 1, Measure: not (Count or Split) }) text.Add("Groups without any records aren’t listed.");
        return text;
    }

    /// <summary>Three questions that lead on from this one: who is first, the same number for other groups, and the number that goes with it.</summary>
    public static IReadOnlyList<string> Next(AskQuery query)
    {
        var plain = query with { Order = Order.None, Top = null };
        List<AskQuery> next = [];
        if (query is { Order: Order.None, By: [{ Grain: null }], Measure: not Split } && !query.Where.OfType<Is>().Any(f => f.Field == query.By[0].Field)) next.Add(query with { Order = Order.High });
        next.AddRange(new[] { Field.Region, Field.Type, Field.AgeGroup, Field.Status }.Where(f => query.By.All(g => g.Field != f) && !query.Where.OfType<Is>().Any(w => w.Field == f)).Select(f => plain with { By = [new(f)] }).Where(q => AskReader.Valid(q) is not null).Take(2 - next.Count));
        Measure? other = query.Measure switch
        {
            Calculation { Aggregate: Aggregate.Average } c => c with { Aggregate = c.Field == Field.Age ? Aggregate.Median : Aggregate.Total },
            Calculation { Field: not Field.Age } c => c with { Aggregate = Aggregate.Average },
            Count { Of: Entity.Claims } => new Calculation(Aggregate.Average, Field.Amount),
            Count { Of: Entity.Policies } => new Calculation(Aggregate.Average, Field.Premium),
            _ => null,
        };
        if (other is not null) next.Add(plain with { Measure = other });
        return [.. next.Where(q => AskReader.Valid(q) is not null).Select(Ask).Distinct().Take(3)];
    }

    /// <summary>The query as somebody would ask it. If Verity wouldn't read that back as the same query, its own exact wording is used.</summary>
    public static string Ask(AskQuery query)
    {
        var name = Name(query.Measure);
        var where = "";
        var rest = query.Where.ToList();
        if (rest.FirstOrDefault(f => f is Is { Field: Field.Region, Not: false }) is Is region)
        {
            where = $" in the {string.Join(" or ", region.Values)}{(region.Values is ["Central"] ? " region" : "")}";
            rest.Remove(region);
        }
        if (rest.Count > 0) where += $" with {string.Join(" and ", rest.Select(Schema.Phrase))}";
        var by = query.By.Count == 0 ? "" : $" by {string.Join(" and ", query.By.Select(Schema.Name))}";
        var text = query switch
        {
            { Measure: Share or Split or Per } => null,
            { Order: not Order.None, Top: null, By.Count: 1, Measure: Count c } => $"Which {Schema.Name(query.By[0])} has the {(query.Order == Order.High ? "most" : "fewest")} {Schema.Plural(c.Of)}{where}?",
            { Order: not Order.None, Top: null, By.Count: 1 } => $"Which {Schema.Name(query.By[0])} has the {(query.Order == Order.High ? "highest" : "lowest")} {Small(name)}{where}?",
            { Order: not Order.None } => null,
            { Measure: Count c } => $"How many {Schema.Plural(c.Of)} are there{where}{by}?",
            _ => $"What is the {Small(name)}{where}{by}?",
        };
        var exact = Schema.Write(query);
        return text is not null && AskReader.Read(text, DateOnly.FromDateTime(DateTime.UnixEpoch)).Query is { } same && Schema.Write(same) == exact ? text : exact;
    }

    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];
    private static string Small(string text) => char.ToLowerInvariant(text[0]) + text[1..];
}
