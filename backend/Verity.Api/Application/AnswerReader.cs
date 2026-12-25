using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Verity.Api.Application;

/// <param name="Decision">Null when the text couldn't be read with certainty.</param>
/// <param name="Says">What will happen, in words. When there is no decision: what to write instead.</param>
public sealed record AnswerReading(JsonObject? Decision, string Says);

/// <summary>
/// Turns a typed answer into one of the choices the question already offers, with fixed sentence patterns and no AI. Every part of
/// the text has to fit a pattern. Anything else (a doubt, a "not", SQL, code) is refused with a hint, never guessed. The text itself
/// is only kept for the record: it is never run, and the database checks the resulting decision again.
/// </summary>
public static partial class AnswerReader
{
    public const int Limit = 500;
    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Everywhere = @"(?: (?:values?|rows?|regions?|too|as well|everywhere|(?:in|throughout|across|for) (?:this|the|all|every)(?: (?:dataset|file|column|row|rows|values|whole file|whole dataset))?))*";
    private const string These = @"(?:it|this|that|them|these|those|they|all|all of (?:them|these)|everything|this value|these values|the value|the values)";

    // «n» stands for the nth value the question is about, so a value can never be mistaken for one of the words around it.
    [GeneratedRegex(@"^(?:(?:treat|read|count|use|change|map|convert|replace|set|make|interpret|correct|rename) )?(?:every |all |the |any )*(?<what>«\d+»|" + These + @")(?: values?)?(?: (?:as|to|into|with|means?|is|are|equals?|=|->|→|stands? for|refers? to|belongs? to|(?:should|must) (?:be|become|mean)|becomes?))+ (?:the )?(?<target>[\p{L} .&/-]{1,40}?)" + Everywhere + "$", Loose)]
    private static partial Regex Meaning();

    [GeneratedRegex(@"^(?:leave|keep|skip|ignore|set aside|exclude|don't change|do not change|don't use)(?: (?:the |all )*(?<what>«\d+»|" + These + @"))?(?: (?:values?|rows?|unchanged|alone|aside|out|as (?:it is|they are|is)|for (?:manual )?review))*" + Everywhere + "$", Loose)]
    private static partial Regex Aside();

    [GeneratedRegex(@"^(?:set|put) (?<what>«\d+»|" + These + ")(?: rows?)? aside" + Everywhere + "$", Loose)]
    private static partial Regex PutAside();

    [GeneratedRegex(@"^(?:none|none of (?:them|these)|neither|unknown|not sure|i'?m not sure|no idea|i (?:don't|do not) know|i (?:can't|cannot) tell|unclear)$", Loose)]
    private static partial Regex Unknown();

    [GeneratedRegex(@"^(?:(?:it's|it is|they are|they're|read (?:it|them)|treat (?:it|them)) )?(?:as )?(?:the )?(?<first>day|month)(?: is| comes| goes)?(?: written)? first$", Loose)]
    private static partial Regex First();

    [GeneratedRegex(@"\s*(?:[;,\n]|\band\b)\s*", Loose)]
    private static partial Regex Between();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static AnswerReading Read(JsonElement question, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(null, "Write your answer first.");
        if (text.Length > Limit) return new(null, $"Keep your answer under {Limit} characters.");
        if (text.Any(c => c is '«' or '»' || char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) return new(null, "Your answer contains a character that can't be read here.");
        var clean = Spaces().Replace(text.Replace('’', '\'').Replace("\n", ", ").Trim(), " ");
        clean = Regex.Replace(clean, @"\b(it|that|they)'(?:s|re)\b", m => m.Groups[1].Value.StartsWith("they", StringComparison.OrdinalIgnoreCase) ? "they are" : m.Groups[1].Value + " is", Loose, TimeSpan.FromSeconds(1));
        return question.GetProperty("subject").GetString() switch { "spelling" => Spelling(question, clean), "date" => Dates(question, clean), _ => Choice(question, clean) };
    }

    private static AnswerReading Spelling(JsonElement q, string text)
    {
        var (found, allowed) = (Found(q), Strings(q, "allowed"));
        var marked = Mark(text, found, allowed);
        var map = new Dictionary<string, string?>();
        foreach (var part in Between().Split(marked).Select(p => p.Trim(' ', '.', '!', '"', '\'', '“', '”')).Where(p => p.Length > 0))
        {
            string? becomes = null;
            string what;
            if (Unknown().IsMatch(part)) what = "";
            else if (PutAside().Match(part) is { Success: true } put) what = put.Groups["what"].Value;
            else if (Aside().Match(part) is { Success: true } aside) what = aside.Groups["what"].Value;
            else
            {
                var meaning = Meaning().Match(part);
                var target = meaning.Success ? meaning.Groups["target"].Value.Trim() : part;
                becomes = allowed.FirstOrDefault(a => string.Equals(a, target, StringComparison.OrdinalIgnoreCase));
                if (becomes is null) return new(null, meaning.Success && !target.Contains('«')
                    ? $"“{target}” isn't a value this column may hold. Choose {Or(allowed)}, or write “leave it unchanged”." : Hint(found, allowed));
                what = meaning.Groups["what"].Value;
            }
            if (!what.StartsWith('«') && found.Count > 1 && (what.Length == 0 && becomes is not null || One().IsMatch(what)))
                return new(null, "This question is about more than one value. Name the one you mean, or write “all of them”.");
            foreach (var value in what.StartsWith('«') ? [found[int.Parse(what.Trim('«', '»'), CultureInfo.InvariantCulture)].Value] : found.Select(f => f.Value))
                if (!map.TryAdd(value, becomes) && map[value] != becomes) return new(null, $"Your answer gives “{value}” two meanings. Write one.");
        }
        if (map.Count == 0) return new(null, Hint(found, allowed));
        var decision = new JsonObject { ["map"] = new JsonObject(found.Select(f => KeyValuePair.Create(f.Value, (JsonNode?)map.GetValueOrDefault(f.Value)))) };
        return new(decision, Describe(q, JsonSerializer.SerializeToElement(decision)));
    }

    [GeneratedRegex("^(?:it|this|that|this value|the value)$", Loose)]
    private static partial Regex One();

    /// <summary>Puts «n» where the text names a value of the question: exactly as written, or in other capitals when only one value can be meant.</summary>
    private static string Mark(string text, List<(string Value, int Count)> found, string[] allowed)
    {
        foreach (var exact in (bool[])[true, false])
            foreach (var (value, i) in found.Select((f, i) => (f.Value, i)).OrderByDescending(f => f.Value.Length))
            {
                if (!exact && (allowed.Contains(value, StringComparer.OrdinalIgnoreCase) || found.Count(f => string.Equals(f.Value, value, StringComparison.OrdinalIgnoreCase)) > 1)) continue;
                text = Regex.Replace(text, $@"[""'“‘]?(?<![\p{{L}}\d«]){Regex.Escape(value)}(?![\p{{L}}\d»])[""'”]?", $"«{i}»", exact ? RegexOptions.CultureInvariant : Loose, TimeSpan.FromSeconds(1));
            }
        return text;
    }

    [GeneratedRegex(@"^(?:(?:it is|use|take|read|choose|pick|that is) )?(?:the )?(?:column )?(?<name>.+?)(?: column)?$", Loose)]
    private static partial Regex Named();

    /// <summary>One of the offered choices, by its name. A name that two choices share is not certain, so it's refused.</summary>
    private static AnswerReading Choice(JsonElement q, string text)
    {
        text = text.Trim(' ', '.', '!');
        var names = new[] { text, Named().Match(text).Groups["name"].Value }.Select(n => n.Trim(' ', '"', '\'', '“', '”')).ToArray();
        var choices = q.GetProperty("choices").EnumerateArray().ToArray();
        var named = names.Select(n => choices.Where(c => string.Equals(c.GetProperty("label").GetString(), n, StringComparison.OrdinalIgnoreCase)
                                                      || string.Equals(c.GetProperty("value").GetString(), n, StringComparison.OrdinalIgnoreCase)).ToArray()).FirstOrDefault(c => c.Length == 1);
        if (named is null) return new(null, $"Verity couldn't match that to one choice, so nothing was saved. Write a choice as it is shown, such as “{choices[0].GetProperty("label").GetString()}”.");
        var decision = new JsonObject { ["choice"] = named[0].GetProperty("value").GetString() };
        return new(decision, Describe(q, JsonSerializer.SerializeToElement(decision)));
    }

    private static AnswerReading Dates(JsonElement q, string text)
    {
        var allowed = Strings(q, "allowed");
        var single = q.GetProperty("kind").GetString() == "single";
        text = text.Trim(' ', '.', '!');
        string[]? formats = null;
        if (Unknown().IsMatch(text) || Aside().Match(text) is { Success: true } a && !a.Groups["what"].Value.StartsWith('«') || PutAside().IsMatch(text)) formats = [];
        else if (First().Match(text) is { Success: true } first)
            formats = [.. allowed.Where(f => f.StartsWith(first.Groups["first"].Value.Equals("day", StringComparison.OrdinalIgnoreCase) ? "DD/" : "MM/", StringComparison.Ordinal)
                                          || f.StartsWith(first.Groups["first"].Value.Equals("day", StringComparison.OrdinalIgnoreCase) ? "DD-" : "MM-", StringComparison.Ordinal))];
        else if (!single && text.ToLowerInvariant() is "all" or "all of them" or "all of these" or "rewrite all" or "rewrite them all") formats = allowed;
        else if (allowed.FirstOrDefault(f => string.Equals(f, text, StringComparison.OrdinalIgnoreCase)) is { } named) formats = [named];
        if (formats is null || formats.Length == 0 && First().IsMatch(text))
            return new(null, single ? "Write “day first”, “month first” or “leave them unchanged”." : $"Write “all of them”, “none of them” or one of {Or(allowed)}.");
        var decision = new JsonObject { ["formats"] = new JsonArray([.. formats.Select(f => JsonValue.Create(f))]) };
        return new(decision, Describe(q, JsonSerializer.SerializeToElement(decision)));
    }

    /// <summary>What a decision does, in words. The same for a typed answer and a chosen one.</summary>
    public static string Describe(JsonElement q, JsonElement decision)
    {
        if (q.GetProperty("subject").GetString() == "spelling")
            return string.Join(" ", Found(q).Select(f => decision.GetProperty("map").GetProperty(f.Value) is { ValueKind: JsonValueKind.String } to
                ? $"“{f.Value}” becomes {to.GetString()} in {Rows(f.Count)}." : $"“{f.Value}” isn't changed, and {Rows(f.Count)} will be set aside."));
        if (q.GetProperty("subject").GetString() != "date")
            return q.GetProperty("choices").EnumerateArray().Single(c => c.GetProperty("value").GetString() == decision.GetProperty("choice").GetString()).GetProperty("says").GetString()!;
        var formats = Strings(decision, "formats");
        if (formats.Length == 0) return "These dates aren't changed, and their rows will be set aside.";
        if (q.GetProperty("kind").GetString() == "single") return $"The {(formats[0].StartsWith("DD", StringComparison.Ordinal) ? "day" : "month")} is read first. A date that doesn't exist that way is set aside.";
        var rest = Strings(q, "allowed").Except(formats).ToArray();
        return $"Dates written as {Or(formats, "and")} are rewritten as YYYY-MM-DD.{(rest.Length > 0 ? $" Rows with {Or(rest, "and")} will be set aside." : "")}";
    }

    private static string Hint(List<(string Value, int Count)> found, string[] allowed) =>
        $"Verity couldn't read that with certainty, so nothing was saved. Try “{found[0].Value} means {allowed[0]}” or “leave it unchanged”.";

    private static List<(string Value, int Count)> Found(JsonElement q) => [.. q.GetProperty("found").EnumerateArray().Select(f => (f.GetProperty("value").GetString()!, f.GetProperty("count").GetInt32()))];
    private static string[] Strings(JsonElement e, string name) => [.. e.GetProperty(name).EnumerateArray().Select(x => x.GetString()!)];
    private static string Rows(int n) => n == 1 ? "1 row" : $"{n.ToString("N0", CultureInfo.InvariantCulture)} rows";
    private static string Or(string[] names, string word = "or") => names.Length == 1 ? names[0] : $"{string.Join(", ", names[..^1])} {word} {names[^1]}";
}
