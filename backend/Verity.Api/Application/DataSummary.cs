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
/// <param name="Says">For the model: Verity's own words, counts, and names or codes that passed the filter.</param>
/// <param name="Shown">For the person, who may read the names in their own file.</param>
public sealed record SummaryFact(string Id, string[] About, string Says, string Shown);

/// <summary>Something the model may suggest an answer to. Questions about spellings in one column become one.</summary>
/// <param name="Choices">Every answer it may choose, with the operation behind it. Empty for values.</param>
/// <param name="Values">The values it may explain. Empty for the other kinds.</param>
/// <param name="Behind">The questions a person would answer with it.</param>
public sealed record SummaryQuestion(string Id, string Dataset, string Field, string Kind, bool Several, IReadOnlyDictionary<string, AiOperation> Choices, string[] Values, string[] Means, OpenQuestion[] Behind);

/// <summary>
/// What a model may know about a batch: counts, shapes, and names and codes made of words Verity knows. It works the other way round from a search
/// for personal details: only what is on a list gets in, so what nobody recognised stays out. No row, id, date, amount, free text or smallest or
/// largest value is ever part of it, and no count of fewer than 5.
///
/// What decides is the name a column has in the file, never the field a person picked it for: a value goes out only if both the name and the value fit the field.
/// It isn't proof that nothing personal is left. In a column called Region, SW can still be somebody's initials. Explained in docs/v3/privacy.md.
/// </summary>
public sealed partial class DataSummary
{
    public const int LeastRows = 5; // a value in fewer rows than this could point to one person
    public const int MostValues = 30; // a column with more different values doesn't hold a category

    private readonly Dictionary<string, int> _rows = [];
    public List<SummaryQuestion> Questions { get; } = [];
    public List<SummaryFact> Facts { get; } = [];
    /// <summary>What was kept from the model and why, for the person.</summary>
    public List<string> Withheld { get; } = [];

    /// <summary>Null: nothing here that a model could help with. How a file is laid out is never one of them.</summary>
    /// <param name="profile">What the worker measured, once every column is known.</param>
    public static DataSummary? Of(IReadOnlyList<OpenQuestion> open, JsonElement? profile)
    {
        var summary = new DataSummary();
        // The latest round only: what was settled before it isn't open any more.
        var values = open.Where(q => Text(q, "subject") is "spelling" or "date" or "number" or "id").ToList();
        if (values.Count > 0 && profile is { } p) summary.AddValues(values, p);
        else if (values.Count == 0) summary.AddColumns(open.Where(q => Text(q, "subject") == "column").ToList());
        return summary.Questions.Count > 0 ? summary : null;
    }

    /// <summary>The whole input for the model. Problems are Verity's own words about an earlier reply.</summary>
    public string Input(IReadOnlyList<string>? problems = null) => JsonSerializer.Serialize(new
    {
        datasets = _rows.Select(r => new { dataset = r.Key, rows = r.Value }), // never fewer than LeastRows
        questions = Questions.Select(q => new { id = q.Id, dataset = q.Dataset, field = q.Field, kind = q.Kind, several = q.Several ? true : (bool?)null,
            choices = q.Choices.Count > 0 ? q.Choices.Select(c => new { choice = c.Key, operation = Named(c.Value) }) : null,
            values = q.Values.Length > 0 ? q.Values : null, means = q.Means.Length > 0 ? q.Means : null }),
        facts = Facts.Select(f => new { id = f.Id, about = f.About, says = f.Says }),
        problems,
    }, Compact);

    /// <summary>Names this exact summary, so that a suggestion is only ever shown with the questions and numbers it was made for.</summary>
    public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Input())));

    public static string Named(Enum value) => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    // ---------- Which column is which ----------
    private void AddColumns(List<OpenQuestion> asked)
    {
        foreach (var dataset in Datasets.All.Select(d => d.Name))
        {
            var mine = asked.Where(q => Text(q, "dataset") == dataset).ToList();
            if (mine.Count == 0 || mine[0].Body.GetProperty("count").GetInt32() is var rows && rows < LeastRows) continue;
            _rows[dataset] = rows;
            var names = new SortedDictionary<int, string>();
            foreach (var q in mine)
            {
                var offered = Choices(q).ToDictionary(c => c.Value, c => c.Label);
                foreach (var (value, label) in offered.Where(c => WholeColumn.IsMatch(c.Key)))
                    names.TryAdd(int.Parse(value[1..], CultureInfo.InvariantCulture), offered.Keys.Any(k => k.StartsWith(value + "*", StringComparison.Ordinal)) ? label.Replace(", as it is", "") : label);
            }

            var closed = new HashSet<string>();
            foreach (var (number, name) in names)
            {
                var column = $"c{number}";
                if (PersonalName(name))
                {
                    closed.Add(column);
                    Withheld.Add($"“{name}” in {dataset}: the name points to personal details or free text, so nothing about it was sent.");
                }
                else if (KnownWords(name) is { } known) Add([$"{dataset}.{column}"], $"Column {column} is called \"{known}\"", $"The column is called “{name}”");
                else Withheld.Add($"“{name}” in {dataset}: Verity doesn’t know these words, so only what its values look like was sent.");
            }

            foreach (var q in mine)
            {
                var (field, choices) = (Text(q, "column"), new Dictionary<string, AiOperation>());
                foreach (var (value, label, detail) in Choices(q))
                {
                    var from = Column.Matches(value).Select(m => m.Value).ToArray();
                    if (value.StartsWith('=') || from.Length == 0 || from.Any(closed.Contains)) continue; // one value for every row is a claim about the business, and only a person may make it
                    if (from.Any(c => !names.ContainsKey(int.Parse(c[1..], CultureInfo.InvariantCulture)))) continue; // a part of a column whose name isn't known here
                    var operation = choices[value] = value.Contains('*') ? AiOperation.ConvertUnit : value.Contains('[') ? AiOperation.SplitColumn : from.Length > 1 ? AiOperation.JoinColumns : AiOperation.TakeColumn;
                    string[] about = [$"{dataset}.{field}", .. from.Select(c => $"{dataset}.{c}")];
                    if (operation == AiOperation.ConvertUnit) Add(about, $"The name of {from[0]} says that it isn't for a whole year", "The name of the column says that it isn’t for a whole year");
                    else if (operation == AiOperation.JoinColumns) Add(about, value.Contains('|') ? $"No row fills more than one of {string.Join(", ", from)}, and their names mean the same" : $"The names of {string.Join(", ", from)} say year, month and day", detail);
                    else if (Fit.Match(detail) is { Success: true } fit && fit.Groups[1].Value != "0")
                        Add(about, $"{Of(Number(fit.Groups[1].Value), Number(fit.Groups[2].Value))} filled rows in {(operation == AiOperation.SplitColumn ? $"part {value[from[0].Length..]} of {from[0]}" : from[0])} look like a value for {field}", $"{label}: {detail}");
                }
                if (choices.Count > 0) Questions.Add(new($"q{Questions.Count + 1}", dataset, field, "column", false, choices, [], [], [q]));
            }
        }
    }

    // ---------- What the values mean ----------
    private void AddValues(List<OpenQuestion> asked, JsonElement profile)
    {
        var closed = new HashSet<string>();
        foreach (var (dataset, _, columns, categories) in Datasets.All)
        {
            if (!profile.GetProperty("datasets").TryGetProperty(dataset, out var data)) continue;
            var rows = data.GetProperty("rows").GetInt32();
            if (rows < LeastRows) { closed.UnionWith(columns.Select(c => $"{dataset}.{c}")); continue; }
            _rows[dataset] = rows;
            foreach (var field in columns)
            {
                var p = data.GetProperty("columns").GetProperty(field);
                var mine = asked.Where(q => Text(q, "dataset") == dataset && Text(q, "column") == field).ToList();
                string[] about = [$"{dataset}.{field}"];
                // A person can pick a column that was kept from the model until now. Then its values stay here as well.
                var names = PickedNames(profile, dataset, field);
                if (names.FirstOrDefault(PersonalName) is { } personal)
                {
                    closed.Add(about[0]);
                    Withheld.Add($"“{personal}” in {dataset}: the name points to personal details or free text, so nothing about it was sent.");
                    continue;
                }
                foreach (var (problem, says) in Problems)
                    if (p.GetProperty("problems").TryGetProperty(problem, out var n))
                        Add(about, problem == "unknown_category" ? $"At least one row {says}" : $"{Of(n.GetInt32(), rows)} rows {says}", $"{n} of {rows} rows {says.Replace("holds", "hold")}"); // the exact number, less the values below, would tell how many are rare
                if (!categories.Contains(field)) { }
                else if (names.Length > 0 && names.All(name => Supports(field, name))) AddCategory(dataset, field, p, rows, mine);
                else Withheld.Add($"{(names.Length > 0 ? string.Join(" and ", names.Select(name => $"“{name}”")) : $"The column behind {field}")} in {dataset}: the name doesn’t say that it holds {field}, so none of its values were sent.");

                foreach (var q in mine.Where(q => Text(q, "subject") != "spelling"))
                {
                    var (subject, offered) = (Text(q, "subject"), Choices(q).Select(c => c.Value).Where(v => v != "set_aside").ToArray());
                    var operation = subject switch { "date" => AiOperation.ParseDates, "number" => AiOperation.ReadNumbers, _ => AiOperation.TakeId };
                    Questions.Add(new($"q{Questions.Count + 1}", dataset, field, subject, Text(q, "kind") == "multiple", offered.ToDictionary(v => v, _ => operation), [], [], [q]));
                }
                if (p.TryGetProperty("readable", out var readable) && mine.Count > 0)
                    foreach (var format in readable.EnumerateObject().Where(f => DateFormat.IsMatch(f.Name))) Count(about, n => $"{n(format.Value.GetInt32())} dates can be read as {format.Name}");
                if (p.TryGetProperty("other_shapes", out var shapes))
                    foreach (var s in shapes.EnumerateArray().Where(s => DateShape.IsMatch(s.GetProperty("shape").GetString()!)).Take(6))
                    {
                        var shape = s.GetProperty("shape").GetString();
                        Count(about, n => $"{n(s.GetProperty("count").GetInt32())} values are written like {shape}, where 9 is a digit and A or a is a letter");
                        if (s.TryGetProperty("first_over_12", out var first)) Count(about, n => $"Of those like {shape}, {n(first.GetInt32())} can only have the day first and {n(s.GetProperty("second_over_12").GetInt32())} can only have the month first");
                    }
                if (p.TryGetProperty("written", out var w))
                    Count(about, n => $"{n(w.GetProperty("point_only").GetInt32())} numbers can only have a decimal point, {n(w.GetProperty("comma_only").GetInt32())} can only have a decimal comma, and {n(w.GetProperty("either").GetInt32())} can be read both ways");
                if (p.TryGetProperty("inside", out var inside)) Count(about, n => $"{n(inside.GetInt32())} rows hold one id with other text around it");
            }
        }
        foreach (var s in profile.TryGetProperty("suspicious", out var odd) ? odd.EnumerateArray().Where(s => Suspicious.Contains(s.GetProperty("what").GetString()!)) : [])
            if ($"{s.GetProperty("dataset").GetString()}.{s.GetProperty("column").GetString()}" is var column && !closed.Contains(column))
                Count([column], n => $"{n(s.GetProperty("count").GetInt32())} rows: {s.GetProperty("what").GetString()}");
    }

    /// <summary>What the file itself calls the columns behind a field. It is read from the file's layout each time, so no answer and no later round can replace it. Empty: no column is behind it.</summary>
    private static string[] PickedNames(JsonElement profile, string dataset, string field)
    {
        if (!profile.TryGetProperty("shape", out var shape) || !shape.GetProperty("formats").TryGetProperty(dataset, out var format)) return [field]; // the file already uses Verity's names
        var names = format.GetProperty("columns").EnumerateArray().Select(c => c.GetString()!).ToArray();
        return [.. shape.GetProperty("rules").EnumerateArray()
            .Where(r => r.GetProperty("dataset").GetString() == dataset && r.GetProperty("column").GetString() == field && r.TryGetProperty("sources", out _))
            .SelectMany(r => r.GetProperty("sources").EnumerateArray()).Select(c => names[int.Parse(c.GetString()![1..], CultureInfo.InvariantCulture) - 1])];
    }

    private void AddCategory(string dataset, string field, JsonElement p, int rows, List<OpenQuestion> asked)
    {
        var means = Enum.GetValues<Field>().Select(Schema.Of).Single(f => f.Column == field && f.Kind == FieldKind.Category).Values;
        var unknown = p.GetProperty("values").EnumerateArray().Select(v => (Value: v.GetProperty("value").GetString()!, Count: v.GetProperty("count").GetInt32())).Where(v => !means.Contains(v.Value)).ToList();
        if (unknown.Count == 0) return;
        var shown = unknown.Where(v => v.Count >= LeastRows && Harmless(field, v.Value)).ToList();
        // Many different values, or mostly ones nobody knows: this may be another column, such as names. Then even its short codes stay here.
        if (p.GetProperty("distinct").GetInt32() > MostValues || 2 * unknown.Except(shown).Sum(v => v.Count) > rows - p.GetProperty("missing").GetInt32()) shown = [];
        if (unknown.Count > shown.Count)
            Withheld.Add($"{unknown.Count - shown.Count} other {(unknown.Count - shown.Count == 1 ? "value" : "values")} of {field} in {dataset}: rare, or not a word or code Verity knows, so not sent.");
        if (shown.Count == 0) return;
        foreach (var (value, count) in shown) Add([$"{dataset}.{field}"], $"\"{value}\" is in {Of(count, rows)} rows", $"“{value}” is in {count} of {rows} rows");
        Questions.Add(new($"q{Questions.Count + 1}", dataset, field, "values", false, new Dictionary<string, AiOperation>(), [.. shown.Select(v => v.Value)], means, [.. asked.Where(q => Text(q, "subject") == "spelling")]));
    }

    private void Add(string[] about, string says, string? shown = null) => Facts.Add(new($"f{Facts.Count + 1}", about, says, shown ?? says));

    /// <summary>The model gets no small number, the person gets all of them.</summary>
    private void Count(string[] about, Func<Func<int, string>, string> says) => Add(about, says(Few), says(n => $"{n}"));
    private static string Few(int n) => n is > 0 and < LeastRows ? $"fewer than {LeastRows}" : $"{n}";
    /// <summary>Also when only a few are missing, because "38 of 40" says 2.</summary>
    private static string Of(int n, int all) => all - n is > 0 and < LeastRows && n >= LeastRows ? $"nearly all of {all}" : $"{Few(n)} of {Few(all)}";
    private static int Number(string digits) => int.Parse(digits, NumberStyles.AllowThousands, CultureInfo.InvariantCulture);

    private static string Text(OpenQuestion q, string name) => q.Body.GetProperty(name).GetString()!;
    public static IEnumerable<(string Value, string Label, string Detail)> Choices(OpenQuestion q) => q.Body.TryGetProperty("choices", out var all) ? all.EnumerateArray().Select(c =>
        (c.GetProperty("value").GetString()!, c.GetProperty("label").GetString()!, c.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "")) : [];

    // ---------- What may leave ----------
    /// <summary>The name with "?" for every word that isn't on the list. Null if none is, or if it is longer than a name should be.</summary>
    public static string? KnownWords(string name)
    {
        var words = Split(name);
        var known = words.Select(w => Words.Contains(w) || w.Length <= 2 && w.All(char.IsAsciiDigit) ? w : "?").ToArray();
        return words.Length <= 6 && known.Any(w => Words.Contains(w) && (Headers["region"].Contains(w) || !Values["region"].Contains(w))) && // a header such as West alone may be the first row of a file without headers
            AskGate.Sensitive(name) is null ? string.Join(' ', known) : null;
    }

    /// <summary>A name that announces personal details or free text, also when it is written like e_m_a_i_l or em4il.</summary>
    public static bool PersonalName(string name)
    {
        var letters = new string([.. name.Normalize(NormalizationForm.FormKD).ToLowerInvariant().Select(c => c switch { '0' => 'o', '1' => 'i', '3' => 'e', '4' or '@' => 'a', '5' or '$' => 's', '7' => 't', _ => c }).Where(char.IsAsciiLetterLower)]);
        return Split(name).Any(PersonalWords.Contains) || PersonalParts.Any(letters.Contains);
    }

    /// <summary>The column's own name says that it holds this field, and every word of it is known. Region code does, Handler and Class don't.</summary>
    public static bool Supports(string field, string name) => Split(name) is var words && words.Any(Headers[field].Contains) && words.All(w => Headers[field].Contains(w) || Beside.Contains(w) || w.Length <= 2 && w.All(char.IsAsciiDigit));

    /// <summary>A few words that are all on this field's list, a short form of one of them, such as NW or MO, or a number such as 01 or R3.</summary>
    public static bool Harmless(string field, string value) => value.Length <= 30 && (NumberCode.IsMatch(value) || ShortForm(field, value)
        || AskGate.Sensitive(value) is null && Split(value) is { Length: > 0 and <= 4 } words && words.All(w => Values[field].Contains(w) || AnyValue.Contains(w)));

    private static bool ShortForm(string field, string value) => LetterCode.IsMatch(value) && value.ToLowerInvariant() is var code
        && (ShortForms[field].Any(w => w[0] == code[0] && (code.Length == 1 || w.IndexOf(code[1], 1) > 0)) || field == "region" && code is ['n' or 's', 'e' or 'w']);

    /// <summary>
    /// A second look at the finished text, which doesn't trust the code above: every string in it must consist of Verity's own words, listed words and
    /// small numbers, and every value must fit its field. False for anything else, also for text that isn't a summary at all. Then nothing is sent.
    /// </summary>
    public static bool IsClear(string input)
    {
        try
        {
            var root = JsonElement.Parse(input);
            return root.GetProperty("datasets").GetArrayLength() > 0 && root.GetProperty("questions").GetArrayLength() > 0
                && root.GetProperty("questions").EnumerateArray().All(q => !q.TryGetProperty("values", out var values) || values.EnumerateArray().All(v => Harmless(q.GetProperty("field").GetString()!, v.GetString()!)))
                && root.EnumerateObject().All(p => Plain(p.Value, p.Name));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { return false; }

        static bool Plain(JsonElement e, string name) => e.ValueKind switch
        {
            JsonValueKind.Object when e.TryGetProperty("says", out var says) && ValueFact.Match(says.GetString()!) is { Success: true } m =>
                Harmless(e.GetProperty("about")[0].GetString()!.Split('.')[^1], m.Groups[1].Value) && Ours(m.Groups[2].Value) && e.EnumerateObject().All(p => p.Name == "says" || Plain(p.Value, p.Name)),
            JsonValueKind.Object => e.EnumerateObject().All(p => Plain(p.Value, p.Name)),
            JsonValueKind.Array => name == "values" || e.EnumerateArray().All(i => Plain(i, name)), // values were looked at with their field
            JsonValueKind.String => Ours(e.GetString()!),
            _ => true,
        };
        static bool Ours(string text) => Split(text).All(w => Sentences.Contains(w) || Words.Contains(w) || Token.IsMatch(w));
    }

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
    /// <summary>The words of Verity's own sentences, here and in SuggestionCheck.</summary>
    private static readonly FrozenSet<string> Sentences = Set(
        """
        column columns called name names says say isn aren doesn didn wasn t whole no row rows fills more than one their mean the same filled part look like looks fewer nearly all least hold holds have value values
        written way verity needs are outside possible range that allowed can be read as only where digit letter those first numbers decimal point comma both ways with text around it before joined after ended
        starts dated unusually far from other premiums claims later finished day was isn this
        take split join convert unit map parse read operation choices choice several kind question questions meanings answers unclear warnings evidence reason ask version must entries entry there such already has an
        belongs about choose or different ones if offered belong to used another field two meaning those listed name between and 12 facts input itself confidence write characters plain without line breaks links code sql
        reply required structure allows batch 20 1 0 240 yyyy dd mm mon
        """);

    /// <summary>Words a header may consist of. Never add a verb that gives an order, or a word that is a common first name or surname.</summary>
    private static readonly FrozenSet<string> Words = Set(
        """
        customer customers cust client clients member members holder policyholder insured person party subject
        id ids identifier no nr num number numbers ref reference code index
        policy policies pol contract cover coverage product plan line business type types kind class category group segment
        claim claims clm loss losses incident event accident damage case
        age ages years year yrs yr old gender sex m f male female man woman men women other unknown undisclosed unspecified
        region regions area areas territory zone district sector location branch sales geo geography
        north south east west central centre center middle mid northern southern eastern western nth sth est wst ctr cen
        date dates day days month months quarter week time since joined join joining start starts started begin beginning end ends ended ending expiry expires expiration
        inception effective valid from to until till on of at in by per for the and or is as
        registered registration signup sign up onboarded onboarding opened closed created reported received settled occurred occurrence
        premium premiums price cost amount amounts amt value values total sum gross net payment payout paid payable fee annual annually yearly monthly quarterly pa pm currency gbp eur usd
        status state stage outcome decision result approved accepted pending waiting open rejected declined denied refused review progress processing complete completed
        health healthcare medical motor car auto vehicle home house household property building life
        active inactive yes no none na level rank band tier
        """);

    /// <summary>Whole words. Parts are looked for anywhere in the letters of a name, so they must be long enough not to occur by chance.</summary>
    private static readonly FrozenSet<string> PersonalWords = Set("name names mail tel mob fax dob born ssn sin nin nhs nino pin iban bic swift account acct bank card street road city town zip note notes text memo desc free info user login token secret key salary income race faith contact kin spouse agent agents broker handler adjuster assessor manager officer employee staff rep advisor adviser underwriter witness driver doctor physician nurse beneficiary initials nickname alias nom cognome");
    private static readonly string[] PersonalParts = ["email", "phone", "mobile", "address", "postcode", "postal", "surname", "firstname", "lastname", "fullname", "forename", "birth", "passport", "licence", "license", "national", "taxid", "socialsecurity", "password", "comment", "remark", "descri", "message", "diagnos", "religio", "ethnic", "username",
        "telef", "nombre", "apellido", "vorname", "nachname", "prenom", "correo", "adresse", "direccion", "indirizzo", "geburt", "naissance", "nacimiento"];

    private static readonly (string Name, string Says)[] Problems =
        [("missing", "have no value"), ("bad_format", "aren't written the way Verity needs"), ("out_of_range", "are outside the possible range"), ("unknown_category", "holds a value that isn't allowed")];
    /// <summary>The worker's own sentences. Any other one could repeat a name from the file.</summary>
    private static readonly FrozenSet<string> Suspicious = FrozenSet.Create("policy starts before the customer joined", "claim is dated after the policy ended", "unusually far from other claims of the same policy type",
        "unusually far from other premiums of the same policy type", "later than the day the batch was finished");

    [GeneratedRegex(@"^(?:[A-Z]{1,2}|[a-z])\z")] private static partial Regex LetterCode { get; }
    [GeneratedRegex(@"^(?:[A-Z][-_ ]?)?[0-9]{1,2}\z")] private static partial Regex NumberCode { get; }
    [GeneratedRegex("^\"([^\"]*)\" (is in .*)$")] private static partial Regex ValueFact { get; }
    [GeneratedRegex(@"^(?:[cqf][0-9]{1,4}|0|[1-9][0-9]{0,6}|[9a]+)\z")] private static partial Regex Token { get; } // a number of a column, question or fact, a count, or the shape of a date
    [GeneratedRegex("^c[0-9]+$")] private static partial Regex WholeColumn { get; }
    [GeneratedRegex("c[0-9]+")] private static partial Regex Column { get; }
    [GeneratedRegex("^([0-9,]+) of ([0-9,]+) rows? ")] private static partial Regex Fit { get; }
    [GeneratedRegex("^[YMDon/, -]{9,12}$")] private static partial Regex DateFormat { get; }
    [GeneratedRegex("^(?=.*9)(?!.*[Aa]{4})[9Aa ,/.-]{4,20}$")] private static partial Regex DateShape { get; }
    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")] private static partial Regex Hump { get; }
    [GeneratedRegex(@"[^\p{L}\p{N}]+")] private static partial Regex Separators { get; }
}
