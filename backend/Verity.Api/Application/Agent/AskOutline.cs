using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Verity.Api.Application.AskReader;

namespace Verity.Api.Application.Agent;

/// <summary>One thing a question names. Both texts come from Verity's fixed lists, or are a number or a period that passed, which <see cref="AskFilters"/> keeps here. Never a word the person wrote.</summary>
public sealed record Part(string Kind, string Is);

/// <summary>Either an outline, or why there is none, in Verity's words. With <c>Choices</c> the question can mean several things, and Verity asks back itself.</summary>
public sealed record Outlined(AskOutline? Outline, string Message = "", IReadOnlyList<AskQuery>? Meanings = null)
{
    public IReadOnlyList<AskQuery> Choices => Meanings ?? [];
}

/// <summary>
/// What a model gets in place of a question: a list of parts in the order of the question, each from a closed list, and without the limits, which <see cref="AskFilters"/> keeps. <see cref="AskWording"/> and the rules here take the question
/// apart on this computer. A word that no rule knows ends it: it isn't dropped, passed on or guessed. So a name, an illness or an order can't leave as text, because no text leaves.
///
/// A rare combination of limits can point to somebody. It doesn't leave, and the counts below are a second layer. Explained in docs/v3/privacy.md.
/// </summary>
public sealed partial class AskOutline
{
    public const int MostDetails = 3; // different limits at once. A month or a quarter counts as two
    public const int MostAboutPerson = 2; // of region, gender, age and join date
    public const int MostParts = 60;

    private AskOutline(Guid user, AskFilters filters) => (User, Filters) = (user, filters);
    public Guid User { get; }
    /// <summary>What leaves. No limit is in it.</summary>
    public IReadOnlyList<Part> Parts => Filters.Parts;
    /// <summary>What stays: the limits, which Verity adds to a plan itself. <see cref="Input"/> doesn't read them.</summary>
    internal AskFilters Filters { get; }

    // ---------- What Verity says when it stops ----------
    private const string Not = "This question wasn’t sent to an AI model. ";
    private const string OnePerson = Not + "It asks about one person or one record. Ask about a group instead, such as a region or an age group.";
    private const string LooseNumber = Not + "Verity can’t tell what one of its numbers means. Write a limit with a round number, such as “over 60” or “premium over 500”.";
    private const string Narrow = Not + "It gives too many details at once, which can point to one person. Leave some of them out.";
    private const string TwoValues = Not + "It names two different values without saying how they belong together. Write “North and South”, for example.";
    private const string Unsure = Not + "Verity can’t tell for sure what each of its limits belongs to, such as a region, an age or a year. Ask for one number at a time, with the limits at the end.";
    private const string WhichDate = Not + "Verity can’t tell which date you mean. Say it, for example “policies that started in 2024” or “customers who joined in 2024”.";
    private const string Vague = "That can mean several things. Choose one, or change the question.";

    // ---------- What a question can hold ----------
    private const string Adjective = $"(?:{Types}|{Statuses}|single|active|expired)", After = "(?:types?|kinds?|status(?:es)?|amounts?|sizes?|values?|costs?|dates?|years?|months?|quarters?|counts?)";
    private const string High = "highest|largest|biggest|greatest|maximum|max", Low = "lowest|smallest|minimum|min";
    private const string Person = "(?:customer|client|person|policyholder|claimant|man|woman|male|female)";

    /// <summary>Words, and what they become. The first that fits at a place wins. Nothing: the word changes nothing. "?": it can mean several things. "!": one person or one record.</summary>
    private static readonly (Regex Words, string[] Parts)[] Rules = [.. $$"""
        # one person or one record
        (?<!(?:per|each|every|average|by) (?:{{Adjective}} )?){{Person}}(?! (?:ages?|age groups?|regions?|genders?)(?!\S))(?<!male|female) => !
        (?:male|female) {{Person}} => !
        the (?:{{Adjective}} )*(?:claim|policy)(?! (?:{{After}}|holders?)(?!\S)) => !
        (?<!(?:with|have|has|had|having|holds?|owns?|made|filed|without|per|for|and|or|not) )an? (?:{{Adjective}} )*(?:claim|policy)(?! {{After}}(?!\S)) => !
        # how it begins, and politeness
        (?<=^)(?:is|are|was|were|does|did|do|has|have)(?: (?:there|we|our))? => link whether
        (?:do|did|does|can|could|would) (?:we|you|i)(?: (?:have|get|see|know|tell|show|give|find|please))*(?: me| us)? =>
        i (?:want|need|would like)(?: to)?(?: (?:know|see))? =>
        (?:show|give|tell|let)(?: (?:me|us))?(?: know)?|(?:is|are|was|were) there|say(?= (?:how|which|what|whether) )|thank you =>
        how (?:large|big|high|low|small|much)(?= (?:is|are|was|were|the) ) =>
        # what a dearer or cheaper group to insure is, has two meanings: its premiums or its claims
        (?:(?:more|less|most|least) expensive|cheapest) to insure => ?, field premium
        # measures
        by (?:how (?:many|much) percent|what percent(?:age)?)|percent(?:age)? change|change in percent => measure percent_change
        how (?:many|much)(?= (?:more|less|fewer|higher|lower|bigger|larger|greater|smaller) ) => measure difference
        by how much(?= (?:did|do|does|has|have|is|was) ) =>
        count(?: all)?(?: the)?(?= (?:{{Adjective}} )*{{Records}}) => measure count
        (?<=(?:average|total|median|highest|lowest|largest|smallest) )(?:price|size|value|cost)s? of(?: an?)?(?= (?:{{Adjective}} )*(?:policy|policies|claims?)(?!\S)) => field value
        (?:the )?(?:total |overall )?(?:number|count) of|how many(?: of(?: the| our)?)?|how often => measure count
        claims? counts? => measure count, record claims
        (?:most|(?<low>least)) (?:common|often|frequent|frequently) => compare highest, measure count
        (?:above|over|(?:higher|more|greater|larger|bigger) than) (?:the )?(?:overall )?(?:average|mean)(?! (?:claims?|premiums?|amounts?|age|customer)(?!\S)) => compare above_average
        (?:below|under|(?:lower|less|fewer|smaller) than) (?:the )?(?:overall )?(?:average|mean)(?! (?:claims?|premiums?|amounts?|age|customer)(?!\S)) => compare below_average
        older than (?:the )?(?:average|mean)(?: age| customer)? => field age, compare above_average
        younger than (?:the )?(?:average|mean)(?: age| customer)? => field age, compare below_average
        (?:{{High}})(?= (?:and (?:the )?(?:{{Low}}) )?(?:{{Adjective}} )*claim(?! {{After}}(?!\S))(?!\S)) => measure largest, field amount
        (?:{{Low}})(?= (?:and (?:the )?(?:{{High}}) )?(?:{{Adjective}} )*claim(?! {{After}}(?!\S))(?!\S)) => measure smallest, field amount
        (?:on )?(?:average|avg|mean) => measure average
        median => measure median
        totals?|sum(?: of)?|combined|how much(?= (?:premium|did|have|was|has) ) => measure total
        rejection rate => measure share, value status: rejected
        (?:as )?(?:an? )?(?:shares?|percentages?|proportions?|fractions?|parts?|portions?|ratio)(?: of)?|what percent of => measure share
        in percent|percent|% => measure percent
        (?:the )?(?:differences?|gap)|differs? => measure difference
        # money that was paid out
        pay out|paid out|payouts? => measure total, field amount, value status: paid
        # fields
        claims? (?:amounts?|sizes?|values?|costs?)|amounts?(?: claimed)?(?: of(?= (?:the |all )*claims?(?!\S)))? => field amount
        (?:policy )?premiums?|policy (?:prices?|costs?) => field premium
        (?:claim|join|start|end) (?:dates?|(?=years?|quarters?|months?)) => date
        (?:customer )?age (?:groups?|ranges?|bands?) => group age_group
        (?:customer )?ages?|how old => field age
        (?:policy |insurance )?(?:types?|kinds?)(?: of (?:policy|policies|insurance))? => group type
        (?:claims? )?status(?:es)? => group status
        (?:customer )?regions?|areas? => group region
        (?:customer )?genders?|sex => group gender
        by month|monthly|months? => group month
        by quarter|quarterly|quarters? => group quarter
        by year|yearly|annually|years?|over the years => group year
        joined|join|joins|joining|signed up|sign up|new(?= (?:{{Types}} )?customers) => field join_date
        starts?|started|starting|begins?|began|new(?= (?:{{Types}} )?policies) => field start_date
        (?:has|have|are|is) expired|expired => link expired
        ends?|ended|ending|expires?|expiring => field end_date
        (?:currently )?(?:active|in force)(?: (?:now|today|right now))? => link active
        # comparing
        compared (?:to|with)|than|versus|vs => link than
        compared?|comparison|comparing|compares => compare compare
        (?:rise|rose|go up|went up|increased?|grow|grew) or (?:fall|fell|(?:go )?down|decreased?|shrink|shrank)|chang(?:e|es|ed|ing)|develop(?:s|ed)?|evolved?|trends?|over time => compare change
        rises?|rose|risen|increas(?:e|es|ed|ing)|gr(?:ow|ows|ew|own|owing|owth)|(?:go|goes|went|gone|going) up => compare rise
        falls?|fell|fallen|decreas(?:e|es|ed|ing)|drop(?:s|ped)?|(?:go|goes|went|gone|going) down => compare fall
        (?:most|more) expensive => compare highest, field premium
        (?:least|less) expensive|cheapest => compare lowest, field premium
        most|{{High}}|descending => compare highest
        least|fewest|{{Low}}|ascending => compare lowest
        more|higher|greater|larger|bigger|above|exceeds?|exceeded => compare more
        less|fewer|lower|smaller|below => compare less
        (?:rank|ranked|ranking|sort|sorted|order|ordered)(?: by)?|highest first => compare ranking
        # how things belong together
        not|excluding|except(?: for)?|other than|apart from|non => link not
        without|with no|(?:who |that )?(?:have|has|had) (?:no|not)|(?:have |has )?never (?:had|made|filed)|no => link without
        (?:for )?(?:each|every)|per => link per
        (?:spread|distributed|divided)(?: out)? (?:over|across|among|between|by)|break down(?: by)? => link by
        by|split(?: by)?|breakdown|broken down(?: by)?|distribution|grouped by|divided by => link by
        (?:who |that |which )?(?:with|have|has|had|having|holds?|holding|owns?) => link with
        and|,|plus => link and
        or => link or
        of => link of
        between => link between
        to|until|till|through => link to
        since|(?:in|on) or after => link since
        after => link after
        before => link before
        its|it|their|they|them|there => link its
        also|same|(?<=(?:the|that) )1 => link same
        which|whose|where => link which
        all|overall|altogether|any => link all
        # records. One alone is only a kind of record here: "per claim", "with a claim"
        {{Customers}} => record customers
        (?<=(?:women|men|customers) )claim => record claims
        {{Policies}} => record policies
        {{Claims}} => record claims
        # words that change nothing
        (?:pays?|paying)(?= .*premiums?) =>
        a|an|the|is|are|was|were|be|been|do|does|did|still|got|makes?|(?:who )?lives?(?= in )|we|us|our|what|how|who|that|please|thanks|hello|hi|verity|calculate|compute|determine|provide|display|list|show|get|see|find|in|at|on|from|for|as|about|across|within|among|during|loaded|recorded|data|filed|made|submitted|received|happen|happened|occurred|exist|exists|come|comes|came|brings? in|brought in|saw|currently|now|so far|both|either|insurance|insured|much|many =>
        # words that can mean several things. What comes with them only picks the choices, and nothing is sent
        winter|spring|summer|autumn|seasons?|seasonal => ?, group month
        young|old|older|younger|oldest|youngest => ?, group age_group
        catch(?:ing|es)? up => ?
        what about|how about|too|best|worst|better|worse|good|bad|well|strongest|weakest|important|matters?|interesting|relevant|big|small|large|high|low|recent|recently|lately|latest|things?|numbers?|figures?|results?|going|doing|perform(?:s|ing|ance)?|popular|normal|unusual|typical|costs?|pays?|paying|expensive => ?
        """.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l[0] != '#').Select(l => l.Split(" =>")).Select(l => (At(l[0]), l[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))];

    private static Regex At(string words) => new($@"\G(?:{words})(?!\S)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);
    private static readonly Regex
        APeriod = At(Point), AValue = At($"{Regions}|{Women}|{Men}|{Types}|{Statuses}|(?:awaiting|waiting for) (?:an? )?(?:decision|approval)"),
        ALimit = At($@"(?<age>ages?|aged|older|younger)?(?: )?(?:{Bound})(?<age> years? olds?| years of age| years)?"), Aged = new("age|old|young", RegexOptions.CultureInvariant),
        ARank = At(@"(?:top|(?:highest|largest|biggest)|(?<low>bottom|lowest|smallest)) (?<n>[1-9]\d?)"), HowMany = At($@"(?<n>[1-9]\d?)(?= (?:(?:{Types}|{Statuses}) )*(?:{Policies}|{Claims})(?!\S))");

    [GeneratedRegex(@"\bdifferences? (in|between)\b", RegexOptions.CultureInvariant)] private static partial Regex Between();

    public static Outlined Of(Guid user, string question, DateOnly today)
    {
        if (user == Guid.Empty) throw new ArgumentException("An outline belongs to a person.", nameof(user));
        if (question.Trim().Length is < 3 or > AskService.MaxQuestion) return new(null, $"Write a question of 3 to {AskService.MaxQuestion} characters.");
        if (AskGate.Sensitive(question) is { } sensitive) return new(null, Not + sensitive);

        var text = AskWording.Plain(Between().Replace(string.Join(' ', Split(question)), "gap $1")); // for the fixed rules a difference is only a comparison
        var parts = new List<Part>();
        var (vague, one) = (false, false);
        string? unknown = null, wrong = null;
        for (var at = 0; at < text.Length;)
        {
            var length = Take(text, at, today, parts, ref vague, ref one, ref wrong);
            if (length == 0)
            {
                length = text.IndexOf(' ', at) is >= 0 and var space ? space - at : text.Length - at;
                unknown ??= text.Substring(at, length);
            }
            at += length + 1;
        }
        if (one) return new(null, OnePerson);
        if (unknown is not null)
            return new(null, unknown.Any(char.IsAsciiDigit) ? LooseNumber : $"{Not}Verity can’t pass on {(AskGate.Knows(unknown) ? $"the word “{unknown}”" : "one of its words")}, because it isn’t about the loaded customers, policies and claims. Use simple words for them, and ask about a group.");
        if (wrong is not null) return new(null, wrong);

        for (var i = parts.Count - 1; i > 0; i--) if (parts[i] == parts[i - 1]) parts.RemoveAt(i);
        if (Together(parts) is { } alone) return new(null, alone);
        if (vague || !parts.Any(p => p.Kind is "record" or "field" or "measure" || p.Is.StartsWith("gender", StringComparison.Ordinal))) return new(null, Vague, Meanings(parts));
        // The older check looks at the question as it was written. It is a second layer now, for what would leave, and still refuses what it always did.
        if (AskContext.Problem(question) is { } problem) return new(null, problem);
        if (parts.Count > MostParts) return new(null, Narrow);
        if (AskFilters.Of(parts, today) is { } filters) return new(new(user, filters));
        var year = parts.FindIndex(p => p.Kind == "period"); // "policies in 2024": started, ended or in force. With a date in front of it, would the question be clear?
        return new(null, year >= 0 && AskFilters.Of([.. parts[..year], new("field", "start_date"), .. parts[year..]], today) is not null ? WhichDate : Unsure);
    }

    /// <summary>Reads what stands at one place, and says how long it was. 0: no rule knows it.</summary>
    private static int Take(string text, int at, DateOnly today, List<Part> parts, ref bool vague, ref bool one, ref string? wrong)
    {
        if (APeriod.Match(text, at) is { Success: true } time)
        {
            var (from, _, grain) = ReadPoint(time.Value, today);
            parts.Add(new("period", grain switch { Grain.Year => $"{from:yyyy}", Grain.Quarter => $"{from:yyyy}-Q{from.Month / 3 + 1}", _ => from.ToString("yyyy-MM", CultureInfo.InvariantCulture) }));
            return time.Length;
        }
        if (ARank.Match(text, at) is { Success: true } rank)
        {
            parts.Add(new("rank", $"{(rank.Groups["low"].Success ? "lowest" : "highest")} {rank.Groups["n"].Value}"));
            return rank.Length;
        }
        if (HowMany.Match(text, at) is { Success: true } some)
        {
            parts.Add(new("limit", $"exactly {some.Groups["n"].Value}"));
            return some.Length;
        }
        if (ALimit.Match(text, at) is { Success: true } limit && decimal.TryParse(limit.Groups["n"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n))
        {
            var to = limit.Groups["to"].Success && decimal.TryParse(limit.Groups["to"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var t) ? t : (decimal?)null;
            if (!(n is >= 1990 and <= 2100 && to is >= 1990 and <= 2100)) // years, which are read one by one
            {
                if (n is >= 1990 and <= 2100 || !Round(n) || !Round(to ?? 0) || to < n + 5 || limit.Groups["exact"].Success && n > 20) wrong ??= LooseNumber; // five years of age, at least
                if (Aged.IsMatch(limit.Value) && parts.LastOrDefault() is not { Kind: "field", Is: "age" }) parts.Add(new("field", "age"));
                string How(string group, string word) => limit.Groups[group].Success ? word : "";
                var word = How("over", "over") + How("under", "under") + How("least", "at least") + How("most", "at most") + How("exact", "exactly");
                parts.Add(new("limit", to is { } end ? $"between {Digits(n)} and {Digits(end)}" : $"{word} {Digits(n)}"));
                return limit.Length;
            }
        }
        if (AValue.Match(text, at) is { Success: true } value && !Rules.Take(4).Any(r => r.Words.IsMatch(text, at)))
        {
            var label = ValueOf(value.Value);
            parts.Add(new("value", $"{Named(Categories.First(f => Schema.Of(f).Values.Contains(label)))}: {label}"));
            return value.Length;
        }
        foreach (var (words, into) in Rules)
        {
            if (words.Match(text, at) is not { Success: true, Length: > 0 } m) continue;
            foreach (var part in into)
                if (part == "!") one = true;
                else if (part == "?") vague = true;
                else if (part == "date") parts.Add(new("field", $"{m.Value.Split(' ')[0]}_date"));
                else if (part == "compare highest" && m.Groups["low"].Success) parts.Add(new("compare", "lowest"));
                else parts.Add(new(part.Split(' ', 2)[0], part.Split(' ', 2)[1]));
            return m.Value.TrimEnd().Length;
        }
        return 0;
    }

    /// <summary>At most two digits that say something, or an age. An exact amount can point to one record, and a person could copy it from an answer.</summary>
    private static bool Round(decimal n) => n % 1 == 0 && (n <= 120 || n.ToString("0", CultureInfo.InvariantCulture)[2..].All(d => d == '0'));
    private static string Digits(decimal n) => n.ToString("0", CultureInfo.InvariantCulture);
    private static string Named<T>(T value) where T : struct, Enum => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
    private static readonly Field[] Categories = [.. Enum.GetValues<Field>().Where(f => Schema.Of(f).Kind == FieldKind.Category && f != Field.AgeGroup)];

    /// <summary>Looks at all parts at once: values that contradict each other, and so many details that they describe somebody.</summary>
    private static string? Together(List<Part> parts)
    {
        string? Field(Part p) => p.Kind switch { "value" => p.Is.Split(':')[0], "period" => "period", _ => null };
        for (var i = 0; i < parts.Count; i++)
            for (var j = i + 1; j < parts.Count; j++)
                if (parts[i].Kind == "value" && parts[j].Kind == "value" && Field(parts[i]) == Field(parts[j]))
                {
                    if (parts[i] != parts[j] && !parts[i..j].Any(p => p is { Kind: "link", Is: "and" or "or" or "than" or "to" } or { Kind: "compare" })) return TwoValues;
                    break;
                }
        var fields = parts.Select(Field).OfType<string>().ToHashSet();
        var limits = parts.Index().Count(p => p.Item.Kind == "limit" && !(p.Index + 1 < parts.Count && parts[p.Index + 1] is { Kind: "record", Is: not "customers" })); // "2 claims" is about nobody's age or money
        var aged = parts.Any(p => p is { Kind: "field", Is: "age" }) && limits > 0;
        var month = parts.Any(p => p.Kind == "period" && p.Is.Length > 4) ? 1 : 0;
        var person = (fields.Contains("region") ? 1 : 0) + (fields.Contains("gender") ? 1 : 0) + (aged ? 1 : 0) + (parts.Any(p => p is { Kind: "field", Is: "join_date" }) ? 1 : 0);
        return fields.Count + month + limits > MostDetails || person > MostAboutPerson ? Narrow : null;
    }

    /// <summary>For a question that can mean several things: totals about what it names, that Ask can answer without AI.</summary>
    private static List<AskQuery> Meanings(List<Part> parts)
    {
        var of = parts.Any(p => p is { Kind: "field", Is: "premium" }) ? Entity.Policies : parts.FirstOrDefault(p => p.Kind == "record")?.Is switch { "customers" => Entity.Customers, "policies" => Entity.Policies, "claims" => Entity.Claims, _ => parts.Any(p => p.Is.StartsWith("gender", StringComparison.Ordinal)) ? Entity.Customers : Entity.Claims };
        List<Filter> where = [.. parts.Where(p => p.Kind == "value").Select(p => p.Is.Split(": ")).GroupBy(p => p[0]).Select(v => new Is(Enum.GetValues<Field>().First(f => Named(f) == v.Key), [.. v.Select(p => p[1]).Distinct()]))];
        Group by = new(parts.FirstOrDefault(p => p.Kind == "group" && p.Is is not ("year" or "quarter" or "month"))?.Is is { } g ? Enum.GetValues<Field>().First(f => Named(f) == g) : new[] { Field.Region, Field.AgeGroup }.First(f => where.OfType<Is>().All(w => w.Field != f)));
        var money = of == Entity.Policies ? Field.Premium : Field.Amount;
        var months = parts.Any(p => p is { Kind: "group", Is: "month" });
        AskQuery[] all =
        [
            new(new Count(of), [by], where, Order.High), new(new Calculation(Aggregate.Total, money), [by], where, Order.High), new(new Calculation(Aggregate.Average, money), [by], where, Order.High),
            new(new Count(of), [new(of switch { Entity.Customers => Field.JoinDate, Entity.Policies => Field.StartDate, _ => Field.ClaimDate }, months ? Grain.Month : Grain.Year)], where),
        ];
        if (months) Array.Reverse(all); // the time first
        return [.. all.Where(q => { try { Schema.Validate(q); return true; } catch (InvalidQuery) { return false; } }).DefaultIfEmpty(new(new Count(of), [], []))];
    }

    // ---------- What leaves ----------
    private static readonly JsonSerializerOptions Compact = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The whole input for a model. There is nothing else, and nothing in it comes from the data.</summary>
    /// <param name="left">How many replies it still has.</param>
    /// <param name="problems">Verity's own words about its last plan.</param>
    public string Input(int? left = null, IReadOnlyList<string>? problems = null) => JsonSerializer.Serialize(new
    {
        question = Parts.Select(p => new { kind = p.Kind, @is = p.Is }), replies_left = left, problems,
    }, Compact);

    /// <summary>Looks once more at the exact text that would leave. Whatever isn't from a closed list closes it, also a field that somebody adds later.</summary>
    public static bool IsClear(string input)
    {
        static bool Only(JsonElement e, params string[] names) => e.EnumerateObject().Select(p => p.Name).ToList() is var found && found.Distinct().Count() == found.Count && found.All(names.Contains);
        try
        {
            var root = JsonElement.Parse(input);
            return Only(root, "question", "replies_left", "problems")
                && root.GetProperty("question").GetArrayLength() is >= 1 and <= MostParts && root.GetProperty("question").EnumerateArray().All(p => Only(p, "kind", "is") && Allowed(new(p.GetProperty("kind").GetString()!, p.GetProperty("is").GetString()!)))
                && (!root.TryGetProperty("replies_left", out var left) || left.GetInt32() is >= 1 and <= AskPlanner.MostReplies)
                && (!root.TryGetProperty("problems", out var problems) || problems.EnumerateArray().All(p => Contract.Known.Contains(p.GetString()!)));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return false; }
    }

    private static readonly string[] Kept = ["not", "without", "active", "expired", "since", "after", "before"]; // they only say something about a limit
    private static readonly FrozenSet<Part> Fixed = Rules.SelectMany(r => r.Parts).Where(p => p is not ("!" or "?" or "date")).Select(p => new Part(p.Split(' ', 2)[0], p.Split(' ', 2)[1]))
        .Where(p => p.Kind != "value" && !(p.Kind == "link" && Kept.Contains(p.Is))).Concat(new[] { "claim_date", "join_date", "start_date", "end_date" }.Select(d => new Part("field", d))).Append(new("compare", "lowest"))
        .Append(new("rank", "highest")).Append(new("rank", "lowest")).Concat(Enumerable.Range(1, AskFilters.MostSides).SelectMany(n => new Part[] { new("filter", $"a{n}"), new("filter", $"t{n}") })).ToFrozenSet();

    /// <summary>A second look, which doesn't trust the rules above. There is no form for a value, a number or a period, so none can leave.</summary>
    public static bool Allowed(Part part) => Fixed.Contains(part);
}
