using System.Globalization;

namespace Verity.Api.Application;

/// <summary>In order: a customer has policies, a policy has claims. So each claim has exactly one policy, and each policy one customer.</summary>
public enum Entity { Customers, Policies, Claims }
public enum Field { Region, AgeGroup, Gender, Type, Status, Age, Premium, Amount, JoinDate, StartDate, EndDate, ClaimDate }
public enum FieldKind { Category, Number, Date }
public enum Grain { Year, Quarter, Month }
public enum Aggregate { Average, Total, Median, Largest, Smallest, StandardDeviation }
public enum Compare { Over, AtLeast, Under, AtMost, Exactly, Between }
public enum Order { None, High, Low }

/// <summary>A question Verity understood, as data. There is no text from the person in it, only choices from fixed lists, numbers and dates.</summary>
public sealed record AskQuery(Measure Measure, IReadOnlyList<Group> By, IReadOnlyList<Filter> Where, Order Order = Order.None, int? Top = null);

public abstract record Measure(Entity Of);
public sealed record Count(Entity Of) : Measure(Of);
public sealed record Calculation(Aggregate Aggregate, Field Field) : Measure(Schema.Of(Field).Entity);
/// <summary>Of the rows that <c>Where</c> leaves, the percentage that also meets every condition.</summary>
public sealed record Share(Entity Of, IReadOnlyList<Filter> Conditions) : Measure(Of);
/// <summary>Each group's percentage of the total.</summary>
public sealed record Split(Entity Of) : Measure(Of);
/// <summary>The average number of <c>What</c> for one of <c>Of</c>, those without any included.</summary>
public sealed record Per(Entity What, Entity Of) : Measure(Of);

/// <summary><c>Grain</c> is set for a date, and only then.</summary>
public sealed record Group(Field Field, Grain? Grain = null);

public abstract record Filter;
public sealed record Is(Field Field, IReadOnlyList<string> Values, bool Not = false) : Filter;
public sealed record Number(Field Field, Compare Compare, decimal Value, decimal? To = null) : Filter;
/// <summary>From a day, up to but not including another. One of them may be open.</summary>
public sealed record During(Field Field, DateOnly? From, DateOnly? Before) : Filter;
/// <summary>Policies in force on at least one day of a period (<c>From</c> up to but not including <c>Before</c>), or before it began if <c>Expired</c>.</summary>
public sealed record Cover(DateOnly From, DateOnly Before, bool Expired = false) : Filter;
/// <summary>Has at least <c>Min</c> and at most <c>Max</c> rows of a lower entity that meet <c>Where</c>.</summary>
public sealed record Has(Entity Entity, int Min, int? Max, IReadOnlyList<Is> Where) : Filter;

/// <summary>Why there is no answer: more than one meaning, a word nobody knows, something the data lacks, single records, a number Verity can't
/// work out, limits that exclude each other, or several questions at once.</summary>
public enum Why { Unclear, Word, Missing, Records, Calculation, Conflict, Several }

/// <summary>The query isn't one Verity can answer correctly. The message is for the person.</summary>
public sealed class InvalidQuery(string message, Why why = Why.Unclear) : Exception(message)
{
    public Why Why => why;
}

/// <summary>What exists in the three views (supabase/migrations/20261222230000_ask.sql). Every identifier in Ask's SQL comes from here.</summary>
public static class Schema
{
    public sealed record FieldInfo(Entity Entity, FieldKind Kind, string Column, string Label, params string[] Values);

    private static readonly Dictionary<Field, FieldInfo> Fields = new()
    {
        [Field.Region] = new(Entity.Customers, FieldKind.Category, "region", "region", "North", "South", "East", "West", "Central"),
        [Field.AgeGroup] = new(Entity.Customers, FieldKind.Category, "age_group", "age group", "0-17", "18-29", "30-39", "40-49", "50-59", "60-69", "70+"),
        [Field.Gender] = new(Entity.Customers, FieldKind.Category, "gender", "gender", "female", "male", "other"),
        [Field.Type] = new(Entity.Policies, FieldKind.Category, "type", "policy type", "health", "motor", "home", "life"),
        [Field.Status] = new(Entity.Claims, FieldKind.Category, "status", "claim status", "paid", "approved", "pending", "rejected"),
        [Field.Age] = new(Entity.Customers, FieldKind.Number, "age", "customer age"),
        [Field.Premium] = new(Entity.Policies, FieldKind.Number, "premium", "premium"),
        [Field.Amount] = new(Entity.Claims, FieldKind.Number, "amount", "claim amount"),
        [Field.JoinDate] = new(Entity.Customers, FieldKind.Date, "join_date", "join date"),
        [Field.StartDate] = new(Entity.Policies, FieldKind.Date, "start_date", "start date"),
        [Field.EndDate] = new(Entity.Policies, FieldKind.Date, "end_date", "end date"),
        [Field.ClaimDate] = new(Entity.Claims, FieldKind.Date, "claim_date", "claim date"),
    };

    public static FieldInfo Of(Field field) => Fields.TryGetValue(field, out var info) ? info : throw new InvalidQuery("Verity doesn’t have that field.");

    /// <summary>Whose rows a filter describes.</summary>
    public static Entity Owner(Filter filter) => filter switch
    {
        Is f => Of(f.Field).Entity,
        Number f => Of(f.Field).Entity,
        During f => Of(f.Field).Entity,
        Cover => Entity.Policies,
        Has f when f.Entity > Entity.Customers => Entity.Customers, // checked against the measure in Validate
        _ => throw new InvalidQuery("Verity doesn’t have that filter."),
    };

    public static string Plural(Entity entity) => entity switch { Entity.Customers => "customers", Entity.Policies => "policies", _ => "claims" };
    public static string Singular(Entity entity) => entity switch { Entity.Customers => "customer", Entity.Policies => "policy", _ => "claim" };

    /// <summary>
    /// Refuses whatever would be wrong rather than merely unusual. The main rule: rows may be joined upwards (a claim to its policy and
    /// customer), which never repeats one, but not downwards, which would count a premium once for every claim.
    /// </summary>
    public static AskQuery Validate(AskQuery query)
    {
        var (measure, by, where, order, top) = query;
        if (!Enum.IsDefined(measure.Of) || !Enum.IsDefined(order)) throw new InvalidQuery("Verity doesn’t have that kind of record.");
        var deepest = measure.Of;
        switch (measure)
        {
            case Calculation c when Of(c.Field).Kind != FieldKind.Number || !Enum.IsDefined(c.Aggregate):
                throw new InvalidQuery($"Verity can’t calculate that for the {Of(c.Field).Label}.", Why.Calculation);
            case Share { Conditions.Count: 0 }: throw new InvalidQuery("Say which part you want the share of.");
            case Share s: Check(s.Conditions, s.Of, s.Of); break;
            case Split when by.Count == 0: throw new InvalidQuery("Say what to split it by, such as region.");
            case Per p when !Enum.IsDefined(p.What) || p.What <= p.Of: throw new InvalidQuery($"Each {Singular(p.What)} belongs to one {Singular(p.Of)}, so there is no average to work out.", Why.Calculation);
            case Per p: deepest = p.What; break;
        }
        Check(where, deepest, measure.Of);
        IReadOnlyList<Filter> parts = measure is Share { Conditions: var conditions } ? conditions : [];
        if (parts.OfType<Is>().Any(p => by.Any(g => g.Field == p.Field) || where.OfType<Is>().Any(w => w.Field == p.Field)))
            throw new InvalidQuery("That share would always be 0% or 100%. Ask for the share of all of them, such as “share of all claims by claim status”.", Why.Calculation);
        if (Clash([.. where, .. parts])) throw new InvalidQuery("Nothing can meet all of those limits at once. Ask for each of them on its own.", Why.Conflict);

        if (by.Count > 2 || by.Distinct().Count() != by.Count) throw new InvalidQuery("Verity can group by one or two different things at a time.", Why.Calculation);
        foreach (var (field, grain) in by)
        {
            var info = Of(field);
            if (info.Kind == FieldKind.Number || (info.Kind == FieldKind.Date) != grain.HasValue || grain is { } g && !Enum.IsDefined(g)) throw new InvalidQuery($"Verity can’t group by {info.Label}.", Why.Calculation);
            if (info.Entity > measure.Of && !(measure is Count && info.Kind == FieldKind.Category))
                throw new InvalidQuery($"A {Singular(measure.Of)} can have several {Plural(info.Entity)}, so grouping by {info.Label} would count some of them more than once. Try region or age group{(measure.Of == Entity.Policies ? " or policy type" : "")} instead.", Why.Calculation);
        }
        if (top is < 1 or > 100) throw new InvalidQuery("Ask for the top 1 to 100.");
        if ((top is not null || order != Order.None) && by.Count == 0) throw new InvalidQuery("Say what to rank, such as regions or policy types.");
        if (top is not null && (order == Order.None || by.Count != 1)) throw new InvalidQuery("Verity can only rank one kind of group at a time.", Why.Calculation);
        return query;
    }

    /// <summary>
    /// Limits that no record can meet together. "Under 18 and over 65" means two groups to a person, but a record would have to be in
    /// both, so the answer would be a confident 0.
    /// </summary>
    private static bool Clash(IReadOnlyList<Filter> filters)
    {
        foreach (var same in filters.OfType<Is>().GroupBy(f => f.Field))
            if (!Of(same.Key).Values.Any(v => same.All(f => f.Values.Contains(v) != f.Not))) return true;
        foreach (var same in filters.OfType<Number>().GroupBy(f => f.Field)) // if any number fits, one next to a limit does
            if (!same.SelectMany(f => new[] { f.Value, f.To ?? f.Value }).SelectMany(v => new[] { v - 0.001m, v, v + 0.001m }).Any(v => v >= 0 && same.All(f => Meets(f, v)))) return true;
        var dates = filters.OfType<During>().GroupBy(f => f.Field).ToDictionary(g => g.Key, g => (From: g.Max(f => f.From), Before: g.Min(f => f.Before)));
        if (dates.Values.Any(d => d.From >= d.Before)) return true;
        var (start, end) = (dates.GetValueOrDefault(Field.StartDate), dates.GetValueOrDefault(Field.EndDate));
        if (start.From >= end.Before) return true; // a policy starts before it ends
        if (filters.OfType<Cover>().Any(c => c.Expired ? end.From >= c.From || start.From >= c.From : end.Before <= c.From || start.From >= c.Before)) return true;
        var has = filters.OfType<Has>().ToList();
        return has.Any(few => has.Any(many => few.Entity == many.Entity && few.Max < many.Min && few.Where.All(f => many.Where.Any(m => m.Field == f.Field && m.Not == f.Not && m.Values.SequenceEqual(f.Values)))))
            || has.Any(claims => claims is { Entity: Entity.Claims, Min: > 0 } && has.Any(none => none is { Entity: Entity.Policies, Max: 0, Where.Count: 0 })); // a claim needs a policy
    }

    private static bool Meets(Number f, decimal v) => f.Compare switch
    {
        Compare.Over => v > f.Value, Compare.AtLeast => v >= f.Value, Compare.Under => v < f.Value, Compare.AtMost => v <= f.Value, Compare.Between => v >= f.Value && v <= f.To, _ => v == f.Value,
    };

    private static void Check(IReadOnlyList<Filter> filters, Entity deepest, Entity of)
    {
        foreach (var filter in filters)
        {
            if (filter is Has has)
            {
                if (!Enum.IsDefined(has.Entity) || has.Entity <= of || deepest != of) throw new InvalidQuery("Verity can only check what a customer or a policy has.");
                if (has.Min < 0 || has.Max < has.Min || has is { Min: 0, Max: null }) throw new InvalidQuery("That number of policies or claims isn’t possible.");
                Check(has.Where, has.Entity, has.Entity);
                if (Clash(has.Where)) throw new InvalidQuery("Nothing can meet all of those limits at once. Ask for each of them on its own.", Why.Conflict);
                continue;
            }
            if (Owner(filter) > deepest)
                throw new InvalidQuery($"A {Singular(of)} can have several {Plural(Owner(filter))}, so Verity can’t tell which of them you mean.");
            if (filter is Number { Field: Field.Age } age && (age.To ?? age.Value) > 120) throw new InvalidQuery("That number is too high for an age. For an amount, write “with premium over 500” or “with claim amount over 5000”.");
            var valid = filter switch
            {
                Is f => Of(f.Field) is { Kind: FieldKind.Category } info && f.Values.Count > 0 && f.Values.Distinct().Count() == f.Values.Count && f.Values.All(info.Values.Contains),
                Number f => Of(f.Field).Kind == FieldKind.Number && Enum.IsDefined(f.Compare) && f.Value is >= 0 and < 1_000_000_000 && (f.Compare == Compare.Between) == f.To.HasValue && (f.To ?? f.Value) >= f.Value && (f.To ?? 0) < 1_000_000_000,
                During f => Of(f.Field).Kind == FieldKind.Date && (f.From ?? f.Before) is not null && (f.From is null || f.Before is null || f.From < f.Before),
                Cover f => f.From < f.Before,
                _ => false,
            };
            if (!valid) throw new InvalidQuery("Verity can’t use one of those limits. Check the numbers and the years.");
        }
    }

    // ---------- In words ----------

    /// <summary>
    /// The query as a sentence, written only from fixed words. It is shown with every answer and offered as a choice, and AskReader
    /// reads it back as the same query (AskReaderTests).
    /// </summary>
    public static string Write(AskQuery query)
    {
        var conditions = "";
        var name = query.Measure switch
        {
            Calculation { Aggregate: Aggregate.StandardDeviation } c => $"Standard deviation of {Of(c.Field).Label}",
            Calculation c => $"{c.Aggregate} {Of(c.Field).Label}",
            Split s => $"Share of all {Plural(s.Of)}",
            Share s => $"Share of {Plural(s.Of)}",
            Per p => $"Average number of {Plural(p.What)} per {Singular(p.Of)}",
            var m => $"Number of {Plural(m.Of)}",
        };
        if (query.Measure is Calculation && query.Where.Any(f => f is Has)) name += $" of {Plural(query.Measure.Of)}"; // whose policies or claims
        if (query.Measure is Share share) conditions = " that have " + List([.. share.Conditions.Select(Phrase)]);
        var where = query.Where.Count == 0 ? "" : " with " + List([.. query.Where.Select(Phrase)]);
        var by = query.By.Count == 0 ? "" : " by " + List([.. query.By.Select(Name)]);
        var order = query switch
        {
            { Top: { } n, Order: Order.High } => $", top {n}",
            { Top: { } n } => $", bottom {n}",
            { Order: Order.High } => ", highest first",
            { Order: Order.Low } => ", lowest first",
            _ => "",
        };
        return name + where + conditions + by + order;
    }

    private static string List(string[] parts) => parts.Length < 2 ? parts[0] : $"{string.Join(", ", parts[..^1])} and {parts[^1]}";

    public static string Name(Group group) => group.Grain is { } grain ? $"{Of(group.Field).Label.Split(' ')[0]} {grain.ToString().ToLowerInvariant()}" : Of(group.Field).Label;

    public static string Phrase(Filter filter) => filter switch
    {
        Is f => $"{Of(f.Field).Label} {(f.Not ? "other than " : "")}{string.Join(" or ", f.Values)}",
        Number { Compare: Compare.Between } f => $"{Of(f.Field).Label} between {Digits(f.Value)} and {Digits(f.To!.Value)}",
        Number f => $"{Of(f.Field).Label} {f.Compare switch { Compare.Over => "over", Compare.AtLeast => "at least", Compare.Under => "under", Compare.AtMost => "at most", _ => "exactly" }} {Digits(f.Value)}",
        During f => $"{Of(f.Field).Label} {Period(f.From, f.Before)}",
        Cover { Expired: true } => "cover that has expired",
        Cover f => f.Before == f.From.AddDays(1) ? "cover active today" : $"cover active {Period(f.From, f.Before)}",
        Has f => (f.Min, f.Max) switch
        {
            (0, 0) => "no",
            (0, { } max) => $"at most {max}",
            ({ } min, null) => $"at least {min}",
            var (min, max) when min == max => $"exactly {min}",
            var (min, max) => $"between {min} and {max}",
        } + string.Concat(f.Where.Select(w => " " + w.Values[0])) + " " + (f is { Min: 1, Max: null } or { Max: 1 } ? Singular(f.Entity) : Plural(f.Entity)),
        _ => throw new InvalidQuery("Verity doesn’t have that filter."),
    };

    private static string Digits(decimal value) => value.ToString("#,0.##", CultureInfo.InvariantCulture);

    private static string Period(DateOnly? from, DateOnly? before)
    {
        if (from is null) return $"before {Start(before!.Value)}";
        if (before is null) return $"since {Start(from.Value)}";
        var (start, last) = (from.Value, before.Value.AddMonths(-1)); // both begin a month
        if (last == start) return $"in {Month(start)}";
        if (start.Month % 3 == 1 && last == start.AddMonths(2)) return $"in Q{start.Month / 3 + 1} {start.Year}";
        if (start.Month != 1 || last.Month != 12) return $"from {Month(start)} to {Month(last)}";
        return start.Year == last.Year ? $"in {start.Year}" : $"from {start.Year} to {last.Year}";
    }

    private static string Start(DateOnly day) => day.Month == 1 ? $"{day.Year}" : Month(day);
    private static string Month(DateOnly day) => day.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
}
