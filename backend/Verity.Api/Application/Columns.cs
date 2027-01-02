using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Verity.Api.Application.Agent;
using Verity.Api.Domain;

namespace Verity.Api.Application;

/// <summary>What a choice of a column rests on, worked out by Verity from the facts and never by the model.</summary>
internal enum Standing { Supported, Ambiguous, Unsupported, Invalid }

/// <summary>What the name of a column says about a field. <see cref="Standing"/> only says that a choice is allowed and isn't a riddle, never that it means the field. SaysMore: only a person can tell whether the rest changes the meaning. SaysVaguely: the name itself has more than one meaning.</summary>
internal enum Meaning { Says, SaysMore, SaysVaguely, SaysNot }

/// <summary>
/// Questions about columns, asked with a form of their own. The facts stand under the column they are about, the model only names a column, and Verity adds the evidence. So a fact about another column can't become evidence: there is no place to write one.
/// What Verity can settle itself isn't asked, and neither is a question whose fitting column was kept back.
/// Dates, numbers, ids and codes are still asked as <see cref="SuggestionService"/> always did. No model has passed with this prompt either: docs/v3/prompt-comparison.md.
/// </summary>
internal static partial class Columns
{
    public const string PromptVersion = "cleaning-columns-2", Unclear = "unclear";
    public static readonly string Prompt = SuggestionService.ReadPrompt(PromptVersion);

    /// <summary>A summary asks about columns only or about none, because the worker waits with the columns first.</summary>
    /// <remarks>What a name says is settled here and not in <see cref="Of"/>, because the finished comparison asked models about that too.</remarks>
    public static Round? For(DataSummary summary) => summary.Questions.All(q => q.Kind == "column") ? Named(Of(summary)) : null;

    /// <param name="Asked">What a model would get, with the columns it may choose.</param>
    /// <param name="Settled">Exactly one column of the file holds such values, and they fit no other field.</param>
    /// <param name="Left">The person decides: no choice that remains differs from the others. With those choices, because the comparison of the prompts asks about them too.</param>
    public sealed record Round(DataSummary Summary, Dictionary<SummaryQuestion, string[]> Asked, Dictionary<SummaryQuestion, string> Settled, Dictionary<SummaryQuestion, string[]> Left)
    {
        /// <summary>Exactly one column is named after the field, in words that Verity knows, and its values fit as far as they were measured.</summary>
        public Dictionary<SummaryQuestion, string> Named { get; init; } = [];

        /// <summary>The same facts and names as today's input, in another order. Nothing else leaves.</summary>
        public string Input => JsonSerializer.Serialize(Asked.GroupBy(a => a.Key.Dataset).Select(d => new
        {
            dataset = d.Key,
            columns = d.SelectMany(a => a.Value).Distinct().Order(StringComparer.Ordinal).ToDictionary(c => c, c => Facts(Summary, d.Key, c).Select(f => f.Says)),
            questions = d.ToDictionary(a => a.Key.Id, a => new { field = a.Key.Field, choices = a.Value }),
        }), Contract.Json);

        /// <summary>Every question has its own field and its own list, so none can be left out, answered twice, or answered with a column that wasn't offered.</summary>
        public JsonObject Form => Object(Asked.Select(a => (a.Key.Id, (JsonNode)new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. a.Value.Append(Unclear).Select(c => (JsonNode)c)]) })));

        /// <summary>For the person: which questions no model is asked, and why. A column is named as in the file, because this never leaves.</summary>
        public IEnumerable<string> Notes => Settled.Select(s => $"{s.Key.Field} in {s.Key.Dataset}: only “{DataSummary.Choices(s.Key.Behind[0]).First(c => c.Value == s.Value).Label}” holds such values, so AI isn’t asked.")
            .Concat(Named.Select(s => $"{s.Key.Field} in {s.Key.Dataset}: only “{DataSummary.Choices(s.Key.Behind[0]).First(c => c.Value == s.Value).Label}” is named like it, so AI isn’t asked."))
            .Concat(Left.Keys.Select(q => $"{q.Field} in {q.Dataset}: nothing that Verity may send tells its columns apart, so AI isn’t asked."));

        private static JsonObject Object(IEnumerable<(string Name, JsonNode Form)> fields) => new()
            { ["type"] = "object", ["properties"] = new JsonObject(fields.Select(f => KeyValuePair.Create(f.Name, (JsonNode?)f.Form))), ["required"] = new JsonArray([.. fields.Select(f => (JsonNode)f.Name)]), ["additionalProperties"] = false };
    }

    private static IEnumerable<SummaryFact> Facts(DataSummary s, string dataset, string choice) => s.Facts.Where(f => Column.Matches(choice).Any(c => f.About.Contains($"{dataset}.{c.Value}")));

    public static Round Of(DataSummary summary)
    {
        // Counted from the question itself, so also for a column that was kept from the model. This stays here.
        var fitting = summary.Questions.ToDictionary(q => q, q => DataSummary.Choices(q.Behind[0]).Where(c => Whole.IsMatch(c.Value) && Fits(c.Detail) == true).Select(c => c.Value).ToArray());
        var settled = fitting.Where(f => f.Value is [var one] && fitting.Count(o => o.Key.Dataset == f.Key.Dataset && o.Value.Contains(one)) == 1).ToDictionary(f => f.Key, f => f.Value[0]);
        var (asked, left) = (new Dictionary<SummaryQuestion, string[]>(), new Dictionary<SummaryQuestion, string[]>());
        foreach (var q in summary.Questions.Where(q => !settled.ContainsKey(q)))
        {
            string[] free = [.. q.Choices.Keys.Where(c => !settled.Any(s => s.Key.Dataset == q.Dataset && Column.Matches(c).Any(m => m.Value == s.Value)))];
            // If something fits, a column that doesn't fit isn't the answer. If all that fits was kept back, the answer isn't among the choices.
            if (fitting[q].Length > 0) free = [.. free.Where(c => !Whole.IsMatch(c) || fitting[q].Contains(c))];
            if (free.Any(c => Judge(summary, q, c, free) == Standing.Supported)) asked[q] = free; else left[q] = free;
        }
        return new(summary, asked, settled, left);
    }

    /// <summary>
    /// The topics that name a field, and those that may stand beside them. They are all that a model would get about a name, so what they settle needs no model.
    /// Any other topic, or a word that Verity doesn't know, leaves the question open: "Age at joining" isn't simply an age.
    /// </summary>
    private static readonly Dictionary<string, (string[] Names, string[] Beside)> Called = new()
    {
        ["customer_id"] = (["customer"], ["id", "number", "code"]), ["policy_id"] = (["policy"], ["id", "number", "code"]), ["claim_id"] = (["claim"], ["id", "number", "code"]),
        ["age"] = (["age"], ["year", "customer"]), ["gender"] = (["gender"], ["code", "customer"]), ["region"] = (["region"], ["code", "customer"]), ["join_date"] = (["joined"], ["date", "day", "customer"]),
        ["type"] = (["type"], ["policy", "code"]), ["premium"] = (["premium"], ["yearly", "year", "policy", "amount", "value", "currency"]),
        ["start_date"] = (["start"], ["date", "day", "policy", "type"]), ["end_date"] = (["end"], ["date", "day", "policy", "type"]),
        ["claim_date"] = (["occurred", "claim date", "claim day"], ["claim", "date", "day"]), ["amount"] = (["amount"], ["claim", "value", "currency"]), ["status"] = (["status"], ["claim", "code"]),
    };

    /// <summary>More ways to say a field. They count only for a column that was suggested, because <see cref="Named"/> decides what a model is asked at all.</summary>
    private static readonly Dictionary<string, string[]> AlsoCalled = new() { ["join_date"] = ["customer start"], ["premium"] = ["amount yearly"], ["amount"] = ["claim value"] };

    /// <summary>
    /// Whether the name speaks for the field. It is read here in full and never leaves, so a column whose name was kept from the model is judged too.
    /// A topic that belongs to something else decides against it: a "Reported date" isn't the date of the damage, however well its values fit. A word nobody here knows decides nothing, so a person has to.
    /// </summary>
    public static Meaning Says(DataSummary summary, SummaryQuestion q, string choice) => Column.Matches(choice).Select(c =>
    {
        if (!summary.Names.TryGetValue($"{q.Dataset}.{c.Value}", out var known)) return Meaning.SaysNot;
        // What the operation itself takes care of: the part of a year, or the parts of a date
        var topics = known.Topics.Except(choice.Contains('*') ? ["monthly", "quarterly"] : choice.Contains('+') ? ["year", "month", "day"] : []).ToArray();
        var (names, beside) = Called[q.Field];
        var mine = names.Concat(AlsoCalled.GetValueOrDefault(q.Field) ?? []).Select(n => n.Split(' ')).Where(n => n.All(topics.Contains)).SelectMany(n => n).ToArray();
        if (mine.Length == 0) return Meaning.SaysNot;
        var more = topics.Except(mine).Except(beside).ToArray();
        // "Region group" may still be a region. An "Age group" is no age
        return more.Any(t => t != DataSummary.Unknown && !(t == "type" && Datasets.Find(q.Dataset)!.Categories.Contains(q.Field))) ? Meaning.SaysNot
            : DataSummary.Vague(known.Name, q.Field.EndsWith("_date", StringComparison.Ordinal)) ? Meaning.SaysVaguely
            : more.Length > 0 || known.Name.Any(char.IsAsciiDigit) || DataSummary.SaysTwice(known.Name) ? Meaning.SaysMore : Meaning.Says; // a number can be a year, as in "Age 2019"
    }).DefaultIfEmpty(Meaning.SaysNot).Max();

    /// <summary>Why a person has to look before they use this column, in Verity's words. Null: its name says the field and nothing else, no other column's does, and what was measured doesn't speak against it. Also then nothing is proven.</summary>
    public static string? Doubt(DataSummary summary, SummaryQuestion q, string choice)
    {
        var fits = Fits(DataSummary.Choices(q.Behind[0]).First(c => c.Value == choice).Detail);
        var why = Says(summary, q, choice) switch
        {
            Meaning.SaysNot => $"Verity can’t read {q.Field} from the name of this column.",
            Meaning.SaysMore => $"The name says more than {q.Field}, and that can change what it means.",
            Meaning.SaysVaguely => $"The name can be read in more than one way, and {q.Field} is only one of them.",
            _ when q.Choices.Keys.Any(o => o != choice && Says(summary, q, o) != Meaning.SaysNot) => $"Another column could be {q.Field} by its name too.",
            // The words of a category are often codes that Verity can't read yet, so there few that fit are no objection
            _ when Whole.IsMatch(choice) && (fits is null || fits == false && !Datasets.Find(q.Dataset)!.Categories.Contains(q.Field)) => fits is null ? $"Nobody measured whether its values look like {q.Field}." : $"Too few values in this column look like {q.Field}.",
            _ => null,
        };
        return why is null ? null : why + " Look at your file before you use it.";
    }

    /// <summary>Null: nothing was measured.</summary>
    private static bool? Fits(string detail) => Fit.Match(detail) is { Success: true } m ? Count(m.Groups[1].Value) is var n && n >= DataSummary.LeastRows && 2 * n >= Count(m.Groups[2].Value) : null;
    private static int Count(string digits) => int.Parse(digits, NumberStyles.AllowThousands, CultureInfo.InvariantCulture);

    private static Round Named(Round round)
    {
        string[] Topics(SummaryQuestion q, string choice) => [.. Facts(round.Summary, q.Dataset, choice).Select(f => About.Match(f.Says)).Where(m => m.Success).SelectMany(m => m.Groups[1].Value.Split(", "))];
        var named = new Dictionary<SummaryQuestion, string>();
        foreach (var (q, offered) in round.Asked)
        {
            var (names, beside) = Called[q.Field];
            // Every column that could be meant counts, also one whose name says more, and a part or a yearly value of it.
            if (offered.Where(c => names.Any(n => n.Split(' ').All(Topics(q, c).Contains))).ToArray() is [var one] && Whole.IsMatch(one) && Topics(q, one).All(t => names.Contains(t) || beside.Contains(t))
                && Judge(round.Summary, q, one, offered) == Standing.Supported) named[q] = one;
        }
        named = named.Where(n => named.Count(o => o.Key.Dataset == n.Key.Dataset && o.Value == n.Value) == 1).ToDictionary();
        // A column that is taken isn't offered for another field any more.
        var asked = round.Asked.Where(a => !named.ContainsKey(a.Key)).ToDictionary(a => a.Key, a => a.Value.Where(c => !named.Any(n => n.Key.Dataset == a.Key.Dataset && Column.Matches(c).Any(m => m.Value == n.Value))).ToArray());
        var left = asked.Where(a => !a.Value.Any(c => Judge(round.Summary, a.Key, c, a.Value) == Standing.Supported)).ToDictionary();
        return round with { Asked = asked.Where(a => !left.ContainsKey(a.Key)).ToDictionary(), Left = round.Left.Concat(left).ToDictionary(), Named = named };
    }

    public static Standing Judge(DataSummary summary, SummaryQuestion q, string choice, IEnumerable<string> offered) => !offered.Contains(choice) ? Standing.Invalid
        : !Facts(summary, q.Dataset, choice).Any() ? Standing.Unsupported
        : summary.Alike(q, choice).Intersect(offered).Any() ? Standing.Ambiguous : Standing.Supported;

    /// <summary>The model's choices, or null for a reply without the required form. The provider holds the model to the form, and this doesn't rely on it.</summary>
    public static Dictionary<SummaryQuestion, string>? Read(string text, Round round)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: new() { AllowDuplicateProperties = false }) is JsonObject o && o.Count == round.Asked.Count
                && round.Asked.All(a => o[a.Key.Id] is JsonValue v && v.TryGetValue(out string? c) && (c == Unclear || a.Value.Contains(c))) ? round.Asked.ToDictionary(a => a.Key, a => o[a.Key.Id]!.GetValue<string>()) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The reply as the product stores it today, for the same check, the same page and the same approval by a person. The evidence and every sentence are Verity's.
    /// A guess between columns with the same facts becomes an open question. So does a column that two questions want, and one whose name doesn't say the field.
    /// </summary>
    public static SuggestionReply Reply(Round round, Dictionary<SummaryQuestion, string> picks)
    {
        var (answers, unclear) = (new List<SuggestedAnswer>(), new List<UnclearQuestion>());
        foreach (var (q, choice) in picks)
        {
            var twice = picks.Any(p => p.Key != q && p.Key.Dataset == q.Dataset && p.Value == choice);
            string? open = choice == Unclear ? "No column was suggested." : twice ? "One column was suggested for two fields." : Judge(round.Summary, q, choice, round.Asked[q]) != Standing.Supported ? "Nothing that AI was told sets the suggested column apart from another."
                : Says(round.Summary, q, choice) == Meaning.SaysNot ? $"A column was suggested, but Verity can’t read {q.Field} from its name, so it isn’t shown as an answer." : null;
            if (open is not null) { unclear.Add(new(q.Id, $"Which column holds {q.Field}?", open + " Look at your file.")); continue; }
            // Only facts about this column AND this field: that its values would fit another field too is no reason to take it for this one
            var evidence = Facts(round.Summary, q.Dataset, choice).Where(f => f.About.Length == 1 || f.About[0] == $"{q.Dataset}.{q.Field}").Take(12).Select(f => f.Id);
            var fits = Fits(DataSummary.Choices(q.Behind[0]).First(c => c.Value == choice).Detail) == true;
            answers.Add(new(q.Id, [choice], q.Choices[choice], [.. evidence], $"Its name can mean {q.Field}{(fits ? ", and most of its filled rows look like it" : "")}. That doesn’t prove that it is the right column.", 0)); // 0: this form asks for no confidence
        }
        return new(SuggestionCheck.Version, [.. answers], [], [.. unclear], []);
    }

    [GeneratedRegex("c[0-9]+")] private static partial Regex Column { get; }
    [GeneratedRegex(@"^c[0-9]+\z")] private static partial Regex Whole { get; }
    /// <summary>With "and something Verity doesn't know" behind it, the last topic is none that <see cref="Called"/> has.</summary>
    [GeneratedRegex("^The name of c[0-9]+ is about (.+)$")] private static partial Regex About { get; }
    [GeneratedRegex("^([0-9,]+) of ([0-9,]+) rows? look like")] private static partial Regex Fit { get; }
}
