using System.Globalization;
using System.Text.RegularExpressions;
using static Verity.Api.Application.AskReader;

namespace Verity.Api.Application.Agent;

/// <summary>One side of a comparison, that only Verity knows. A model gets its name, such as a1, and says which query it belongs to.</summary>
internal sealed record Side(string Label, IReadOnlyList<Filter> Filters);

/// <summary>
/// The limits of one question: regions, ages, amounts, dates and all others. They stay here. A model isn't told what they are, and if a limit belongs to every number, not even that there is one.
/// Verity adds them to a finished plan itself, so a model can't invent, change or leave out one. Where it isn't sure what a limit belongs to, there is no answer: it never asks a model about it.
/// Explained in docs/v3/privacy.md.
/// </summary>
internal sealed partial class AskFilters
{
    public const int MostSides = 4;

    /// <summary>What may leave: the question without its limits.</summary>
    public required IReadOnlyList<Part> Parts { get; init; }
    /// <summary>Belong to every query.</summary>
    public required IReadOnlyList<Filter> Everywhere { get; init; }
    /// <summary>a1, a2: two sides of a comparison. t1, t2: two periods, the earlier one first.</summary>
    public required IReadOnlyDictionary<string, Side> Sides { get; init; }
    /// <summary>A part is compared with the whole: some queries have the side a1, and at least one hasn't.</summary>
    public required bool Whole { get; init; }
    public required (Order End, int Most)? Rank { get; init; }
    /// <summary>"Customers with a claim": only for a query that counts or measures customers.</summary>
    private Entity? Only { get; init; }

    /// <summary>Adds the limits to a query from a plan. Everything a person will see of them comes from here.</summary>
    public AskQuery Attach(AskQuery plan, IReadOnlyList<string> sides)
    {
        if (Only is { } only && plan.Measure.Of != only) throw new InvalidQuery("A limit is about other records than the ones that are counted.");
        var query = plan with { Where = [.. plan.Where, .. Everywhere, .. sides.SelectMany(s => Sides[s].Filters)] };
        if (Rank is { } rank && query.By.Count > 0) query = query with { Order = rank.End, Top = rank.Most };
        return Schema.Validate(query);
    }

    /// <summary>Whether a plan uses the sides as the question does. It looks at names only, so what it says is the same whatever the limits are.</summary>
    public bool Fits(IReadOnlyList<IReadOnlyList<string>> queries) => queries.All(q => q.All(Sides.ContainsKey) && q.Count <= 1)
        && (Sides.Count == 0 || Sides.Keys.All(s => queries.Any(q => q.Contains(s))) && (Whole ? queries.Any(q => q.Count == 0) : queries.All(q => q.Count == 1)));

    // ---------- From the parts of a question to its limits ----------
    /// <param name="At">Its place among the parts.</param>
    /// <param name="Key">Limits with the same key are about the same thing.</param>
    private sealed record Found(int At, string Key, Filter Filter, string Label);

    /// <summary>Takes the limits out, or says null: Verity can't tell for sure what one of them belongs to.</summary>
    public static AskFilters? Of(IReadOnlyList<Part> parts, DateOnly today)
    {
        // "the Central region": the second word only says what the first one is
        Part[] all = [.. parts.Where((p, i) => !(p.Kind == "group" && i > 0 && parts[i - 1].Kind == "value" && Key(parts[i - 1]) == p.Is))];
        bool Any(string kind, params string[] names) => all.Any(p => p.Kind == kind && names.Contains(p.Is));
        int First(string kind, string name) => all.Index().FirstOrDefault(p => p.Item.Kind == kind && p.Item.Is == name, (-1, null!)).Item1;
        bool Is(int at, string kind, params string[] names) => at >= 0 && at < all.Length && all[at].Kind == kind && (names.Length == 0 || names.Contains(all[at].Is));

        var than = First("link", "than");
        if (all.Count(p => p is { Kind: "link", Is: "than" }) > 1) return null;
        var changes = Any("compare", "change", "rise", "fall") || Any("measure", "percent_change", "difference");
        var grouped = all.Any(p => p.Kind == "group");
        var ends = changes && !all.Any(p => p is { Kind: "group", Is: "year" or "quarter" or "month" }); // "from 2024 to 2025" is two years to compare, and by month it is one stretch of time
        var above = Math.Max(First("compare", "above_average"), First("compare", "below_average"));

        // 1. Take every limit out, with what says whose it is
        var found = new List<Found>();
        var gone = new HashSet<int>();
        (Order, int)? rank = null;
        Entity? only = null;
        bool active = Any("link", "active"), covered = false;
        for (var i = 0; i < all.Length; i++)
        {
            if (gone.Contains(i)) continue;
            var part = all[i];
            switch (part.Kind)
            {
                case "link" when part.Is is "active" or "expired":
                    gone.Add(i);
                    break;
                case "link" when part.Is == "not":
                    var to = i + 1;
                    while (Is(to, "value") && Key(all[to]) == Key(all[i + 1])) to += Is(to + 1, "link", "and", "or") && Is(to + 2, "value") && Key(all[to + 2]) == Key(all[to]) ? 2 : 1;
                    if (to == i + 1) return null; // not before anything else
                    var none = Enumerable.Range(i + 1, to - i - 1).Where(j => Is(j, "value")).Select(j => Value(all[j])).Distinct().ToArray();
                    found.Add(new(i, Key(all[i + 1]), new Is(FieldOf(all[i + 1]), none, true), ""));
                    Remove(i, to - 1);
                    break;
                case "link" when part.Is is "with" or "without" && Whose(i) is { } whose && Records(i + 1, whose) is ({ } has, var end):
                    if (part.Is == "without" && has is not { Min: 1, Max: null } || only is { } other && other != whose) return null;
                    only = whose;
                    found.Add(new(i, $"has {i}", part.Is == "without" ? has with { Min = 0, Max = 0 } : has, ""));
                    Remove(i, end);
                    break;
                case "link" when part.Is == "without" || part.Is == "with" && Records(i + 1, Entity.Customers).Item1 is not null && all[..i].Any(p => p.Kind == "record" || p.Kind == "value" && Key(p) == "gender"): return null; // of whom? "Regions with claims" are of nobody
                case "value":
                    found.Add(new(i, Key(part), new Is(FieldOf(part), [Value(part)]), Value(part)));
                    Remove(i, i);
                    break;
                case "limit":
                    if (Measured(i) is not { } about) return null;
                    var number = Number(part.Is, about);
                    found.Add(new(i, Name(about), number, Schema.Phrase(number)));
                    Remove(i, i);
                    break;
                case "period":
                    if (Dated(i) is not { } date) return null;
                    var (from, before, _) = ReadPoint(Said(part.Is), today);
                    var (last, open) = (i, all[Math.Max(0, i - 1)] is { Kind: "link", Is: var word } && i > 0 ? word : "");
                    DateOnly? start = from, stop = before;
                    if (open == "since") stop = null;
                    else if (open == "after") (start, stop) = (before, null);
                    else if (open == "before") (start, stop) = (null, from);
                    else if (open == "to" && !(ends && Is(i - 2, "period"))) (start, stop) = (null, before);
                    else if (Is(i + 2, "period") && (Is(i + 1, "link", "to") ? !ends : Is(i + 1, "link", "and") && open == "between" && !changes && (grouped || !Any("compare", "compare"))))
                        (stop, last) = (ReadPoint(Said(all[i + 2].Is), today).Before, i + 2);
                    if (start >= stop || date != Field.EndDate && !active && start > today) return null;
                    if (active && (start is null || stop is null)) return null;
                    covered = true;
                    found.Add(new(i, "period", active ? new Cover(start!.Value, stop!.Value) : new During(date, start, stop), part.Is));
                    Remove(i, last);
                    break;
                case "rank":
                    if (rank is not null || all.Count(p => p.Kind == "group") != 1) return null;
                    rank = (part.Is.StartsWith("highest", StringComparison.Ordinal) ? Order.High : Order.Low, int.Parse(part.Is.Split(' ')[1], CultureInfo.InvariantCulture));
                    break;
            }
        }
        if (Any("link", "active") && !covered) found.Add(new(First("link", "active"), "period", new Cover(today, today.AddDays(1)), "active"));
        if (Any("link", "expired") && !covered) found.Add(new(First("link", "expired"), "period", new Cover(today, today.AddDays(1), true), "expired"));
        if (Any("link", "expired") && active) return null;

        // 2. What is compared, and what belongs to every number
        var sides = new Dictionary<string, Side>();
        var at = new Dictionary<int, string>(); // where a side stands in the question
        List<Found> rest = [.. found];
        var whole = false;
        bool Counts(int j) => all[j].Kind is "record" or "field" && !gone.Contains(j) || all[j].Kind == "measure" && all[j].Is is "count" or "average" or "total" or "median" or "largest" or "smallest";
        var share = First("measure", "share");
        if (share >= 0 || above >= 0 && !grouped || than >= 0 && Is(than + 1, "link", "all"))
        {
            if (found.Count > 0)
            {
                List<Found> part;
                if (share >= 0)
                {
                    if (grouped || than >= 0 || above >= 0) return null;
                    var turned = found.Any(f => f.At < share) || Enumerable.Range(0, share).Any(Counts); // "rejected claims as a share of all claims"
                    var head = Enumerable.Range(share, all.Length - share).FirstOrDefault(j => all[j].Kind is "record" or "field" || all[j] is { Kind: "value" } v && Key(v) == "gender" && !Is(j + 1, "record", "customers"), -1);
                    if (head < 0) return null;
                    part = [.. found.Where(f => turned ? f.At < share : f.At > head)];
                    if (turned && found.Any(f => f.At > share && f.Key != "period")) return null;
                    if (part.Any(f => f.Key != "period")) part.RemoveAll(f => f.Key == "period"); // "rejected in 2024": the part and the whole are both of 2024
                    if (part.Count != 1) return null;
                }
                else
                {
                    part = found;
                    if (found.Any(f => f.At > Math.Max(above, than)) || found.Any(f => f.Key == "period") && found.Count > 1 || found.DistinctBy(f => f.Key).Count() < found.Count) return null;
                    if (above >= 0 && !Is(Enumerable.Range(0, all.Length).FirstOrDefault(Counts, -1), "measure", "average", "median")) return null; // "claims in the North above the average": of whom is that average?
                }
                whole = true;
                rest = [.. found.Except(part)];
                sides["a1"] = new(string.Join(", ", part.Select(f => f.Label.Length > 0 ? f.Label : Schema.Phrase(f.Filter))), [.. part.Select(f => f.Filter)]);
                foreach (var f in part) at[f.At] = "a1";
            }
        }
        else
        {
            foreach (var same in found.GroupBy(f => f.Key).Where(g => g.Count() > 1).ToList())
            {
                Found[] several = [.. same];
                var compared = than >= 0 && several[0].At < than && several[^1].At > than
                    || than < 0 && (Any("compare", "compare", "more", "less") || Any("measure", "difference", "percent_change") || same.Key == "period" && changes) && !(same.Key == "period" && Is(several[^1].At - 1, "link", "or"));
                if (compared && several.All(f => Written(f.Filter) == Written(several[0].Filter))) // the same limit on both sides is one for every number
                {
                    foreach (var again in several[1..]) rest.Remove(again);
                    continue;
                }
                if (compared && !(several[0].Filter is Is { Field: var field } && all.Any(p => p.Kind == "group" && p.Is == Name(field))))
                {
                    if (sides.Count > 0) return null; // two things are compared at once, and nobody says which belong together
                    Found[][] each = than >= 0 ? [[.. several.Where(f => f.At < than)], [.. several.Where(f => f.At > than)]] : [.. several.Select(f => new[] { f })];
                    if (each.Length > MostSides || Apart(several, than)) return null;
                    var one = each.Select(e => (From: e, Filter: Together(e))).ToList();
                    if (one.Any(o => o.Filter is null)) return null;
                    if (same.Key == "period")
                    {
                        if (one.Select(o => Length(o.Filter!)).Distinct().Count() != 1) return null; // a year isn't compared with a month
                        one = [.. one.OrderBy(o => Start(o.Filter!))];
                    }
                    foreach (var (n, (from, filter)) in one.Index())
                    {
                        var name = $"{(same.Key == "period" ? "t" : "a")}{n + 1}";
                        sides[name] = new(string.Join(" or ", from.Select(f => f.Label)), [filter!]);
                        at[from[0].At] = name;
                    }
                }
                else
                {
                    if (Together(several, than < 0) is not { } joined)
                    {
                        if (several.All(f => f.Filter is Number)) continue; // over 18 and under 65
                        return null;
                    }
                    rest.Add(new(several[0].At, same.Key, joined, ""));
                }
                foreach (var f in several) rest.Remove(f);
            }
            if (rest.Any(Unsure)) return null;
        }
        if (rest.Any(f => f.Filter is Is { Not: false, Values.Count: 1 } one && all.Any(p => p.Kind == "group" && p.Is == Name(one.Field)))) return null; // "is the North the region with the most claims?" isn't about claims of the North
        if (rest.Any(f => f.Key == "period" && all.Any(p => p.Kind == "group" && Length(f.Filter) == p.Is switch { "year" => 12, "quarter" => 3, "month" => 1, _ => 0 }))) return null;
        if (found.Count > 0 && Any("compare", "highest", "lowest") && !grouped && (Any("link", "whether") || !Any("field", "premium", "amount", "age", "value"))) return null;
        if (rest.Count > 0 && sides.Count == 0 && !grouped && above < 0 && Any("compare", "more", "less") && than < 0) return null; // more than what?
        if (sides.Count == 0 && changes && !Any("measure", "difference") && found.Count(f => f.Key == "period" && Length(f.Filter) > 0 && f.Label.Length > 0 && !Is(f.At + 1, "link", "to") && !Is(f.At - 1, "link", "between")) == 1 && !all.Any(p => p is { Kind: "group", Is: "year" or "quarter" or "month" })) return null; // up since when?
        if (rest.Where(f => f.Filter is not Has).Select(f => f.Filter).Concat(sides.Values.SelectMany(s => s.Filters)).Any(f => only is { } o && f is not Has && Schema.Owner(f) > o)) return null;
        foreach (var side in sides.Values.Select(s => s.Filters).DefaultIfEmpty([]))
            try { Schema.Validate(new(new Count(only ?? Entity.Claims), [], [.. rest.Select(f => f.Filter), .. side])); }
            catch (InvalidQuery) { return null; } // they exclude each other

        // 3. What is left of the question
        var left = new List<Part>();
        var who = false;
        for (var j = 0; j < all.Length; j++)
        {
            if (at.TryGetValue(j, out var name)) left.Add(new("filter", name));
            else if (all[j].Kind == "rank") left.Add(new("rank", all[j].Is.Split(' ')[0]));
            else if (!gone.Contains(j)) left.Add(all[j]);
            // A link in front of something that isn't there any more goes too, or its place would say that something was there. "Of motor policies" becomes "of policies"
            if (gone.Contains(j) && !at.ContainsKey(j) && !(left.LastOrDefault() is { Kind: "link", Is: "of" } && Enumerable.Range(j, all.Length - j).FirstOrDefault(k => !gone.Contains(k), -1) is var next && (Is(next, "record") || Is(next, "field"))))
                while (left.LastOrDefault() is { Kind: "link", Is: "and" or "of" or "with" or "between" or "to" or "or" or "since" or "after" or "before" or "which" }) left.RemoveAt(left.Count - 1);
            if (all[j].Kind == "value" && Key(all[j]) is "gender" or "status" && !who && !all.Index().Any(p => p.Item.Kind is "record" or "field" && !gone.Contains(p.Index)))
            {
                left.Insert(left.LastOrDefault() is { Kind: "filter" } ? left.Count - 1 : left.Count, new("record", Key(all[j]) == "gender" ? "customers" : "claims")); // "how many women": of what is part of the plan, which women isn't
                who = true;
            }
        }
        for (var j = left.Count - 1; j > 0; j--) if (left[j] == left[j - 1]) left.RemoveAt(j);
        while (left.FirstOrDefault() is { Kind: "link", Is: "and" or "of" or "or" }) left.RemoveAt(0);
        if (!left.Any(p => p.Kind is "record" or "field")) return null;
        return new() { Parts = left, Everywhere = [.. rest.Select(f => f.Filter)], Sides = sides, Whole = whole, Rank = rank, Only = only };

        // ---------- What stands around a limit ----------
        void Remove(int a, int b) { for (var j = a; j <= b; j++) gone.Add(j); }

        // Whose records "with" and "without" are about: the ones named right before
        Entity? Whose(int with)
        {
            for (var j = with - 1; j >= 0; j--)
            {
                if (all[j].Kind == "record") return Of(all[j].Is);
                if (all[j].Kind == "value" && Key(all[j]) == "gender") return Entity.Customers;
                if (all[j].Kind == "value" || all[j].Kind == "limit" || all[j] is { Kind: "link", Is: "and" or "which" or "active" } or { Kind: "field", Is: "age" }
                    || gone.Contains(j) || all[j] is { Kind: "measure", Is: "count" } || all[j].Kind == "measure" && j == 0) continue;
                return null;
            }
            return null;
        }

        // "2 rejected claims" after "with", and where it ends. Only records that the others can have several of
        (Has?, int) Records(int from, Entity whose)
        {
            var j = from;
            while (Is(j, "link", "all")) j++;
            var number = Is(j, "limit") ? all[j++].Is : null;
            var values = new List<Is>();
            while (Is(j, "value") && FieldOf(all[j]) is Field.Type or Field.Status) values.Add(new(FieldOf(all[j]), [Value(all[j++])]));
            var what = Is(j, "record") ? Of(all[j].Is) : values.Count > 0 && number is null ? values.Max(v => Schema.Of(v.Field).Entity) : (Entity?)null;
            if (what is not { } deeper || deeper <= whose || values.DistinctBy(v => v.Field).Count() < values.Count || values.Any(v => Schema.Of(v.Field).Entity > deeper)) return (null, 0);
            var n = Number(number ?? "at least 1", Field.Premium);
            var many = (int)n.Value;
            (int, int?) range = n.Compare switch { Compare.Over => (many + 1, null), Compare.Under => (0, many - 1), Compare.AtLeast => (many, null), Compare.AtMost => (0, many), Compare.Between => (many, (int)n.To!.Value), _ => (many, many) };
            var (min, max) = range;
            return (new(deeper, min, max, [.. values]), Is(j, "record") ? j : j - 1);
        }

        // Which field a number is about, if that is certain. The field itself goes too: it was there for the number
        Field? Measured(int limit)
        {
            if (Is(limit + 1, "record", "policies", "claims")) return null; // "2 claims", but nobody has them
            var to = all[limit].Is.Split(' ').Select(w => decimal.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).Max();
            for (var j = limit - 1; j >= 0; j--)
            {
                if (all[j].Kind == "field" && !gone.Contains(j) && all[j].Is is "age" or "premium" or "amount" && Enumerable.Range(j + 1, limit - j - 1).All(k => Is(k, "link", "of", "with")))
                {
                    if (Is(j - 1, "measure") || Is(j - 1, "compare")) return null; // "is the average premium over 500": a question, not a limit
                    Remove(j, j);
                    return FieldNamed(all[j].Is);
                }
                if (all[j].Kind == "limit" && found.LastOrDefault() is { Filter: Number same }) return same.Field;
                if (all[j].Kind == "record" && all[j].Is == "customers" || all[j].Kind == "value" && Key(all[j]) == "gender") return to <= 120 ? Field.Age : null;
                if (all[j].Kind == "record") return to <= 120 ? null : all[j].Is == "claims" ? Field.Amount : Field.Premium;
                if (gone.Contains(j) || all[j].Kind == "value" || all[j].Kind == "link") continue;
                return null;
            }
            return null;
        }

        // Which date a period is about. A claim has only one. For customers and policies the question has to say it
        Field? Dated(int period)
        {
            if (active) return Field.StartDate;
            for (var j = period - 1; j >= 0; j--)
            {
                if (all[j].Kind == "field" && all[j].Is.EndsWith("_date", StringComparison.Ordinal)) { Remove(j, j); return FieldNamed(all[j].Is); }
                if (all[j] is { Kind: "link", Is: "expired" }) return Field.EndDate;
                if (all[j].Kind == "period" && found.LastOrDefault(f => f.Key == "period") is { Filter: During same }) return same.Field;
                if (all[j].Kind is "link" or "period" || gone.Contains(j) && all[j].Kind == "value" || all[j].Kind == "compare") continue;
                break;
            }
            if (Enumerable.Range(period, all.Length - period).FirstOrDefault(j => all[j].Kind == "field" && all[j].Is.EndsWith("_date", StringComparison.Ordinal), -1) >= 0) return null;
            // "motor policies" only names a kind, but "policies" alone have dates of their own
            var others = Any("field", "premium") || Enumerable.Range(0, all.Length).Any(j => Is(j, "record", "policies") && !Is(j - 1, "value"));
            return !others && (Any("record", "claims") || Any("field", "amount") || all.Any(p => p.Kind == "value" && Key(p) == "status")) ? Field.ClaimDate : null;
        }

        // Different records or measures on the two sides, or a limit that stands between them
        bool Apart(Found[] several, int middle)
        {
            HashSet<string> Named(int a, int b) => [.. Enumerable.Range(a, b - a).Where(j => all[j].Kind is "record" or "field" && !gone.Contains(j)).Select(j => all[j].Is)];
            var (first, last) = (several[0].At, several[^1].At);
            var (one, other) = middle >= 0 ? (Named(0, middle), Named(middle, all.Length)) : Named(0, first) is { Count: > 0 } before ? (before, Named(first, last)) : (Named(first, last), Named(last, all.Length));
            return one.Count > 0 && other.Count > 0 && !one.IsSubsetOf(other) && !other.IsSubsetOf(one) || found.Any(f => !several.Contains(f) && f.At > first && f.At < last && !Twice(f));
        }

        // The same limit on both sides of "than"
        bool Twice(Found f) => than >= 0 && found.Any(o => o.Key == f.Key && Written(o.Filter) == Written(f.Filter) && o.At > than != f.At > than);

        // A limit that could belong to one of two numbers only
        bool Unsure(Found f)
        {
            if (Any("link", "its")) return false;
            var counted = Enumerable.Range(0, all.Length).Where(Counts).ToList();
            if (counted.Count == 0) return false;
            if (f.At < counted[0]) return than >= 0 && f.At > than;
            if (than >= 0 && counted.Any(j => j > than)) return !Twice(f);
            var measures = counted.Where(j => all[j].Kind == "measure").ToList();
            return than < 0 && measures.Count > 1 && f.At > measures[0] && f.At < measures[^1];
        }
    }

    /// <summary>Several limits on the same thing as one: any of these regions, or years that follow each other.</summary>
    private static Filter? Together(Found[] all, bool periods = true) => all switch
    {
        [var only] => only.Filter,
        _ when all.All(f => f.Filter is Is { Not: false }) => new Is(((Is)all[0].Filter).Field, [.. all.SelectMany(f => ((Is)f.Filter).Values).Distinct()]),
        _ when periods && all.All(f => f.Filter is During { From: not null, Before: not null }) && all.Select(f => (During)f.Filter).OrderBy(d => d.From).ToList() is var d && d.DistinctBy(x => x.Field).Count() == 1 && d.Zip(d.Skip(1)).All(p => p.First.Before == p.Second.From) => new During(d[0].Field, d[0].From, d[^1].Before),
        _ => null,
    };

    private static string Written(Filter filter) => Schema.Phrase(filter);
    /// <summary>In months. 0: open, or no period.</summary>
    private static int Length(Filter filter) => filter switch
    {
        During { From: { } a, Before: { } b } => (b.Year - a.Year) * 12 + b.Month - a.Month,
        Cover { From: var a, Before: var b } => (b.Year - a.Year) * 12 + b.Month - a.Month,
        _ => 0,
    };
    private static DateOnly Start(Filter filter) => filter is Cover c ? c.From : ((During)filter).From ?? DateOnly.MinValue;

    // ---------- The parts, read back ----------
    private static string Name<T>(T value) where T : struct, Enum => DataSummary.Named(value);
    private static Field FieldNamed(string name) => Enum.GetValues<Field>().First(f => Name(f) == name);
    private static string Key(Part value) => value.Is.Split(':')[0];
    private static Field FieldOf(Part value) => FieldNamed(Key(value));
    private static string Value(Part value) => value.Is.Split(": ")[1];
    private static Entity Of(string record) => record switch { "customers" => Entity.Customers, "policies" => Entity.Policies, _ => Entity.Claims };
    /// <summary>2024-Q1 as the reader of periods takes it.</summary>
    private static string Said(string period) => period.Contains('Q') ? $"q{period[^1]} {period[..4]}" : period;

    private static Number Number(string limit, Field field)
    {
        var m = Limit.Match(limit);
        decimal Of(string group) => decimal.Parse(m.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);
        return new(field, m.Groups["how"].Value switch { "over" => Compare.Over, "under" => Compare.Under, "at least" => Compare.AtLeast, "at most" => Compare.AtMost, "between" => Compare.Between, _ => Compare.Exactly }, Of("n"), m.Groups["to"].Success ? Of("to") : null);
    }
    [GeneratedRegex("^(?<how>over|under|at least|at most|exactly|between) (?<n>[0-9]+)(?: and (?<to>[0-9]+))?$")] private static partial Regex Limit { get; }
}
