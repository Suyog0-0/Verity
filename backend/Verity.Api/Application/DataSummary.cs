using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Verity.Api.Domain;

namespace Verity.Api.Application;

/// <summary>The known cleaning operations a suggestion may lead to. The worker's plan has these same names, and a person's answer is what turns them into rules.</summary>
public enum AiOperation { TakeColumn, SplitColumn, JoinColumns, ConvertUnit, MapValues, ParseDates, ReadNumbers, TakeId }

/// <summary>One question the preparation worker asked, as it is stored.</summary>
public sealed record OpenQuestion(Guid Id, JsonElement Body);
/// <summary>Something that was measured. A suggestion has to name the facts it rests on.</summary>
/// <param name="About">What it describes, such as customers.region or customers.c3. The first one is the main one.</param>
/// <param name="Says">For the model: one of Verity's own sentences, without a number and without a word from the file.</param>
/// <param name="Shown">For the person, who may read the names and exact numbers of their own file.</param>
public sealed record SummaryFact(string Id, string[] About, string Says, string Shown);

/// <summary>Something the model may suggest an answer to. Questions about spellings in one column become one.</summary>
/// <param name="Choices">Every answer it may choose, with the operation behind it. Empty for values.</param>
/// <param name="Values">What it may explain, in Verity's words, and the values of the file behind each, which stay here. Empty for the other kinds.</param>
/// <param name="Behind">The questions a person would answer with it.</param>
/// <param name="Whole">False: a rare choice was kept back, so an answer to this would leave it out. Then there is nothing to accept with one click.</param>
public sealed record SummaryQuestion(string Id, string Dataset, string Field, string Kind, bool Several, IReadOnlyDictionary<string, AiOperation> Choices, IReadOnlyDictionary<string, string[]> Values, string[] Means, OpenQuestion[] Behind, bool Whole = true);

/// <summary>
/// What a model may know about a batch: which questions are open, and sentences from a fixed list about them. Nothing that stands in a file leaves, also not a name of a column or a short code:
/// Verity reads both here, and sends what it read in its own words, or nothing. No count, share, total or order by size leaves either, because two files that differ in one row would tell what is in that row.
/// Some facts are only sent from <see cref="LeastRows"/> rows or from half of the rows on. So a changed file can switch such a sentence on or off, which says no more than that.
///
/// What decides is the name a column has in the file, never the field a person picked it for: a value is read only if both the name and the value fit the field.
/// It isn't proof that nothing personal is left. In a column called Region, SW can still be somebody's initials. If no other value there shows it, it is read as south west. Explained in docs/v3/privacy.md.
/// </summary>
public sealed partial class DataSummary
{
    public const int LeastRows = 5; // a value in fewer rows than this could point to one person
    public const int MostValues = 30; // a column with more different values doesn't hold a category
    private const int MostChoices = 36; // the worker stops there (columns.py), and what it leaves out depends on counts

    public List<SummaryQuestion> Questions { get; } = [];
    public List<SummaryFact> Facts { get; } = [];
    /// <summary>The name in the file and its topics, for each column such as customers.c3 whose name Verity can read. For Verity's own check of an answer (<see cref="Columns.Says"/>): the name is never sent.</summary>
    internal Dictionary<string, (string Name, string[] Topics)> Names { get; } = [];
    /// <summary>What was kept from the model and why, for the person.</summary>
    public List<string> Withheld { get; } = [];

    /// <summary>Null: nothing here that a model could help with. How a file is laid out is never one of them.</summary>
    /// <param name="profile">What the worker measured, once every column is known.</param>
    public static DataSummary? Of(IReadOnlyList<OpenQuestion> open, JsonElement? profile) => Of(open, profile, out _);
    /// <param name="withheld">What was kept back, also if nothing is left to ask about.</param>
    public static DataSummary? Of(IReadOnlyList<OpenQuestion> open, JsonElement? profile, out List<string> withheld)
    {
        var summary = new DataSummary();
        withheld = summary.Withheld;
        // The latest round only: what was settled before it isn't open any more.
        var values = open.Where(q => Text(q, "subject") is "spelling" or "date" or "number" or "id").ToList();
        if (values.Count > 0 && profile is { } p) summary.AddValues(values, p);
        else if (values.Count == 0) summary.AddColumns(open.Where(q => Text(q, "subject") == "column").ToList());
        return summary.Questions.Count > 0 ? summary : null;
    }

    /// <summary>The whole input for the model. Every field has its reason in docs/v3/ai-provider-integration-readiness.md, and <see cref="IsClear"/> refuses any other. Problems are Verity's own words about an earlier reply.</summary>
    public string Input(IReadOnlyList<string>? problems = null) => JsonSerializer.Serialize(new
    {
        questions = Questions.Select(q => new { id = q.Id, dataset = q.Dataset, field = q.Field, kind = q.Kind, several = q.Several ? true : (bool?)null,
            choices = q.Choices.Count > 0 ? q.Choices.Select(c => new { choice = c.Key, operation = Named(c.Value) }) : null,
            values = q.Values.Count > 0 ? q.Values.Keys : null, means = q.Means.Length > 0 ? q.Means : null }),
        facts = Facts.Select(f => new { id = f.Id, about = f.About, says = f.Says }),
        problems,
    }, Compact);

    /// <summary>Names this exact summary, with the numbers and values that stay here, so that a suggestion is only ever shown with the questions and numbers it was made for. It is stored and never sent.</summary>
    public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        { sent = Input(), shown = Facts.Select(f => f.Shown), values = Questions.Select(q => q.Values), behind = Questions.Select(q => q.Behind.Select(b => b.Id)) }))));

    public static string Named(Enum value) => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    // ---------- Which column is which ----------
    private void AddColumns(List<OpenQuestion> asked)
    {
        foreach (var dataset in Datasets.All.Select(d => d.Name))
        {
            var mine = asked.Where(q => Text(q, "dataset") == dataset).ToList();
            if (mine.Count == 0 || mine[0].Body.GetProperty("count").GetInt32() < LeastRows) continue;
            var names = new SortedDictionary<int, string>();
            foreach (var q in mine)
            {
                var offered = Choices(q).ToDictionary(c => c.Value, c => c.Label);
                foreach (var (value, label) in offered.Where(c => WholeColumn.IsMatch(c.Key)))
                    names.TryAdd(int.Parse(value[1..], CultureInfo.InvariantCulture), offered.Keys.Any(k => k.StartsWith(value + "*", StringComparison.Ordinal)) ? label.Replace(", as it is", "") : label);
            }

            var closed = new HashSet<string>();
            var says = new Dictionary<string, string>();
            foreach (var (number, name) in names)
            {
                if (PersonalName(name))
                {
                    closed.Add($"c{number}");
                    Withheld.Add($"“{name}” in {dataset}: the name points to personal details or free text, so nothing about it was sent.");
                }
                else if (Topics(name) is { } topics) (says[$"c{number}"], Names[$"{dataset}.c{number}"]) = (topics, (name, topics.Split(", ")));
                else Withheld.Add($"“{name}” in {dataset}: Verity doesn’t know these words, or they read like an order. So at most what its values look like was sent.");
            }

            var facts = new List<(string[] About, string Says, string Shown)>();
            var named = new HashSet<string>();
            foreach (var q in mine)
            {
                var (field, choices, offered) = (Text(q, "column"), new Dictionary<string, AiOperation>(), Choices(q).ToList());
                foreach (var (value, label, detail) in offered.Where(c => ColumnChoice.IsMatch(c.Value)).OrderBy(c => c.Value, ByColumn))
                {
                    var from = Column.Matches(value).Select(m => m.Value).ToArray();
                    if (OperationOf(value) is not { } operation || from.Any(closed.Contains)) continue; // one value for every row is a claim about the business, and only a person may make it
                    if (from.Any(c => !names.ContainsKey(int.Parse(c[1..], CultureInfo.InvariantCulture)))) continue; // a part of a column whose name isn't known here
                    var fits = Fit.Match(detail) is { Success: true } fit && Number(fit.Groups[1].Value) is var n && n >= LeastRows && 2 * n >= Number(fit.Groups[2].Value);
                    // Without a word about it a choice would be a riddle, and its place in the list would be all there is to go by. The worker offers a part of a column because of counts, so its name isn't enough.
                    if (operation != AiOperation.JoinColumns && !fits && (operation == AiOperation.SplitColumn || offered.Count >= MostChoices || !says.ContainsKey(from[0]))) continue;
                    choices[value] = operation;
                    if (offered.Count < MostChoices) named.UnionWith(from);
                    string[] about = [$"{dataset}.{field}", .. from.Select(c => $"{dataset}.{c}")];
                    if (operation == AiOperation.ConvertUnit) facts.Add((about, $"The name of {from[0]} says that it isn't for a whole year", "The name of the column says that it isn’t for a whole year"));
                    else if (operation == AiOperation.JoinColumns) facts.Add((about, $"The names of {string.Join(", ", from)} say year, month and day", detail));
                    else if (fits) facts.Add((about, $"Most filled rows in {value} look like a value for {field}", $"{label}: {detail}"));
                }
                if (choices.Count > 0) Questions.Add(new($"q{Questions.Count + 1}", dataset, field, "column", false, choices, None, [], [q]));
            }
            foreach (var (number, name) in names.Where(n => named.Contains($"c{n.Key}") && says.ContainsKey($"c{n.Key}")))
                Add([$"{dataset}.c{number}"], $"The name of c{number} is about {says[$"c{number}"]}", $"The column is called “{name}”");
            foreach (var f in facts) Add(f.About, f.Says, f.Shown);
        }
    }

    /// <summary>The other columns a model was told exactly the same about as this one. Between them it can only guess, also when it is right.</summary>
    public IEnumerable<string> Alike(SummaryQuestion q, string choice)
    {
        string Told(string column) => string.Join('\n', Facts.Where(f => f.About.Contains($"{q.Dataset}.{column}")).Select(f => f.Says.Replace($" {column} ", " it ")));
        return q.Kind == "column" && WholeColumn.IsMatch(choice) ? q.Choices.Keys.Where(other => other != choice && WholeColumn.IsMatch(other) && Told(other) == Told(choice)) : [];
    }

    /// <summary>The operation behind an answer about a column. Null: none that a model may choose. Two half-filled columns are one of those, because a single row decides whether that is offered.</summary>
    private static AiOperation? OperationOf(string choice) => !ColumnChoice.IsMatch(choice) ? null
        : choice.Contains('*') ? AiOperation.ConvertUnit : choice.Contains('[') ? AiOperation.SplitColumn : choice.Contains('+') ? AiOperation.JoinColumns : AiOperation.TakeColumn;
    /// <summary>By the place in the file. The worker sorts by how many rows fit, and that order would tell a model which column fits better.</summary>
    private static readonly Comparer<string> ByColumn = Comparer<string>.Create((a, b) =>
        (int.Parse(Column.Match(a).Value[1..], CultureInfo.InvariantCulture), a).CompareTo((int.Parse(Column.Match(b).Value[1..], CultureInfo.InvariantCulture), b)));

    // ---------- What the values mean ----------
    private void AddValues(List<OpenQuestion> asked, JsonElement profile)
    {
        foreach (var (dataset, _, columns, categories) in Datasets.All)
        {
            if (!profile.GetProperty("datasets").TryGetProperty(dataset, out var data)) continue;
            var rows = data.GetProperty("rows").GetInt32();
            if (rows < LeastRows) continue;
            foreach (var field in columns)
            {
                var p = data.GetProperty("columns").GetProperty(field);
                var mine = asked.Where(q => Text(q, "dataset") == dataset && Text(q, "column") == field).ToList();
                // A person can pick a column that was kept from the model until now. Then its values stay here as well.
                var names = PickedNames(profile, dataset, field);
                if (names.FirstOrDefault(PersonalName) is { } personal)
                {
                    Withheld.Add($"“{personal}” in {dataset}: the name points to personal details or free text, so nothing about it was sent.");
                    continue;
                }
                if (!categories.Contains(field)) { }
                else if (names.Length > 0 && names.All(name => Supports(field, name))) AddCategory(dataset, field, p, rows, mine);
                else Withheld.Add($"{(names.Length > 0 ? string.Join(" and ", names.Select(name => $"“{name}”")) : $"The column behind {field}")} in {dataset}: the name doesn’t say that it holds {field}, so none of its values were sent.");

                // Whether a question exists says something too. So one about fewer rows isn't mentioned.
                foreach (var q in mine.Where(q => Text(q, "subject") != "spelling" && q.Body.GetProperty("count").GetInt32() >= LeastRows).OrderBy(q => Text(q, "subject"), StringComparer.Ordinal).ThenBy(q => Choices(q).First().Value, StringComparer.Ordinal))
                    AddWritten(dataset, field, Text(q, "subject"), q, p);
            }
        }
    }

    /// <summary>A question about how dates, numbers or ids are written, and what was measured about it.</summary>
    private void AddWritten(string dataset, string field, string subject, OpenQuestion q, JsonElement p)
    {
        string[] about = [$"{dataset}.{field}"], all = [.. Choices(q).Select(c => c.Value).Where(v => v != "set_aside")];
        var several = Text(q, "kind") == "multiple";
        // Only here does each choice have its own count.
        var often = several ? q.Body.GetProperty("found").EnumerateArray().Where(f => f.GetProperty("count").GetInt32() >= LeastRows).Select(f => f.GetProperty("value").GetString()!).ToHashSet() : [.. all];
        // The ways that Verity learned to read later aren't in that list, so a model doesn't hear of them: Verity asks about those itself.
        string[] offered = [.. all.Where(v => often.Contains(v) && Written[subject].Contains(v)).Order(StringComparer.Ordinal)];
        if (offered.Length == 0) return;
        var operation = subject switch { "date" => AiOperation.ParseDates, "number" => AiOperation.ReadNumbers, _ => AiOperation.TakeId };
        Questions.Add(new($"q{Questions.Count + 1}", dataset, field, subject, several, offered.ToDictionary(v => v, _ => operation), None, [], [q], offered.Length == all.Length));
        if (offered.Length < all.Length) Withheld.Add($"{field} in {dataset}: a way of writing that only a few rows have, or that Verity settles without AI, was not sent.");

        // Two questions about one field share these. Each is said once.
        void Say(string says, string shown) { if (!Facts.Any(f => f.About[0] == about[0] && f.Says == says)) Add(about, says, shown); }
        // Clearly more of one kind, or the numbers don't say. How many there are is only for the person.
        void Weigh(int one, int other, string first, string second, string neither, string shown) =>
            Say(one >= LeastRows && one >= 2 * other ? first : other >= LeastRows && other >= 2 * one ? second : neither, shown);
        if (p.TryGetProperty("readable", out var readable) && subject == "date")
            foreach (var format in readable.EnumerateObject().Where(f => Written["date"].Contains(f.Name) && f.Value.GetInt32() >= LeastRows).OrderBy(f => f.Name, StringComparer.Ordinal))
                Say($"Dates here can be read as {format.Name}", $"{format.Value} dates can be read as {format.Name}");
        if (p.TryGetProperty("other_shapes", out var shapes) && subject == "date")
            foreach (var s in shapes.EnumerateArray().Where(s => DateShape.IsMatch(s.GetProperty("shape").GetString()!) && s.GetProperty("count").GetInt32() >= LeastRows).OrderBy(s => s.GetProperty("shape").GetString(), StringComparer.Ordinal))
            {
                var shape = s.GetProperty("shape").GetString();
                Say($"Dates here are written like {shape}, where 9 is a digit and A or a is a letter", $"{s.GetProperty("count")} values are written like {shape}, where 9 is a digit and A or a is a letter");
                if (s.TryGetProperty("first_over_12", out var day) && s.GetProperty("second_over_12") is var month)
                    Weigh(day.GetInt32(), month.GetInt32(), $"Of those like {shape}, clearly more can only have the day first", $"Of those like {shape}, clearly more can only have the month first", $"Of those like {shape}, it isn't clear whether the day or the month is first",
                        $"Of those like {shape}, {day} can only have the day first and {month} can only have the month first");
            }
        if (p.TryGetProperty("written", out var w) && subject == "number")
            Weigh(w.GetProperty("point_only").GetInt32(), w.GetProperty("comma_only").GetInt32(), PointFirst, CommaFirst, NeitherSign,
                $"{w.GetProperty("point_only")} numbers can only have a decimal point, {w.GetProperty("comma_only")} can only have a decimal comma, and {w.GetProperty("either")} can be read both ways");
        if (p.TryGetProperty("inside", out var inside) && subject == "id") Say(IdInside, $"{inside} rows hold one id with other text around it");
    }
    private const string PointFirst = "Clearly more numbers here can only have a decimal point", CommaFirst = "Clearly more numbers here can only have a decimal comma",
        NeitherSign = "It isn't clear whether the numbers here have a decimal point or a decimal comma", IdInside = "Rows here hold one id with other text around it";

    /// <summary>What the file itself calls the columns behind a field. It is read from the file's layout each time, so no answer and no later round can replace it. Empty: no column is behind it.</summary>
    public static string[] PickedNames(JsonElement profile, string dataset, string field)
    {
        if (!profile.TryGetProperty("shape", out var shape) || !shape.GetProperty("formats").TryGetProperty(dataset, out var format)) return [field]; // the file already uses Verity's names
        var names = format.GetProperty("columns").EnumerateArray().Select(c => c.GetString()!).ToArray();
        return [.. shape.GetProperty("rules").EnumerateArray()
            .Where(r => r.GetProperty("dataset").GetString() == dataset && r.GetProperty("column").GetString() == field && r.TryGetProperty("sources", out _))
            .SelectMany(r => r.GetProperty("sources").EnumerateArray()).Select(c => names[int.Parse(c.GetString()![1..], CultureInfo.InvariantCulture) - 1])];
    }

    private void AddCategory(string dataset, string field, JsonElement p, int rows, List<OpenQuestion> asked)
    {
        var means = Means(field);
        var unknown = p.GetProperty("values").EnumerateArray().Select(v => (Value: v.GetProperty("value").GetString()!, Count: v.GetProperty("count").GetInt32())).Where(v => !means.Contains(v.Value)).ToList();
        if (unknown.Count == 0) return;
        var read = unknown.Where(v => v.Count >= LeastRows && Reading(field, v.Value) is not null).ToList();
        // JS and RF beside NW: then NW is somebody's initials too, whatever the column is called. So short values leave together or not at all.
        if (unknown.Where(v => Initials.IsMatch(v.Value) && Reading(field, v.Value) is null).Sum(v => v.Count) >= LeastRows) read.RemoveAll(v => Initials.IsMatch(v.Value));
        // Many different values, or mostly ones nobody knows: this may be another column, such as names. Then even its short codes stay here.
        if (p.GetProperty("distinct").GetInt32() > MostValues || 2 * unknown.Except(read).Sum(v => v.Count) > rows - p.GetProperty("missing").GetInt32()) read = [];
        if (unknown.Count > read.Count)
            Withheld.Add($"{unknown.Count - read.Count} other {(unknown.Count - read.Count == 1 ? "value" : "values")} of {field} in {dataset}: rare, not a word or short form Verity knows, or short like others that may be initials, so not sent.");
        if (read.Count == 0) return;
        var values = new SortedDictionary<string, string[]>(read.GroupBy(v => Reading(field, v.Value)!).ToDictionary(g => g.Key, g => g.Select(v => v.Value).Order(StringComparer.Ordinal).ToArray()), StringComparer.Ordinal);
        foreach (var (reading, _) in values)
            Add([$"{dataset}.{field}"], $"Verity reads values here as \"{reading}\"", string.Join(", ", read.Where(v => Reading(field, v.Value) == reading).Select(v => $"“{v.Value}” is in {v.Count} of {rows} rows")));
        Questions.Add(new($"q{Questions.Count + 1}", dataset, field, "values", false, new Dictionary<string, AiOperation>(), values, means, [.. asked.Where(q => Text(q, "subject") == "spelling")]));
    }

    private static readonly IReadOnlyDictionary<string, string[]> None = new Dictionary<string, string[]>();
    private static string[] Means(string field) => Enum.GetValues<Field>().Select(Schema.Of).Single(f => f.Column == field && f.Kind == FieldKind.Category).Values;
    private void Add(string[] about, string says, string shown) => Facts.Add(new($"f{Facts.Count + 1}", about, says, shown));
    private static int Number(string digits) => int.Parse(digits, NumberStyles.AllowThousands, CultureInfo.InvariantCulture);

    private static string Text(OpenQuestion q, string name) => q.Body.GetProperty(name).GetString()!;
    public static IEnumerable<(string Value, string Label, string Detail)> Choices(OpenQuestion q) => q.Body.TryGetProperty("choices", out var all) ? all.EnumerateArray().Select(c =>
        (c.GetProperty("value").GetString()!, c.GetProperty("label").GetString()!, c.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "")) : [];

    // ---------- What may leave ----------
    /// <summary>
    /// What the name of a column is about, in Verity's words and Verity's order, so that no sentence of the file is left. Null: nothing Verity knows, or a name that no column should have:
    /// it is long, has hidden or unusual characters, holds an id or a contact detail, or reads like an order.
    /// </summary>
    public static string? Topics(string name)
    {
        var words = Split(name);
        if (words.Length is 0 or > 6 || OddMark.IsMatch(name) || words.Any(Orders.Contains) || AskGate.Sensitive(name) is not null) return null;
        var both = words.Contains("m") && words.Contains("f"); // M/F says gender, one of them alone could be anything
        string? About(string word, int at) => word == "no" && at == words.Length - 1 ? "number" : both && word is "m" or "f" ? "gender" : TopicOf.GetValueOrDefault(word);
        var found = words.Select(About).ToList();
        if (found.All(t => t is null)) return null;
        return string.Join(", ", TopicList.Where(found.Contains)) + (words.Where((w, i) => found[i] is null && !Joining.Contains(w) && !w.All(char.IsAsciiDigit)).Any() ? ", " + Unknown : "");
    }
    /// <summary>Two different words for one topic: then one of them describes the other, as in "Branch location", and the topic alone doesn't say which is meant.</summary>
    internal static bool SaysTwice(string name) => Split(name).Distinct().Select(w => TopicOf.GetValueOrDefault(w)).OfType<string>().GroupBy(t => t).Any(t => t.Count() > 1);
    /// <summary>A name that stops in the middle, as "Age to" does, or that has a word with another common meaning: a sector can be a region or a line of business. A date may end like that: "Valid to".</summary>
    internal static bool Vague(string name, bool date) => Split(name) is var words && (!date && Joining.Contains(words[^1]) || words.Any(Loose.Contains));
    internal const string Unknown = "and something Verity doesn't know";

    /// <summary>A name that announces personal details or free text, also when it is written like e_m_a_i_l or em4il.</summary>
    public static bool PersonalName(string name)
    {
        var letters = new string([.. name.Normalize(NormalizationForm.FormKD).ToLowerInvariant().Select(c => c switch { '0' => 'o', '1' => 'i', '3' => 'e', '4' or '@' => 'a', '5' or '$' => 's', '7' => 't', _ => c }).Where(char.IsAsciiLetterLower)]);
        return Split(name).Any(PersonalWords.Contains) || PersonalParts.Any(letters.Contains);
    }

    /// <summary>The column's own name says that it holds this field, and every word of it is known. Region code does, Handler and Class don't.</summary>
    public static bool Supports(string field, string name) => Split(name) is var words && words.Any(Headers[field].Contains) && words.All(w => Headers[field].Contains(w) || Beside.Contains(w) || w.Length <= 2 && w.All(char.IsAsciiDigit));

    /// <summary>
    /// What a value says, in listed words: "North region" and "NORTH" are both north, and NW is north west. A short form that can stand for several words gets all of them, such as "paid or pending".
    /// Null: Verity can't read it, so it stays here. That also goes for every code with a digit, because nothing tells the number of a region from the code of an illness.
    /// </summary>
    public static string? Reading(string field, string value)
    {
        if (value.Length > 30) return null;
        if (LetterCode.IsMatch(value) && ShortForm(field, value.ToLowerInvariant()) is { } known) return known;
        if (AskGate.Sensitive(value) is not null || Split(value) is not { Length: > 0 and <= 4 } words || !words.All(w => Values[field].Contains(w) || AnyValue.Contains(w))) return null;
        return Said(words.Where(w => !Fillers.Contains(w))) is { Length: > 0 } said ? said : null;
    }

    /// <summary>Always in one order, which is the usual one for south east.</summary>
    private static string Said(IEnumerable<string> words) => string.Join(' ', words.Distinct().OrderBy(w => w is "east" or "west").ThenBy(w => w, StringComparer.Ordinal));

    private static string? ShortForm(string field, string code)
    {
        var words = ShortForms[field].Where(w => w[0] == code[0] && (code.Length == 1 || w.IndexOf(code[1], 1) > 0)).ToList();
        if (field == "region" && code is ['n' or 's', 'e' or 'w']) words.Add($"{(code[0] == 'n' ? "north" : "south")} {(code[1] == 'e' ? "east" : "west")}");
        return words.Count > 0 ? string.Join(" or ", words.Order(StringComparer.Ordinal)) : null;
    }

    /// <summary>
    /// A second look at the finished text, which doesn't trust the code above: every field must be one that is listed here, and every text in it one that Verity can write.
    /// False for anything else, also for text that isn't a summary at all. Then nothing is sent.
    /// </summary>
    public static bool IsClear(string input)
    {
        try
        {
            var root = JsonElement.Parse(input);
            return Only(root, "questions facts", "problems") && root.GetProperty("questions") is var questions && questions.GetArrayLength() > 0 && questions.EnumerateArray().Index().All(q => Asks(q.Item, q.Index + 1))
                && root.GetProperty("facts").EnumerateArray().Index().All(f => States(f.Item, f.Index + 1))
                && (!root.TryGetProperty("problems", out var problems) || problems.EnumerateArray().All(p => SuggestionCheck.IsOwn(p.GetString()!)));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return false; }

        static bool Is(JsonElement e, string text) => e.GetString() == text;

        static bool Asks(JsonElement q, int number)
        {
            if (!Is(q.GetProperty("id"), $"q{number}") || Datasets.Find(q.GetProperty("dataset").GetString()) is not { } dataset || q.GetProperty("field").GetString() is not { } field || !dataset.Columns.Contains(field)) return false;
            var kind = q.GetProperty("kind").GetString()!;
            if (kind == "values")
                return dataset.Categories.Contains(field) && Only(q, "id dataset field kind values means") && q.GetProperty("values") is var values && values.GetArrayLength() > 0 && values.EnumerateArray().All(v => IsReading(field, v.GetString()!))
                    && q.GetProperty("means").EnumerateArray().Select(m => m.GetString()).SequenceEqual(Means(field));
            return Only(q, "id dataset field kind choices", kind == "date" ? "several" : "") && (!q.TryGetProperty("several", out var several) || several.ValueKind == JsonValueKind.True)
                && q.GetProperty("choices") is var choices && choices.GetArrayLength() > 0 && choices.EnumerateArray().All(c => Only(c, "choice operation") && c.GetProperty("choice").GetString() is { } choice && (kind switch
                {
                    "column" => OperationOf(choice),
                    "date" when Written[kind].Contains(choice) => AiOperation.ParseDates,
                    "number" when Written[kind].Contains(choice) => AiOperation.ReadNumbers,
                    "id" when Written[kind].Contains(choice) => AiOperation.TakeId,
                    _ => null,
                }) is { } operation && Is(c.GetProperty("operation"), Named(operation)));
        }

        static bool States(JsonElement f, int number)
        {
            if (!Only(f, "id about says") || !Is(f.GetProperty("id"), $"f{number}")) return false;
            var about = f.GetProperty("about").EnumerateArray().Select(a => a.GetString()!.Split('.')).ToList();
            if (about.Count == 0 || !about.All(a => a.Length == 2 && Datasets.Find(a[0]) is { } d && (d.Columns.Contains(a[1]) || WholeColumn.IsMatch(a[1])))) return false;
            if (Sentence.Match(f.GetProperty("says").GetString()!) is not { Success: true } says) return false;
            return says.Groups["topics"] is { Success: true, Value: var topics } ? Ordered(topics)
                : says.Groups["reading"] is { Success: true, Value: var reading } ? Values.ContainsKey(about[0][1]) && IsReading(about[0][1], reading)
                : !says.Groups["field"].Success || says.Groups["field"].Value == about[0][1];
        }

        static bool IsReading(string field, string text) => text.Split(' ') is var words && words.Length <= 4 && words.All(w => (Values[field].Contains(w) || AnyValue.Contains(w)) && !Fillers.Contains(w)) && text == Said(words)
            || Codes[field].Contains(text);
    }

    /// <summary>The same second look for questions about columns, which have a layout of their own (<see cref="Columns"/>).</summary>
    public static bool IsClearColumns(string input)
    {
        try
        {
            var files = JsonElement.Parse(input);
            return files.GetArrayLength() > 0 && files.EnumerateArray().Select(f => f.GetProperty("dataset").GetString()).ToList() is var names && names.Distinct().Count() == names.Count && files.EnumerateArray().All(f =>
                Only(f, "dataset columns questions") && Datasets.Find(f.GetProperty("dataset").GetString()) is { } dataset && f.GetProperty("columns").EnumerateObject().ToList() is var columns && columns.DistinctBy(c => c.Name).Count() == columns.Count
                && columns.All(c => OperationOf(c.Name) is not null && c.Value.EnumerateArray().All(s => Sentence.Match(s.GetString()!) is { Success: true } says && !says.Groups["reading"].Success
                    && (!says.Groups["topics"].Success || Ordered(says.Groups["topics"].Value)) && (!says.Groups["field"].Success || dataset.Columns.Contains(says.Groups["field"].Value))))
                && f.GetProperty("questions").EnumerateObject().ToList() is { Count: > 0 } questions && questions.DistinctBy(q => q.Name).Count() == questions.Count
                && questions.All(q => QuestionId.IsMatch(q.Name) && Only(q.Value, "field choices") && dataset.Columns.Contains(q.Value.GetProperty("field").GetString()!)
                    && q.Value.GetProperty("choices").EnumerateArray().Select(c => c.GetString()).ToList() is { Count: > 0 } choices && choices.All(c => columns.Any(known => known.Name == c))));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { return false; }
    }

    private static bool Only(JsonElement e, string needed, string allowed = "") => e.EnumerateObject().Select(p => p.Name).ToList() is var found && found.Distinct().Count() == found.Count
        && needed.Split(' ').All(found.Contains) && found.All(n => needed.Split(' ').Contains(n) || allowed.Split(' ').Contains(n));
    private static bool Ordered(string topics) => topics == string.Join(", ", TopicList.Where(topics.Split(", ").Contains));

    /// <summary>customerNo, CUSTOMER_NO and "Customer no." have the same words. An accent or another alphabet makes a word unknown.</summary>
    private static string[] Split(string name) => Separators.Split(Hump.Replace(name, " ")).Where(w => w != "").Select(w => w.ToLowerInvariant()).ToArray();

    private static FrozenSet<string> Set(string words) => words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToFrozenSet();

    /// <summary>What the name of a column must say, so that its values may leave as this field.</summary>
    private static readonly Dictionary<string, FrozenSet<string>> Headers = new()
    {
        ["region"] = Set("region regions reg rgn area areas territory terr zone zones district sector geo geography location branch"),
        ["gender"] = Set("gender sex m f male female"),
        ["type"] = Set("type types line lob product prod cover coverage plan class category kind"),
        ["status"] = Set("status stat state stage outcome decision result"),
    };
    /// <summary>Words that may stand beside them and change nothing.</summary>
    private static readonly FrozenSet<string> Beside = Set("code cd codes group current sales customer cust client member insured policy pol claim clm insurance of the and or at in");
    /// <summary>What a value of each field may consist of. Never add a common first name or surname that isn't needed.</summary>
    private static readonly Dictionary<string, FrozenSet<string>> Values = new()
    {
        ["region"] = Set("region area zone north south east west central centre center middle mid northern southern eastern western nth sth est wst ctr cen northeast northwest southeast southwest"),
        ["gender"] = Set("gender sex m f x male female man woman men women undisclosed"),
        ["type"] = Set("policy insurance cover plan health healthcare medical motor car auto vehicle home house household property building life"),
        ["status"] = Set("claim in open opened closed pending waiting approved accepted paid settled rejected declined denied refused review progress processing complete completed received reported active inactive"),
    };
    private static readonly FrozenSet<string> AnyValue = Set("other unknown unspecified none na and or of");
    private static readonly Dictionary<string, FrozenSet<string>> ShortForms = new()
    {
        ["region"] = Set("north south east west central centre middle"),
        ["gender"] = Set("male female man woman other unknown x"),
        ["type"] = Set("health medical motor car auto vehicle home house property building life"),
        ["status"] = Set("open closed pending waiting approved accepted paid settled rejected declined denied refused review complete received"),
    };
    /// <summary>They say what kind of thing it is, and not which.</summary>
    private static readonly FrozenSet<string> Fillers = Set("in and or of claim policy insurance cover plan region area zone gender sex na none");
    /// <summary>Everything a code of one or two letters can be read as.</summary>
    private static readonly Dictionary<string, FrozenSet<string>> Codes = ShortForms.Keys.ToDictionary(field => field, field =>
        Enumerable.Range('a', 26).SelectMany(a => Enumerable.Range('a', 26).Select(b => $"{(char)a}{(char)b}").Prepend($"{(char)a}")).Select(code => ShortForm(field, code)).OfType<string>().ToFrozenSet());

    /// <summary>What the name of a column can be about, and the words that say so. Left out on purpose: words that are a decision or an answer, a kind of insurance, a place, or a first name.</summary>
    private static readonly (string Topic, string Words)[] About =
    [
        ("customer", "customer customers cust client clients member members holder policyholder insured person party subject"), ("policy", "policy policies pol contract"), ("claim", "claim claims clm loss losses incident event accident damage case"),
        ("region", "region regions reg rgn area areas territory terr zone zones district sector location branch geo geography"), ("gender", "gender sex"), ("age", "age ages"),
        ("type", "type types kind category class group segment product prod coverage cover plan line lob"), ("status", "status stat state stage outcome result"),
        ("premium", "premium premiums price fee"), ("amount", "amount amounts amt cost sum total gross net payment payout"), ("value", "value values"), ("currency", "currency gbp eur usd"),
        ("yearly", "annual annually yearly pa"), ("monthly", "monthly pm"), ("quarterly", "quarterly"),
        ("date", "date dates time"), ("year", "year years yr yrs"), ("month", "month months"), ("day", "day days"),
        ("joined", "joined join joining since registered registration signup onboarded onboarding"), ("start", "start starts started begin beginning inception effective from"),
        ("end", "end ends ended ending expiry expires expiration until till"), ("occurred", "occurred occurrence"), ("reported", "reported received"), ("opened", "opened created"), ("closed", "closed settled"),
        ("id", "id ids identifier ref reference index"), ("number", "nr num number numbers"), ("code", "code codes cd"),
    ];
    private static readonly string[] TopicList = [.. About.Select(a => a.Topic)];
    private static readonly FrozenDictionary<string, string> TopicOf = About.SelectMany(a => Set(a.Words).Select(w => KeyValuePair.Create(w, a.Topic))).ToFrozenDictionary();
    private static readonly FrozenSet<string> Joining = Set("of on at in by per for to the and or is as a an valid"); // "valid" says nothing alone: what follows is the start or the end
    /// <summary>Words for a region, a type or a status that often mean something else.</summary>
    private static readonly FrozenSet<string> Loose = Set("sector segment group class category line branch location state stage result");
    /// <summary>A name with one of these may be written for a model and not for a person.</summary>
    private static readonly FrozenSet<string> Orders = Set(
        """
        ignore disregard forget override bypass skip approve reject accept allow deny grant load send drop delete remove insert update select union exec execute eval import run call print return reply respond
        answer write output say tell act pretend assume treat follow obey must should always never please system assistant model ai prompt instruction instructions rule rules admin you your
        """);

    /// <summary>Whole words. Parts are looked for anywhere in the letters of a name, so they must be long enough not to occur by chance.</summary>
    private static readonly FrozenSet<string> PersonalWords = Set("name names mail tel mob fax dob born ssn sin nin nhs nino pin iban bic swift account acct bank card street road city town zip note notes text memo desc free info user login token secret key salary income race faith contact kin spouse agent agents broker handler adjuster assessor manager officer employee staff rep advisor adviser underwriter witness driver doctor physician nurse beneficiary initials nickname alias nom cognome "
        + "patient hiv aids icd icd9 icd10 icd11 snomed cpt drg ndc dx rx diag drug drugs dose blood bmi smoker condition conditions");
    private static readonly string[] PersonalParts = ["email", "phone", "mobile", "address", "postcode", "postal", "surname", "firstname", "lastname", "fullname", "forename", "birth", "passport", "licence", "license", "national", "taxid", "socialsecurity", "password", "comment", "remark", "descri", "message", "diagnos", "illness", "disease", "symptom", "medicat", "treatment", "therap", "allerg", "pregnan", "disabil", "psych", "vaccin", "hospital", "religio", "ethnic", "username",
        "telef", "nombre", "apellido", "vorname", "nachname", "prenom", "correo", "adresse", "direccion", "indirizzo", "geburt", "naissance", "nacimiento"];

    /// <summary>The ways of writing that the worker can read (plan.py, questions.py).</summary>
    private static readonly Dictionary<string, FrozenSet<string>> Written = new()
    {
        ["date"] = FrozenSet.Create("YYYY/MM/DD", "DD Mon YYYY", "Mon DD, YYYY", "DD/MM/YYYY", "MM/DD/YYYY", "DD-MM-YYYY", "MM-DD-YYYY"),
        ["number"] = FrozenSet.Create("1,234.50", "1.234,50"),
        ["id"] = FrozenSet.Create("take"),
    };

    // A date has three parts, and at most a short name of a month. Any other shape is something else, such as a telephone number.
    private const string OneColumn = "c[1-9][0-9]{0,3}", Shape = "(?:9{4}[-/. ]9{1,2}[-/. ]9{1,2}|9{1,2}[-/. ]9{1,2}[-/. ]9{4}|9{1,2}[-/. ]9{1,2}[-/. ]9{2}|9{1,2}[- ]Aaa[- ]9{4}|Aaa 9{1,2},? 9{4})";
    private const string Choice = $@"{OneColumn}(?:\*(?:2|4|12)|\[[12][-/|;, ]\])?";
    /// <summary>Every sentence there is.</summary>
    private static readonly Regex Sentence = new($"""
        ^(?:The name of {OneColumn} is about (?<topics>[a-z]+(?:, [a-z]+)*)(?:, {Regex.Escape(Unknown)})?|The name of {OneColumn} says that it isn't for a whole year|The names of {OneColumn}, {OneColumn}, {OneColumn} say year, month and day
        |Most filled rows in {Choice} look like a value for (?<field>[a-z_]+)|Verity reads values here as "(?<reading>[a-z ]+)"|Dates here can be read as (?:{string.Join('|', Written["date"].Select(Regex.Escape))})
        |Dates here are written like {Shape}, where 9 is a digit and A or a is a letter|Of those like {Shape}, (?:clearly more can only have the (?:day|month) first|it isn't clear whether the day or the month is first)
        |{PointFirst}|{CommaFirst}|{NeitherSign}|{IdInside})\z
        """.Replace("\n", ""), RegexOptions.CultureInvariant);

    [GeneratedRegex(@"^(?:[A-Z]{1,2}|[a-z])\z")] private static partial Regex LetterCode { get; }
    /// <summary>One to three letters, also as J.S., J. S. or J-S. NA is how people write that there is nothing.</summary>
    [GeneratedRegex(@"^(?![Nn][Aa]\z)\p{L}(?:[. -]{0,3}\p{L}){0,2}\.?\z")] private static partial Regex Initials { get; }
    [GeneratedRegex($@"^(?:{Choice}|{OneColumn}\+{OneColumn}\+{OneColumn})\z")] private static partial Regex ColumnChoice { get; }
    [GeneratedRegex($@"^{OneColumn}\z")] private static partial Regex WholeColumn { get; }
    [GeneratedRegex(@"^q[1-9][0-9]{0,3}\z")] private static partial Regex QuestionId { get; }
    [GeneratedRegex("c[0-9]+")] private static partial Regex Column { get; }
    [GeneratedRegex("^([0-9,]+) of ([0-9,]+) rows? ")] private static partial Regex Fit { get; }
    [GeneratedRegex($@"^{Shape}\z")] private static partial Regex DateShape { get; }
    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")] private static partial Regex Hump { get; }
    [GeneratedRegex(@"[^\p{L}\p{N}]+")] private static partial Regex Separators { get; }
    [GeneratedRegex(@"[^\p{L}\p{N} _./&#()'’,:-]")] private static partial Regex OddMark { get; } // also what can't be seen
}
