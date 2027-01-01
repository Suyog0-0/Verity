using System.Text.RegularExpressions;

namespace Verity.Api.Application;

/// <summary>
/// "And by gender?" after "How many customers are there by region?": a follow-up changes one part of the query before it, and nothing else. The rest of the sentence is read by <see cref="AskReader"/>
/// as if it stood in a whole question about the same records, so there is no second set of rules. If it isn't clear what changes, Verity says so. It never fills in a part by guessing.
/// </summary>
public static partial class AskFollowUp
{
    private const string Cannot = "Verity can’t tell what to change in your last question. Write the whole question, please.";

    /// <param name="after">The question before it, as Verity wrote it in its answer.</param>
    /// <returns>Null: this is no follow-up, so it is read on its own.</returns>
    public static Reading? Read(string question, string? after, DateOnly today)
    {
        var text = string.Join(' ', AskReader.Split(question)).Replace(" ,", "");
        if (after is null || !Begins.IsMatch(text) || Whole.IsMatch(text)) return null;
        var clear = Cue.IsMatch(text);
        var (also, rest) = (Also.IsMatch(text), Cue.Replace(Ends.Replace(text, ""), ""));
        if (!clear && AskReader.Read(question, today).Query is not null) return null;
        if (rest.Length == 0 || AskReader.Read(after, today).Query is not { } last) return new(null, Cannot);

        if (Kinds.Match(rest) is { Success: true } kind)
        {
            Measure? measure = kind.Groups["count"].Success ? new Count(last.Measure.Of) : last.Measure is not Calculation c ? null
                : c with { Aggregate = kind.Groups["a"].Value switch { "average" or "mean" => Aggregate.Average, "total" or "sum" => Aggregate.Total, "median" => Aggregate.Median, "highest" or "largest" or "maximum" => Aggregate.Largest, _ => Aggregate.Smallest } };
            return measure is not null && AskReader.Valid(last with { Measure = measure }) is { } other ? new(other) : new(null, Cannot);
        }
        var records = Schema.Plural(last.Measure is Per per ? per.What : last.Measure.Of);
        var change = new[] { $"number of {records} {rest}", $"number of {records} in {rest}", $"number of {records} for {rest}", $"number of {rest}" }.Select(q => AskReader.Read(q, today).Query)
            .FirstOrDefault(q => q is { Measure: Count, Top: null } && q.Measure.Of == (last.Measure is Per p ? p.What : last.Measure.Of) && (q.By.Count > 0) != (q.Where.Count > 0));
        if (change is null) return AskReader.Read(rest, today).Query is { } alone ? new(null, "Verity can’t tell how that changes your last question. Do you mean it as a new one?", [alone], true) : new(null, Cannot);
        if (change.By.Count > 0)
        {
            var (instead, both) = (AskReader.Valid(last with { By = change.By }), last.By.Count == 1 && !last.By.Contains(change.By[0]) ? AskReader.Valid(last with { By = [.. last.By, .. change.By] }) : null);
            if (Instead.IsMatch(text) || both is null) return instead is null ? new(null, Cannot) : new(instead);
            return also ? new(both) : new(null, "Do you want that in place of the groups before, or as well?", [.. new[] { instead, both }.OfType<AskQuery>()], true);
        }
        // A limit takes the place of the one on the same field. What a share is made of can't be changed like that.
        if (last.Measure is Share share && share.Conditions.Any(s => change.Where.Any(w => About(w).Equals(About(s))))) return new(null, Cannot);
        return AskReader.Valid(last with { Where = [.. last.Where.Where(w => !change.Where.Any(n => About(n).Equals(About(w)))), .. change.Where] }) is { } changed ? new(changed) : new(null, Cannot);
    }

    /// <summary>What a limit is about. Two about the same thing exclude each other.</summary>
    private static object About(Filter filter) => filter switch { Is f => f.Field, Number f => f.Field, During f => f.Field, Has f => f.Entity, _ => filter.GetType() };

    private const string Starts = "and|ok|okay|now|then|so|but|what about|how about|only|just|the same|same|also|as well";
    [GeneratedRegex($@"^(?:{Starts}|by|per|for|in|since|before|after)(?!\S)", RegexOptions.CultureInvariant)] private static partial Regex Begins { get; }
    [GeneratedRegex($@"^(?:(?:{Starts})(?!\S) ?)+", RegexOptions.CultureInvariant)] private static partial Regex Cue { get; }
    [GeneratedRegex(@"(?<!\S)(?:also|as well|too|add)(?!\S)", RegexOptions.CultureInvariant)] private static partial Regex Also { get; }
    [GeneratedRegex(@"(?<!\S)(?:instead|now)(?!\S)", RegexOptions.CultureInvariant)] private static partial Regex Instead { get; }
    [GeneratedRegex(@" (?:instead|too|as well|please|then|only)$", RegexOptions.CultureInvariant)] private static partial Regex Ends { get; }
    /// <summary>It says itself what it asks for.</summary>
    [GeneratedRegex(@"(?<!\S)(?:how (?:many|much|old|often|do|did|does|has|have)|which|who|whose|why|when|where|number of|show|list|compare|is|are|was|were|do|does|did)(?!\S)", RegexOptions.CultureInvariant)] private static partial Regex Whole { get; }
    [GeneratedRegex(@"^(?:the )?(?:(?<a>average|mean|total|sum|median|highest|largest|maximum|lowest|smallest|minimum)|(?<count>number|count))(?: (?:one|value|number))?$", RegexOptions.CultureInvariant)] private static partial Regex Kinds { get; }
}
