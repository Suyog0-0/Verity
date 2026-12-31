using System.Collections.Frozen;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Verity.Api.Domain;

namespace Verity.Api.Application;

/// <summary>What happened to rows or values. A sentence about a fact has to say the same kind.</summary>
public enum ExplainedKind { SetAside, Removed, Rewritten, Unusual, CheckFailed, ChecksPassed }

/// <summary>Who can do something about it: nobody has to, an answer to one of Verity's questions may help, or only the original record can.</summary>
public enum ExplainedNeed { Nothing, Answer, Record }

/// <summary>One saved result in words. Everything in it was counted by the worker or stands in the plan, and nothing says why somebody wrote a value that way.</summary>
/// <param name="Source">Where the number was saved, such as manifest.totals.customers.reasons.missing.</param>
/// <param name="Said">For a model: Verity's own words, without a number. Null: too few rows, so a model isn't told that this happened.</param>
public sealed record ExplainedFact(string Id, ExplainedKind Kind, string? Dataset, string[] Columns, string Says, string Help, ExplainedNeed Need, string Source, string? Said);

/// <summary>
/// Explains a cleaned result from what was saved about it, by fixed rules and without AI. A model may later put the same facts into other words
/// (<see cref="ExplanationCheck"/>), but it can't add one. Explained in docs/v3/architecture.md.
/// </summary>
public sealed partial class Explanations
{
    private sealed record Reason(string Says, string Help);

    // The worker's own reasons (cleaning.py). The first part says what was found, the second what a person can do. Neither says how it came about.
    private static readonly FrozenDictionary<string, Reason> Reasons = new Dictionary<string, Reason>
    {
        ["missing"] = new("a required value is missing", "Only the original record can say it. Add it to the file"),
        ["bad_format"] = new("a value can’t be read safely", "Look it up in the original record, and write it in one clear way in the file"),
        ["out_of_range"] = new("a value is impossible", "Look it up in the original record, and fix it in the file"),
        ["unknown_category"] = new("a value has no known meaning", "Look it up in the original record, and fix it in the file"),
        ["duplicate_id"] = new("one reference has different details", "Compare these rows with the original record, and leave one of them in the file"),
        ["wrong_order"] = new("dates are in the wrong order", "Compare both dates with the original record, and fix them in the file"),
        ["orphan"] = new("the row it belongs to doesn’t exist", "Add that row to its file, or fix the reference"),
        ["parent_set_aside"] = new("the row it belongs to was set aside", "Look at that row first. Once it passes, this problem is gone too"),
        ["unread"] = new("their values can’t be put into columns without guessing", "Write each of these rows in the file like the others"),
        ["before_parent"] = new("the claim is older than its policy", "Compare both dates with the original record, and fix them in the file"),
    }.ToFrozenDictionary();
    private const string Again = ". Then revise the batch and upload it again";
    private const string YourAnswer = "Your answer about this column decides how it’s read. If the value can be understood, change the answer. If not, fix it in the file";
    private static readonly FrozenDictionary<string, string> Rewrites = new Dictionary<string, string>
    {
        ["map_values"] = "a known meaning was written in one way", ["parse_dates"] = "dates were written as YYYY-MM-DD", ["read_numbers"] = "numbers were written in one way",
        ["take_id"] = "a reference was taken out of the text around it", ["convert_unit"] = "amounts were turned into a whole year",
        ["read_whole"] = "whole numbers were written in one way", ["tidy_id"] = "references were written in one way", ["tidy_text"] = "characters nobody can see were removed",
    }.ToFrozenDictionary();
    /// <summary>Only for the person. What a model may hear about didn't grow with the steps that were added later.</summary>
    private static readonly FrozenSet<string> Untold = FrozenSet.Create("read_whole", "tidy_id", "tidy_text");

    private List<ExplainedFact> facts = [], sent = [];
    public IReadOnlyList<ExplainedFact> Facts => facts;
    /// <summary>What a model may know. Empty: there is nothing to ask one about.</summary>
    public IReadOnlyList<ExplainedFact> Sent => sent;
    private Explanations() { } // only from saved results, so nothing else can become input for a model

    /// <param name="plan">The run's newest plan.</param>
    /// <param name="manifest">What came out of that plan, or null if there is no result yet.</param>
    /// <param name="failed">The checks that an earlier result, or this one, didn't pass.</param>
    /// <param name="asked">The columns Verity had a question about, such as customers.region.</param>
    public static Explanations Of(JsonElement? plan, JsonElement? manifest, IEnumerable<(string Check, long Rows)> failed, IReadOnlySet<string> asked)
    {
        var all = new Explanations();
        foreach (var (check, rows) in failed) all.AddFailed(check, rows);
        if (manifest is { } m) all.AddResult(plan, m, asked);
        return all.Numbered();
    }

    /// <summary>
    /// The order for the person is by size, which would tell a model about the counts. So the facts it may know get the first ids, by where they were saved, and it never hears of the others.
    /// Two facts that read the same without their numbers are one to it.
    /// </summary>
    private Explanations Numbered()
    {
        sent.AddRange(facts.Where(f => f.Said is not null).OrderBy(f => f.Source, StringComparer.Ordinal).DistinctBy(f => (f.Kind, f.Said)));
        List<ExplainedFact> order = [.. sent, .. facts.Except(sent)];
        ExplainedFact Named(ExplainedFact f) => f with { Id = $"f{order.IndexOf(f) + 1}" };
        var numbered = facts.ConvertAll(Named);
        sent = sent.ConvertAll(Named);
        facts = numbered;
        return this;
    }

    private void AddResult(JsonElement? plan, JsonElement m, IReadOnlySet<string> asked)
    {
        var all = this;
        var rules = plan is { } p && p.TryGetProperty("rules", out var r) ? r.EnumerateArray().ToList() : [];
        foreach (var dataset in Datasets.All)
        {
            if (!m.GetProperty("totals").TryGetProperty(dataset.Name, out var totals)) continue;
            var mine = rules.Where(x => Text(x, "dataset") == dataset.Name && (Text(x, "column") is not { } c || dataset.Columns.Contains(c))).ToList();
            if (totals.TryGetProperty("reasons", out var reasons))
                foreach (var why in reasons.EnumerateObject().OrderByDescending(w => w.Value.GetInt64()))
                    all.AddAside(dataset, why.Name, why.Value.GetInt64(), mine, asked);
            if (Number(totals, "duplicates") is > 0 and var copies)
                all.Add(ExplainedKind.Removed, dataset.Name, [], copies, "row", "removed: every column is the same as in an earlier row", "Nothing to do. One of them was kept", ExplainedNeed.Nothing, $"manifest.totals.{dataset.Name}.duplicates");
            foreach (var rule in mine.Where(x => Rewrites.ContainsKey(Text(x, "op") ?? "")))
            {
                if (!m.TryGetProperty("changes", out var changes) || Number(changes, Text(rule, "id")!) is not (> 0 and var changed)) continue;
                var (person, values) = (Text(rule, "origin") == "person", Text(rule, "becomes") is { } becomes ? $"“{string.Join("”, “", rule.GetProperty("values").EnumerateArray().Select(v => v.GetString()))}” became {becomes}" : null);
                all.Add(ExplainedKind.Rewritten, dataset.Name, [Text(rule, "column")!], changed, "value", $"rewritten: {Rewrites[Text(rule, "op")!]}",
                    person ? "Nothing to do. This follows your answer, so change that if it’s wrong" : "Nothing to do. This follows a rule of the plan you approved", ExplainedNeed.Nothing, $"manifest.changes.{Text(rule, "id")}", values, told: !Untold.Contains(Text(rule, "op")!));
            }
        }
        if (plan is { } about && about.TryGetProperty("warnings", out var warnings))
            foreach (var w in warnings.EnumerateArray().Where(w => Datasets.Find(Text(w, "dataset")) is { } d && d.Columns.Contains(Text(w, "column"))))
                all.Add(ExplainedKind.Unusual, Text(w, "dataset"), [Text(w, "column")!], Number(w, "count"), "value", "left as they are, but unusual", "Allowed, so nothing was changed. Look at them in the original record", ExplainedNeed.Record, "plan.facts.warnings", $"Unusual: {Text(w, "what")}");
        if (m.TryGetProperty("checks", out var checks) && checks.GetArrayLength() is > 0 and var count && checks.EnumerateArray().All(c => c.GetProperty("passed").GetBoolean()))
            all.Add(ExplainedKind.ChecksPassed, null, [], count, "check", "passed for the cleaned files", "Nothing to do", ExplainedNeed.Nothing, "manifest.checks");
    }

    private void AddAside(Datasets.Definition dataset, string reason, long rows, List<JsonElement> rules, IReadOnlySet<string> asked)
    {
        var known = Reasons.GetValueOrDefault(reason) ?? new("a check of Verity didn’t pass", "Compare the row with the original record");
        // The plan says in which columns this was found when the files were measured. A row can have two problems, and counts here only under its first.
        string[] Found(long least) => [.. rules.Where(r => Text(r, "op") == "set_aside" && Text(r, "check") == reason && Number(r, "expected") >= least).Select(r => Text(r, "column")!).Distinct()];
        var columns = Found(1);
        bool Answers(string[] about) => reason is "bad_format" or "unknown_category" && about.Any(c => asked.Contains($"{dataset.Name}.{c}"));
        string Help(bool answers) => (answers ? YourAnswer : known.Help) + (reason == "parent_set_aside" ? "" : Again);
        var (answer, often) = (Answers(columns), dataset.Columns.Where(Found(DataSummary.LeastRows).Contains).ToArray());
        Add(ExplainedKind.SetAside, dataset.Name, columns, rows, "row", $"set aside: {known.Says}", Help(answer),
            answer ? ExplainedNeed.Answer : ExplainedNeed.Record, $"manifest.totals.{dataset.Name}.reasons.{reason}", often: (often, Help(Answers(often))));
    }

    private void AddFailed(string check, long rows)
    {
        var parts = check.Split('.');
        if (Datasets.Find(parts[0]) is not { } dataset) return;
        var column = parts.Length == 3 && dataset.Columns.Contains(parts[1]) ? parts[1] : null;
        var known = Reasons.GetValueOrDefault(parts[^1]);
        Add(ExplainedKind.CheckFailed, dataset.Name, column is null ? [] : [column], rows, "row", $"found by a check that didn’t pass: {known?.Says ?? "the files aren’t what the plan allows"}",
            known is null ? "This points to a mistake in Verity, not in the file. Nothing was loaded" : known.Help + Again, known is null ? ExplainedNeed.Nothing : ExplainedNeed.Record, $"checks.{dataset.Name}.{column ?? "file"}.{parts[^1]}");
    }

    /// <param name="shown">Only for the person: with their own values.</param>
    /// <param name="often">What a model may hear of the columns, in Verity's order, and the help that fits those. Null: the same as the person.</param>
    private void Add(ExplainedKind kind, string? dataset, string[] columns, long count, string unit, string what, string help, ExplainedNeed need, string source, string? shown = null, (string[] Columns, string Help)? often = null, bool told = true)
    {
        if (count <= 0 && kind != ExplainedKind.CheckFailed) return;
        string Counted(string n, bool one, string[] named) => $"{n} {unit}{(one ? "" : "s")}{(dataset is null ? "" : $" in {dataset}")}{(named.Length == 0 ? "" : $" ({string.Join(", ", named)})")} {(kind is ExplainedKind.ChecksPassed ? "" : kind == ExplainedKind.Unusual ? "were " : one ? "was " : "were ")}{what}";
        facts.Add(new($"f{facts.Count + 1}", kind, dataset, columns, $"{Counted(count.ToString("N0", CultureInfo.InvariantCulture), count == 1, columns)}.{(shown is null ? "" : $" {shown}.")}", $"{help}.", need, source,
            // All checks pass, or there is no result at all. So that they did says nothing about any row.
            kind == ExplainedKind.ChecksPassed ? $"{Counted("All", false, [])}. {help}." : count < DataSummary.LeastRows || !told ? null : $"{Counted("Some", false, often?.Columns ?? columns)}. {often?.Help ?? help}."));
    }

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static long Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

    // ---------- For a model ----------
    /// <summary>The whole input: only what <see cref="ExplainedFact.Said"/> holds. Problems are Verity's own words about an earlier reply.</summary>
    public string Input(IReadOnlyList<string>? problems = null) =>
        JsonSerializer.Serialize(new { facts = Sent.Select(f => new { id = f.Id, kind = DataSummary.Named(f.Kind), says = f.Said }), problems }, Compact);

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    [GeneratedRegex(@"[\p{L}\p{M}_’'-]+|[0-9][0-9,]*(?:\.[0-9]+)?")] internal static partial Regex Token { get; }
    internal static IEnumerable<string> Words(string text) => Token.Matches(text).Select(m => m.Value.Trim('-', '\'', '’').Replace('\'', '’').ToLowerInvariant()).Where(w => w.Length > 0);

    /// <summary>Every word Verity itself can write here. A value from a file isn't among them, unless it is one of these words.</summary>
    private static readonly FrozenSet<string> Own = Words(string.Join(' ', [
        .. Reasons.Values.SelectMany(r => new[] { r.Says, r.Help }), .. Rewrites.Where(r => !Untold.Contains(r.Key)).Select(r => r.Value), .. Datasets.All.SelectMany(d => d.Columns.Prepend(d.Name)), .. Enum.GetValues<ExplainedKind>().Select(k => DataSummary.Named(k)), Again, YourAnswer,
        "some all rows values checks in was were set aside removed rewritten every column is the same as in an earlier row nothing to do one of them was kept a check of Verity didn’t pass compare the row with the original record",
        "this follows your answer so change that if it’s wrong a rule of the plan you approved left as they are but unusual allowed so nothing was changed look at them passed for the cleaned files",
        "found by a check that didn’t pass the files aren’t what the plan allows this points to a mistake in Verity not in the file nothing was loaded facts id kind says problems"])).ToFrozenSet();

    /// <summary>The second look, at the finished text: nothing but those words, ids of facts and Verity's own words about a reply.</summary>
    public static bool IsClear(string input)
    {
        try
        {
            var root = JsonElement.Parse(input);
            return root.EnumerateObject().Select(p => p.Name).ToList() is ["facts"] or ["facts", "problems"] && root.GetProperty("facts").GetArrayLength() > 0
                && root.GetProperty("facts").EnumerateArray().All(f => f.EnumerateObject().Count() == 3 && f.EnumerateObject().All(p => p.Name switch
                {
                    "id" => FactId.IsMatch(p.Value.GetString()!),
                    "kind" or "says" => Words(p.Value.GetString()!).All(Own.Contains),
                    _ => false,
                }))
                && (!root.TryGetProperty("problems", out var problems) || problems.EnumerateArray().All(p => ExplanationCheck.Known.Contains(p.GetString()!)));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { return false; }
    }

    [GeneratedRegex(@"\Af[0-9]{1,3}\z")] private static partial Regex FactId { get; }
}

// ---------- What a model may answer ----------
/// <summary>The same facts in other words, for one or a few of them at a time.</summary>
public sealed record ExplanationReply(int Version, ExplanationPart[] Parts);
/// <param name="Facts">The ids of everything this sentence is about.</param>
/// <param name="Kind">The kind of all these facts. A sentence that says something else about them is refused.</param>
public sealed record ExplanationPart(string Text, string[] Facts, ExplainedKind Kind);

/// <summary>
/// Says what is wrong with a reply. Nothing of a reply with a problem is shown. A sentence may use only the words of the facts it names, a short list of
/// words that join them, and their numbers. So it has no word for a cause, for the weather, for a customer's behaviour or for something Verity did not do.
/// </summary>
public static class ExplanationCheck
{
    public const int Version = 2;
    public const int MostParts = 6;
    public const int MostLetters = 300;

    public const string NoStructure = "The reply didn't have the required structure.";
    private const string WrongVersion = "version must be 2.", WrongParts = "Write between 1 and 6 parts.", WrongFacts = "Each part must name 1 to 4 known facts, and no fact twice.",
        WrongKind = "The kind of a part must be the kind of all its facts.", WrongText = "Each text must be 1 to 300 characters of plain words, without links, code or line breaks.",
        WrongNumber = "A text has a number that isn't in the facts it names.", WrongWord = "A text has a word that is neither in its facts nor on the list. Don't add causes, reasons or anything else.";
    public static readonly FrozenSet<string> Known = [NoStructure, WrongVersion, WrongParts, WrongFacts, WrongKind, WrongText, WrongNumber, WrongWord];

    /// <summary>Words that only join. No cause (because, due, since), no amount (all, most, half, two), no "not", and nothing that claims an action.</summary>
    public static readonly FrozenSet<string> Joining = Explanations.Words(
        "the a an of in for to and or that this these those it its they them their is are was were be has have had with from by on at as you your can could may might should please first then also " +
        "here there which where when if before after next look about each again its into out up only what how them row rows value values file files column columns check checks verity result record records original").ToFrozenSet();

    public static List<string> Problems(ExplanationReply reply, Explanations about)
    {
        // The gateway's strict parser lets null through inside a list. Then nothing else is looked at.
        if (reply.Parts.Contains(null!) || reply.Parts.Any(p => p.Facts.Contains(null!))) return [NoStructure];
        var (problems, facts, seen) = (new HashSet<string>(), about.Sent.ToDictionary(f => f.Id), new HashSet<string>());
        if (reply.Version != Version) problems.Add(WrongVersion);
        if (reply.Parts.Length is 0 or > MostParts) problems.Add(WrongParts);
        foreach (var part in reply.Parts)
        {
            if (part.Facts.Length is 0 or > 4 || !part.Facts.All(f => facts.ContainsKey(f) && seen.Add(f))) { problems.Add(WrongFacts); continue; }
            var mine = part.Facts.Select(f => facts[f]).ToList();
            if (mine.Any(f => f.Kind != part.Kind)) problems.Add(WrongKind);
            if (part.Text.Trim().Length is 0 or > MostLetters || part.Text.Any(c => !(char.IsAsciiLetterOrDigit(c) || " .,:;()'’_-".Contains(c)))) { problems.Add(WrongText); continue; }
            var allowed = mine.SelectMany(f => Explanations.Words(f.Said!)).ToHashSet();
            foreach (var word in Explanations.Words(part.Text).Where(w => !allowed.Contains(w)))
                if (char.IsAsciiDigit(word[0])) problems.Add(WrongNumber);
                else if (!Joining.Contains(word)) problems.Add(WrongWord);
        }
        return [.. problems];
    }
}

// ---------- For the website ----------
/// <summary>Verity's own explanations, which are always there. Words are a model's and only an addition.</summary>
/// <param name="Available">AI is on and has a provider.</param>
/// <param name="Failure">Why there are no words, although they were asked for.</param>
public sealed record ExplanationsView(Guid? RunId, bool Available, ExplainedView[] Facts, ExplainedWords[]? Words = null, string? Failure = null, string? Provider = null, string? Model = null);
public sealed record ExplainedView(string Id, string Kind, string Says, string Help, string Need, string Source);
public sealed record ExplainedWords(string Text, string[] Facts);
