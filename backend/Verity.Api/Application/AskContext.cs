using System.Collections.Frozen;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Verity.Api.Application.Agent;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary>One group of a result as a model may see it. No value: it is withheld, which is never the same as zero.</summary>
public sealed record SafeCell(string Label, double? Value);

/// <summary>One query that ran, in a form a model may see.</summary>
/// <param name="Id">What an answer refers to, such as r1. Verity fills in the exact number for the person.</param>
/// <param name="Execution">Names this one run of the query.</param>
/// <param name="Read">The query in Verity's own words, with its limits and periods.</param>
/// <param name="Complete">False: at least one group is missing, so nobody can say which one is highest or what the total is.</param>
public sealed record SafeResult(string Id, Guid Execution, string Read, string? Metric, IReadOnlyList<string> Dimensions, bool Complete, IReadOnlyList<SafeCell> Cells);

/// <summary>
/// Not used by the Ask agent any more, except <see cref="Problem"/>, the older check of a question: a model gets an <see cref="AskOutline"/> now, and no result at all. <see cref="AiInput"/>
/// doesn't take a context, so nothing from here can leave. The rules for results stay until the owner decides to remove them.
///
/// They were: everything a model may know about one question in Ask, the question if it passes, and totals about enough people. Built by fixed rules, never by a model.
/// The person still sees their full result: nothing here changes a query or its numbers. What isn't certain to be allowed is withheld.
///
/// It lowers what can be learned about somebody. It doesn't make data anonymous. The rules and their limits are explained in docs/v3/privacy.md.
/// </summary>
public sealed partial class AskContext
{
    public const int LeastPeople = 10; // different customers behind a number. Rows aren't enough: ten claims can all be one person's
    public const double LargestPart = 0.5; // of a total that one customer may have. Above it, the total is nearly that customer's own
    public const int MostResults = 5; // for one question, as in the benchmark plan
    public const int MostCells = 100;
    public const int MostAboutPerson = 2; // of region, age, gender and join date at once, wherever they are used

    /// <summary>What each field can say about somebody. A field without an entry can't be used, so a new one is closed until somebody decides.</summary>
    private static readonly FrozenDictionary<Field, bool> AboutPerson = new Dictionary<Field, bool>
    {
        // Known to neighbours and colleagues, so a few of them together can point to one person.
        [Field.Region] = true, [Field.AgeGroup] = true, [Field.Age] = true, [Field.Gender] = true, [Field.JoinDate] = true,
        // Not known outside, but private: what kind of insurance somebody has, what they pay, and what happened. Sent only for enough people.
        [Field.Type] = false, [Field.Status] = false, [Field.Premium] = false, [Field.Amount] = false,
        [Field.StartDate] = false, [Field.EndDate] = false, [Field.ClaimDate] = false,
    }.ToFrozenDictionary();

    private sealed record Seen(string Label, long People, long Records);
    /// <param name="Hides">A group with people in it was withheld.</param>
    private sealed record Sent(AskQuery Query, Entity Counted, List<Seen> Cells, bool Hides);
    private readonly List<Sent> _sent = [];
    private readonly List<SafeResult> _results = [];
    private readonly List<(string Id, CalculationArgs Args, double? Value)> _calculations = [];
    private readonly string _question;
    private readonly DateOnly _today;

    private AskContext(Guid user, string question, DateOnly today) => (User, _question, _today) = (user, question, today);

    /// <summary>Whose data this is. The gateway takes the input only for the same person.</summary>
    public Guid User { get; }
    public IReadOnlyList<SafeResult> Results => _results;
    /// <summary>What was kept from the model and why, for the person. Never sent.</summary>
    public List<string> Withheld { get; } = [];

    /// <summary>No context: the question itself may not leave. <c>Why</c> tells the person, without repeating what they wrote. Ask without AI can still answer it.</summary>
    public static (AskContext? Context, string? Why) Of(Guid user, string question, DateOnly today) =>
        user == Guid.Empty ? throw new ArgumentException("A context belongs to a person.", nameof(user))
        : Problem(question) is { } why ? (null, why) : (new(user, question.Trim(), today), null);

    /// <summary>Null: the question may be sent.</summary>
    public static string? Problem(string question)
    {
        if (question.Trim().Length is < 3 or > AskService.MaxQuestion) return $"Write a question of 3 to {AskService.MaxQuestion} characters.";
        if (AskGate.Problem(question) is { } found) return found;
        if (OnePerson.IsMatch(question)) return "This question wasn’t sent to an AI model. It asks about one person. Ask about a group instead, such as a region or an age group.";
        if (Numbers.Matches(question).Any(m => !Year.IsMatch(m.Value) && decimal.Parse(m.Value, NumberStyles.Number, CultureInfo.InvariantCulture) is var n && (n % 1 != 0 || n > 120 && n % 10 != 0)))
            return "This question wasn’t sent to an AI model. It holds an exact amount, which can point to one record. Use a round number.";
        // Each of them is harmless. Four together describe somebody.
        if (Facts.Count(f => f.IsMatch(question)) > 3) return "This question wasn’t sent to an AI model. It gives too many details at once, which can point to one person. Leave some of them out.";
        return null;
    }

    /// <summary>
    /// Adds what may be sent of one result. Call it for every query the model asked for, also if nothing may be sent: then the model learns that there is something it can't see.
    /// Results are compared with the earlier ones of this question, because the difference between two harmless totals can be one person.
    /// </summary>
    /// <param name="support">The rows of <see cref="AskSql.BuildSupport"/> for the same query.</param>
    /// <param name="closed">Fields whose column in the uploaded file may have held something else: <see cref="Closed"/>.</param>
    public SafeResult Add(AskQuery query, AskRows result, AskRows support, IReadOnlySet<Field> closed)
    {
        var id = Next();
        var why = Refused(query, closed) ?? (result.Truncated || support.Truncated || result.Rows.Count > MostCells ? "it has too many groups" : null);
        List<SafeCell> cells = [];
        List<Seen> seen = [];
        var complete = true;
        if (why is null) (why, cells, seen, complete) = Read(query, result, support);
        var counted = Counted(query);
        if (why is null && _sent.Any(s => s.Counted == counted && (s.Cells.Any(a => seen.Any(b => TooClose(s.Query, a, query, b))) || (s.Hides || !complete) && Fills(s.Query, query)))) why = "together with an earlier result it could show the numbers of a few people";
        if (why is not null) (cells, seen, complete) = ([], [], false);

        var read = Schema.Write(query);
        var safe = why is null || Describable(query, closed) ? read : Undescribed;
        var used = safe == read;
        SafeResult made = new(id, Guid.NewGuid(), safe, used ? result.Columns[query.By.Count].Name : null, used ? [.. query.By.Select(Schema.Name)] : [], complete, cells);
        if (why is not null) Withheld.Add($"{read}: nothing was sent, because {why}.");
        else if (!complete) Withheld.Add($"{read}: some groups weren’t sent, because too few people are behind them, or because they would show such a group.");
        if (seen.Count > 0) _sent.Add(new(query, counted, seen, !complete));
        _results.Add(made);
        return made;
    }

    /// <summary>Results and calculations so far. They share their numbers and their limit.</summary>
    public int Used => _results.Count + _calculations.Count;
    private string Next() => Used < MostResults ? $"r{Used + 1}" : throw new InvalidOperationException($"One question has at most {MostResults} results.");

    /// <summary>Works with the rounded numbers a model already has, so it learns nothing new. The person gets the exact one.</summary>
    internal void Calculate(CalculationArgs sum) => _calculations.Add((Next(), sum, Near(sum.Kind, Contract.Work(Cells(), sum))));

    /// <summary>What a model has seen, by id. A withheld group has no value.</summary>
    internal Dictionary<string, Cell[]> Cells() => _results.Select(r => (r.Id, Cells: r.Cells.Select(c => new Cell(c.Label, c.Value)).ToArray()))
        .Concat(_calculations.Select(c => (c.Id, Cells: new[] { new Cell("", c.Value) }))).ToDictionary(r => r.Id, r => r.Cells);

    private static double? Near(CalculationKind kind, double? value) => value is { } v ? double.Parse(v.ToString(kind == CalculationKind.Difference ? "G3" : "G2", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : null;

    // ---------- Whole queries ----------

    private static IEnumerable<Filter> Filters(AskQuery query) => [.. query.Where, .. query.Measure is Share s ? s.Conditions : [], .. query.Where.OfType<Has>().SelectMany(h => h.Where)];

    /// <summary>Every field a query touches, in whichever part of it.</summary>
    public static IReadOnlySet<Field> FieldsOf(AskQuery query) => query.By.Select(g => g.Field).Concat(query.Measure is Calculation c ? [c.Field] : [])
        .Concat(Filters(query).SelectMany(f => f switch { Is i => [i.Field], Number n => [n.Field], During d => [d.Field], Cover => [Field.StartDate, Field.EndDate], _ => Array.Empty<Field>() })).ToHashSet();

    private string? Refused(AskQuery query, IReadOnlySet<Field> closed)
    {
        var fields = FieldsOf(query);
        if (fields.Any(f => !AboutPerson.ContainsKey(f))) return "nobody has decided yet whether one of its fields may be sent";
        if (fields.Any(closed.Contains)) return "one of its columns may have held something else in the uploaded file";
        if (query.Measure is Calculation { Aggregate: Aggregate.Largest or Aggregate.Smallest }) return "the largest or smallest value belongs to one record";
        if (fields.Where(f => AboutPerson[f]).Select(f => f == Field.Age ? Field.AgeGroup : f).Distinct().Count() > MostAboutPerson) return "it combines too many details about people";
        if (!Describable(query, closed)) return "one of its limits is too exact";
        return null;
    }

    /// <summary>Whether Verity's sentence about the query is right and may be sent. The sentence only knows whole months, and one value for each thing somebody has.</summary>
    private bool Describable(AskQuery query, IReadOnlySet<Field> closed) =>
        Filters(query).All(f => f switch
        {
            Number n => n.Compare != Compare.Exactly && Round(n.Value) && Round(n.To ?? 0) && (n.To is not { } to || to > n.Value),
            During d => (d.From?.Day ?? 1) == 1 && (d.Before?.Day ?? 1) == 1,
            Cover { Expired: true } c => c.From == _today,
            Cover c => c.From == _today && c.Before == _today.AddDays(1) || c.From.Day == 1 && c.Before.Day == 1,
            Has h => h.Where.All(w => w is { Not: false, Values.Count: 1 }),
            _ => true,
        }) && !FieldsOf(query).Any(closed.Contains) && AskGate.Problem(Schema.Write(query)) is null;

    private static bool Round(decimal n) => n % 1 == 0 && (n <= 120 || n % 10 == 0);
    private static Entity Counted(AskQuery query) => query.Measure is Per p ? p.What : query.Measure.Of;

    // ---------- Groups ----------

    private sealed class Row
    {
        public required string[] Labels;
        public double? Value;
        public long People, Records;
        /// <summary>The largest part that one customer has, of the records or of the amount.</summary>
        public double Part;
        public bool Hidden;
    }

    private static (string? Why, List<SafeCell>, List<Seen>, bool Complete) Read(AskQuery query, AskRows result, AskRows support)
    {
        (string?, List<SafeCell>, List<Seen>, bool) No(string why) => (why, [], [], false);
        var by = query.By.Count;
        string Key(IEnumerable<object?> labels) => string.Join(", ", labels);
        if (result.Columns.Count <= by || support.Columns.Count != by + 6 || result.Rows.Concat(support.Rows).Any(r => r.Take(by).Index().Any(l => !Fits(query.By[l.Index], l.Item)))) return No("a group has a name that Verity doesn’t know");
        var behind = support.Rows.ToDictionary(r => Key(r.Take(by)), r => r.Skip(by).Select(v => v as double? ?? 0).ToArray());

        var rows = result.Rows.Select(r =>
        {
            var row = new Row { Labels = [.. r.Take(by).Select(l => (string)l!)], Value = r[by] as double?, Hidden = true };
            if (!behind.TryGetValue(Key(row.Labels), out var s)) return row; // nobody is behind it. That isn't told apart from a few
            (row.People, row.Records, row.Part) = ((long)s[0], (long)s[1], s[4]);
            row.Hidden = row.Value is null || Small(s);
            return row;
        }).ToList();
        bool Small(double[] s) => s[0] < LeastPeople || s[1] < LeastPeople || s[4] > LargestPart
            || query.Measure is Share && (s[2] < LeastPeople || s[3] < LeastPeople) // "all of them" says it about each of them
            || query.Measure is Calculation && s[5] != 0;                          // and so does an average of equal values
        // A small group's place in a ranking says something about it, also when the place is "not among the first".
        if (query.Top is not null && (behind.Values.Any(Small) || rows.Any(r => r.Hidden))) return No("a group in the ranking has too few people behind it");
        // A group that has no row of its own must look like one that has too few people.
        if (by == 2 && query.By.All(g => g.Grain is null))
            foreach (var labels in from a in Possible(query, 0) from b in Possible(query, 1) select new[] { a, b })
                if (!rows.Any(r => r.Labels.SequenceEqual(labels))) rows.Add(new() { Labels = labels, Hidden = true });

        // What is hidden must not follow from the total and the groups beside it.
        for (var again = by > 0; again;)
        {
            again = false;
            foreach (var line in Lines(rows, by))
            {
                var hidden = line.Where(r => r is { Hidden: true, People: > 0 }).ToList();
                if (!Exposed(query, hidden)) continue;
                // Rather one that is next to another hidden group in its other line as well: then fewer have to go.
                if (line.Where(r => !r.Hidden).OrderBy(r => by == 2 && !rows.Any(o => o.Hidden && o.People > 0 && (o.Labels[0] == r.Labels[0]) != (o.Labels[1] == r.Labels[1]) && !line.Contains(o))).ThenBy(r => r.People).FirstOrDefault() is not { } next) continue;
                next.Hidden = again = true;
            }
        }

        var shown = rows.Where(r => !r.Hidden).ToList();
        if (shown.Count == 0) return No($"fewer than {LeastPeople} people, or mostly one of them, are behind each number, or all of them have the same");
        var labelled = query.By.All(g => g.Grain is null); // a period that is named but hidden would say that somebody is in it
        return (null, [.. shown.Select(r => new SafeCell(Key(r.Labels), Rounded(query.Measure, r.Value!.Value))),
                       // at the end and in a fixed order, because their place in a ranking would say how large they are
                       .. labelled ? rows.Where(r => r.Hidden).Select(r => Key(r.Labels)).Order(StringComparer.Ordinal).Select(l => new SafeCell(l, null)) : []],
            [.. shown.Select(r => new Seen(Key(r.Labels), r.People, r.Records))], shown.Count == rows.Count);
    }

    /// <summary>
    /// Whether the hidden groups together, which is what a total less the shown ones would give, are about too few people or mostly about one.
    /// Somebody can be in several periods or types, so there only the largest group says how many different people there are at least.
    /// </summary>
    private static bool Exposed(AskQuery query, List<Row> hidden)
    {
        if (hidden.Count == 0) return false;
        var once = query.By.All(g => Schema.Of(g.Field).Entity == Entity.Customers); // each person is in one group only
        bool Mostly(Func<Row, double> size) => (once ? hidden.Max(r => r.Part * size(r)) : hidden.Sum(r => r.Part * size(r))) > LargestPart * hidden.Sum(size);
        return hidden.Count < 2 || (once ? hidden.Sum(r => r.People) : hidden.Max(r => r.People)) < LeastPeople || hidden.Sum(r => r.Records) < LeastPeople || Mostly(r => r.Records)
            || query.Measure is Calculation { Aggregate: Aggregate.Total } && Mostly(r => r.Value ?? 0)
            || query.Measure is Calculation { Aggregate: Aggregate.Average } && Mostly(r => (r.Value ?? 0) * r.Records);
    }

    private static IEnumerable<IEnumerable<Row>> Lines(List<Row> rows, int by) =>
        by == 1 ? [rows] : [rows, .. rows.GroupBy(r => r.Labels[0]), .. rows.GroupBy(r => r.Labels[1])];

    private static IEnumerable<string> Possible(AskQuery query, int at) => Schema.Of(query.By[at].Field).Values
        .Where(v => query.Where.OfType<Is>().Where(f => f.Field == query.By[at].Field).All(f => f.Values.Contains(v) != f.Not));

    private static bool Fits(Group group, object? label) => label is string text && (group.Grain switch
    {
        null => Schema.Of(group.Field).Values.Contains(text),
        Grain.Year => YearLabel.IsMatch(text),
        Grain.Quarter => QuarterLabel.IsMatch(text),
        _ => MonthLabel.IsMatch(text),
    });

    /// <summary>Whether the difference between two groups of two results may be a few people or a few of their records. Only if one group can lie inside the other: two groups that merely have a similar size say nothing.</summary>
    private static bool TooClose(AskQuery a, Seen x, AskQuery b, Seen y)
    {
        static bool Few(long n) => Math.Abs(n) is > 0 and < LeastPeople;
        return (Few(x.People - y.People) || Few(x.Records - y.Records)) && (Inside(a, x, b, y) || Inside(b, y, a, x));
    }

    /// <summary>Whether everybody in the first group can be in the second one, by its fixed values and periods. Every other limit, such as an age, is taken as "yes".</summary>
    private static bool Inside(AskQuery a, Seen x, AskQuery b, Seen y) => Enum.GetValues<Field>().All(field =>
        (Values(b, y, field) is not { } outer || Values(a, x, field) is { } inner && inner.All(outer.Contains))
        && (Span(b, y, field) is not { } around || Span(a, x, field) is { } span && span.From >= around.From && span.Before <= around.Before));

    /// <summary>
    /// Whether one result could say what the other one withheld: a group kept back to protect a small one beside it could simply be asked for alone, or in parts.
    /// Another number about the same groups can't, and neither can the same groups of other years.
    /// </summary>
    private static bool Fills(AskQuery a, AskQuery b)
    {
        static HashSet<Field> Used(AskQuery q) => q.By.Select(g => g.Field).Concat(FieldsOf(q.Measure is Share ? q : new(new Count(q.Measure.Of), [], q.Where))).Select(f => f == Field.Age ? Field.AgeGroup : f).ToHashSet();
        static string Same(AskQuery q) => Schema.Write(new(q.Measure is Share ? q.Measure : new Count(Entity.Claims), q.By, q.Where));
        return Used(a).Overlaps(Used(b)) && Same(a) != Same(b) && !Apart(a with { By = [] }, new("", 0, 0), b with { By = [] }, new("", 0, 0));
    }

    /// <summary>One field that each record has once, limited to different values or periods. Whatever isn't clearly apart counts as overlapping.</summary>
    private static bool Apart(AskQuery a, Seen x, AskQuery b, Seen y)
    {
        var counted = Counted(a);
        foreach (var field in Enum.GetValues<Field>().Where(f => Schema.Of(f).Entity <= counted))
        {
            if (Values(a, x, field) is { } p && Values(b, y, field) is { } q && !p.Intersect(q).Any()) return true;
            if (Span(a, x, field) is { } s && Span(b, y, field) is { } t && (s.Before <= t.From || t.Before <= s.From)) return true;
        }
        return false;
    }

    private static IEnumerable<string>? Values(AskQuery query, Seen cell, Field field)
    {
        if (Schema.Of(field).Kind != FieldKind.Category) return null;
        for (var i = 0; i < query.By.Count; i++) if (query.By[i].Field == field) return [cell.Label.Split(", ")[i]];
        var filters = query.Where.OfType<Is>().Where(f => f.Field == field).ToList();
        return filters.Count == 0 ? null : Schema.Of(field).Values.Where(v => filters.All(f => f.Values.Contains(v) != f.Not));
    }

    private static (DateOnly From, DateOnly Before)? Span(AskQuery query, Seen cell, Field field)
    {
        if (Schema.Of(field).Kind != FieldKind.Date) return null;
        for (var i = 0; i < query.By.Count; i++)
            if (query.By[i].Field == field)
            {
                var label = cell.Label.Split(", ")[i];
                var month = query.By[i].Grain switch { Grain.Year => 1, Grain.Quarter => (label[^1] - '0') * 3 - 2, _ => int.Parse(label[5..], CultureInfo.InvariantCulture) };
                var from = new DateOnly(int.Parse(label[..4], CultureInfo.InvariantCulture), month, 1);
                return (from, from.AddMonths(query.By[i].Grain switch { Grain.Year => 12, Grain.Quarter => 3, _ => 1 }));
            }
        var filters = query.Where.OfType<During>().Where(f => f.Field == field).ToList();
        return filters.Count == 0 ? null : (filters.Max(f => f.From) ?? DateOnly.MinValue, filters.Min(f => f.Before) ?? DateOnly.MaxValue);
    }

    /// <summary>
    /// Near enough to compare groups, and not exact enough to subtract one record. The person gets the exact number, which Verity fills in.
    /// A percentage keeps its distance from 0 and from 100, so that neither "none" nor "all" is said by mistake.
    /// </summary>
    public static double Rounded(Measure measure, double value)
    {
        return measure switch
        {
            Count => Math.Round(value / 5, MidpointRounding.AwayFromZero) * 5,
            Share or Split => value > 50 ? Clean(100 - Digits(100 - value, 2)) : Digits(value, 2),
            _ => Digits(value, 3),
        };
        static double Clean(double v) => double.Parse(v.ToString("G12", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        static double Digits(double v, int digits) => double.Parse(v.ToString($"G{digits}", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    // ---------- Where the values came from ----------

    /// <summary>
    /// The fields that stay closed for this person, because of what a loaded file called the column behind them. The values were made to look like regions when they were
    /// cleaned, so the values can't tell: only the file's own name can. The same rule as for cleaning, whatever a person picked. Without a record of a file, every field is closed.
    /// </summary>
    /// <param name="profiles">For each batch that was or is being loaded, what the worker measured. Null for one without a record.</param>
    public static IReadOnlySet<Field> Closed(IReadOnlyList<JsonElement?> profiles)
    {
        var all = Enum.GetValues<Field>();
        if (profiles.Count == 0 || profiles.Any(p => p is null)) return all.ToHashSet();
        return all.Where(field =>
        {
            var (dataset, column) = (Schema.Plural(Schema.Of(field).Entity), field == Field.AgeGroup ? "age" : Schema.Of(field).Column);
            return profiles.Any(p => !p!.Value.TryGetProperty("datasets", out var datasets) || datasets.TryGetProperty(dataset, out _)
                && DataSummary.PickedNames(p.Value, dataset, column) is var names
                && (names.Length == 0 || names.Any(DataSummary.PersonalName) || Schema.Of(field).Kind == FieldKind.Category && field != Field.AgeGroup && !names.All(n => DataSummary.Supports(column, n))));
        }).ToHashSet();
    }

    // ---------- What leaves ----------

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The whole input for a model. There is nothing else.</summary>
    /// <param name="left">How many replies it still has.</param>
    /// <param name="problems">Verity's own words about its last reply.</param>
    public string Input(int? left = null, IReadOnlyList<string>? problems = null) => JsonSerializer.Serialize(new
    {
        today = _today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        question = _question,
        results = _results.Select(r => new
        {
            id = r.Id, execution = r.Execution, read = r.Read, metric = r.Metric, dimensions = r.Dimensions, rounded = true, complete = r.Complete,
            groups = r.Cells.Select(c => new { label = c.Label, value = c.Value, withheld = c.Value is null ? true : (bool?)null }),
        }),
        calculations = _calculations.Count == 0 ? null : _calculations.Select(c => new { id = c.Id, kind = DataSummary.Named(c.Args.Kind), left = c.Args.Left, right = c.Args.Right, value = c.Value, withheld = c.Value is null ? true : (bool?)null }),
        replies_left = left,
        problems,
    }, Compact);

    private const string Undescribed = "a query that can’t be described here";
    private static readonly FrozenSet<string> Dimensions = Enum.GetValues<Field>().SelectMany(f => Enum.GetValues<Grain>().Select(g => new Group(f, g)).Append(new(f))).Select(Schema.Name).ToFrozenSet();
    private static readonly FrozenSet<string> Labels = Enum.GetValues<Field>().SelectMany(f => Schema.Of(f).Values).ToFrozenSet();

    /// <summary>
    /// A second look at the finished text, which doesn't trust the code above: only these properties, and in them only a question that passes, words Verity knows,
    /// groups from its fixed lists and rounded numbers. False for anything else. Then nothing is sent.
    /// </summary>
    public static bool IsClear(string input)
    {
        static bool Only(JsonElement e, params string[] names) => e.ValueKind == JsonValueKind.Object && e.EnumerateObject().Select(p => p.Name).ToList() is var found && found.Count == found.Distinct().Count() && found.All(names.Contains);
        static bool Label(string label) => label == "" || label.Split(", ") is { Length: <= 2 } parts && parts.All(l => Labels.Contains(l) || YearLabel.IsMatch(l) || QuarterLabel.IsMatch(l) || MonthLabel.IsMatch(l));
        static bool Cell(JsonElement c, bool count) => Only(c, "label", "value", "withheld") && Label(c.GetProperty("label").GetString()!)
            && (c.TryGetProperty("withheld", out var w) ? w.ValueKind == JsonValueKind.True && !c.TryGetProperty("value", out _)
                : c.GetProperty("value").GetDouble() is var v && v >= 0 && (count ? v % 5 == 0 : v.ToString("G3", CultureInfo.InvariantCulture) is var g && double.Parse(g, CultureInfo.InvariantCulture) == v || v is > 50 and < 100));
        static bool Result(JsonElement r)
        {
            if (!Only(r, "id", "execution", "read", "metric", "dimensions", "rounded", "complete", "groups")) return false;
            var read = r.GetProperty("read").GetString()!;
            var metric = r.TryGetProperty("metric", out var m) ? m.GetString() : null;
            return Reference.IsMatch(r.GetProperty("id").GetString()!) && r.GetProperty("execution").TryGetGuid(out _) && r.GetProperty("rounded").GetBoolean()
                && (read == Undescribed ? metric is null && r.GetProperty("groups").GetArrayLength() == 0 : AskGate.Problem(read) is null && metric is not null)
                && (metric is null || Metric.IsMatch(metric) && (metric.Split('_')[0] is not ("largest" or "smallest") || r.GetProperty("groups").GetArrayLength() == 0))
                && r.GetProperty("dimensions").EnumerateArray().All(d => Dimensions.Contains(d.GetString()!))
                && r.GetProperty("groups").GetArrayLength() <= MostCells && r.GetProperty("groups").EnumerateArray().All(c => Cell(c, metric!.StartsWith("number_of_", StringComparison.Ordinal)))
                && (!r.GetProperty("complete").GetBoolean() || r.GetProperty("groups").GetArrayLength() > 0 && r.GetProperty("groups").EnumerateArray().All(c => c.TryGetProperty("value", out _)));
        }
        // Worked out again from the rounded numbers beside it, so an exact one can't come in this way.
        static bool Sums(JsonElement results, JsonElement sums)
        {
            var cells = results.EnumerateArray().ToDictionary(r => r.GetProperty("id").GetString()!, r => r.GetProperty("groups").EnumerateArray().Select(c => new Cell(c.GetProperty("label").GetString()!, c.TryGetProperty("value", out var v) ? v.GetDouble() : null)).ToArray());
            foreach (var s in sums.EnumerateArray())
            {
                if (!Only(s, "id", "kind", "left", "right", "value", "withheld") || !Reference.IsMatch(s.GetProperty("id").GetString()!)) return false;
                var args = new CalculationArgs(Enum.GetValues<CalculationKind>().Single(k => DataSummary.Named(k) == s.GetProperty("kind").GetString()), s.GetProperty("left").GetString()!, s.GetProperty("right").GetString()!);
                if (new[] { args.Left, args.Right! }.Any(r => r.Split('.', 2) is var p && (!cells.ContainsKey(p[0]) || p.Length == 2 && !Label(p[1])))) return false;
                var value = Near(args.Kind, Contract.Work(cells, args));
                if (value != (s.TryGetProperty("value", out var v) ? v.GetDouble() : null) || !cells.TryAdd(s.GetProperty("id").GetString()!, [new("", value)])) return false;
            }
            return cells.Count <= MostResults;
        }
        try
        {
            var root = JsonElement.Parse(input);
            return Only(root, "today", "question", "results", "calculations", "replies_left", "problems") && DateOnly.TryParseExact(root.GetProperty("today").GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                && Problem(root.GetProperty("question").GetString()!) is null
                && root.GetProperty("results").GetArrayLength() <= MostResults && root.GetProperty("results").EnumerateArray().All(Result)
                && (!root.TryGetProperty("calculations", out var sums) || Sums(root.GetProperty("results"), sums))
                && (!root.TryGetProperty("replies_left", out var left) || left.GetInt32() is >= 1 and <= 3)
                && (!root.TryGetProperty("problems", out var problems) || problems.EnumerateArray().All(p => Contract.Known.Contains(p.GetString()!)));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or NullReferenceException) { return false; }
    }

    [GeneratedRegex("^(?:number_of_(?:customers|policies|claims)|(?:policies|claims)_per_(?:customer|policy)|(?:average|total|median|standard_deviation_of|largest|smallest)_(?:premium|claim_amount|customer_age)|(?:share|north|south|east|west|central|female|male|other|health|motor|home|life|paid|approved|pending|rejected|[0-9_+-]{3,5})_percent)\\z")]
    private static partial Regex Metric { get; }
    [GeneratedRegex("^r[1-5]\\z")] private static partial Regex Reference { get; }
    [GeneratedRegex("^(?:19|20)[0-9]{2}\\z")] private static partial Regex YearLabel { get; }
    [GeneratedRegex("^(?:19|20)[0-9]{2}-Q[1-4]\\z")] private static partial Regex QuarterLabel { get; }
    [GeneratedRegex("^(?:19|20)[0-9]{2}-(?:0[1-9]|1[0-2])\\z")] private static partial Regex MonthLabel { get; }
    [GeneratedRegex("^(?:19|20)[0-9]{2}\\z")] private static partial Regex Year { get; }
    [GeneratedRegex(@"[0-9]+(?:,[0-9]{3})*(?:\.[0-9]+)?")] private static partial Regex Numbers { get; }

    // One person: "which customer", "the oldest policyholder", "who is". Not "the customer age" or "customers".
    [GeneratedRegex(@"\b(?:which|what|the|that|this|one|a|my|our)\s+(?:(?!per\b|each\b|every\b|of\b|in\b|for\b|by\b|and\b|or\b)\w+\s+){0,2}(?:customer|person|policyholder|claimant|member|woman|man)\b(?!\s+(?:age|ages|region|regions|gender|type|types|group|groups|id)\b)|\bwho(?:se)?\s+(?:is|was|has|had|made|filed|joined|pays|paid)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnePerson { get; }

    private static readonly Regex[] Facts =
    [
        new(@"\b(?:female|male|women|woman|men|man)\b", Ignore), new(@"\b(?:north|south|east|west|central)\b", Ignore), new(@"\b(?:aged?|ages|years?[\s-]old|olds?|[0-9]{1,2}-[0-9]{1,2})\b", Ignore),
        new(@"\b(?:health|motor|home|life|car|house)\b", Ignore), new(@"\b(?:paid|approved|pending|rejected|declined|denied)\b", Ignore),
        new(@"\b(?:jan|feb|mar|apr|may|june?|july?|aug|sept?|oct|nov|dec|january|february|march|april|august|september|october|november|december)\b|\b(?:19|20)[0-9]{2}-[0-9]{2}\b", Ignore),
        new(@"\b(?:premiums?|amounts?|worth)\b[^?.!]*[0-9]", Ignore),
    ];
    private const RegexOptions Ignore = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
}

/// <summary>
/// The one way from the database into a context: the same query, builder, check and read-only login as Ask, for the person the context belongs to.
/// Only the Ask agent uses it. Ask without AI doesn't.
/// </summary>
public sealed class AskEvidence(AskDb ask, TenantDb db)
{
    /// <summary>Returns the full result, for the person. What a model may see of it is then in the context.</summary>
    public async Task<AskRows> AddAsync(AskContext context, AskQuery query, CancellationToken ct)
    {
        // In this order: loaded rows are never changed or removed, so by the time of the result a group can only have more people than were counted.
        var (count, counted) = AskSql.BuildSupport(query);
        var support = await ask.RunAsync(context.User, SqlCheck.Validate(count), ct, null, counted);
        var (sql, values) = AskSql.Build(query);
        var result = await ask.RunAsync(context.User, SqlCheck.Validate(sql), ct, null, values);
        // Last, so that no file can be loaded in between without being looked at.
        var profiles = await db.RunAsync(context.User, c => c.QueryAsync(
            """
            select (select s.detail from app.run_steps s where s.run_id = v.run_id and s.status = 'profiling' and s.detail ? 'datasets' order by s.id desc limit 1)::text
              from app.loads l join app.reviews v on v.id = l.review_id where l.status in ('loading', 'loaded')
            """, r => r.IsDBNull(0) ? (JsonElement?)null : JsonElement.Parse(r.GetString(0)), ct), ct);
        context.Add(query, result, support, AskContext.Closed(profiles));
        return result;
    }
}
