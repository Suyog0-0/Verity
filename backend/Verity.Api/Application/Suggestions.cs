using System.Collections.Frozen;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Verity.Api.Application;

// ---------- What a model may reply. The gateway refuses any other field, name or type ----------
public enum AiWarning { LooksInconsistent, LooksWrong, LooksPersonal, OtherDataset, NotSupported }

/// <param name="Version">Of this structure. It changes with every change here.</param>
public sealed record SuggestionReply(int Version, SuggestedAnswer[] Answers, SuggestedMeaning[] Meanings, UnclearQuestion[] Unclear, SuggestedWarning[] Warnings);

/// <param name="Confidence">The model's own estimate from 0 to 1. Nobody measured it, and nothing depends on it.</param>
public sealed record SuggestedAnswer(string Question, string[] Choices, AiOperation Operation, string[] Evidence, string Reason, double Confidence);
/// <param name="Ask">One question that confirms the whole group.</param>
public sealed record SuggestedMeaning(string Question, ValueMeaning[] Values, AiOperation Operation, string Ask, string[] Evidence, string Reason, double Confidence);
/// <param name="Value">From a model: what Verity read. For the person: the value in their file.</param>
public sealed record ValueMeaning(string Value, string Means);
public sealed record UnclearQuestion(string Question, string Ask, string Reason);
public sealed record SuggestedWarning(AiWarning Kind, string[] Evidence, string Reason);

/// <summary>Decides whether a reply may be shown. One fault refuses all of it, because a reply that breaks one rule can't be trusted with the others.</summary>
public static partial class SuggestionCheck
{
    public const int Version = 2;
    public const string NoStructure = "the reply didn't have the required structure";
    private const int MostProblems = 10;
    internal const int MostText = 240;

    private const string WrongVersion = "version must be 2", TooMany = "there are more entries than questions", TooManyWarnings = "there are more than 20 warnings", Belongs = "a question about values belongs in meanings",
        NoChoice = "no choice is named. Name one, or put the question only in unclear", Repeated = "the same choice is named twice", OneChoice = "this question takes one choice, and several are named. Name the one that the facts support, or put the question only in unclear", NotOffered = "a choice isn't one of those offered", WrongOperation = "the operation doesn't belong to the choice", UsedTwice = "the same column is already used for another field",
        NotValues = "this question isn't about values", MustMap = "the operation must be map_values", NotListed = "a value isn't one of those listed", TwoMeanings = "a value has two meanings", WrongMeaning = "a meaning isn't one of those allowed",
        NoQuestion = "there is no such question", Settled = "this question already has an entry. Keep one: answered, or unclear if several choices could be right", NoEvidence = "evidence must name between 1 and 12 facts from the input", OtherEvidence = "no evidence is about the column or field itself",
        WrongConfidence = "confidence must be between 0 and 1", WrongText = "write 1 to 240 characters of plain text, without line breaks, links, code or SQL";
    private static readonly FrozenSet<string> Known = [NoStructure, WrongVersion, TooMany, TooManyWarnings, Belongs, NoChoice, Repeated, OneChoice, NotOffered, WrongOperation, UsedTwice, NotValues, MustMap, NotListed, TwoMeanings, WrongMeaning, NoQuestion, Settled, NoEvidence, OtherEvidence, WrongConfidence, WrongText];

    /// <summary>Whether a text is one that <see cref="Problems"/> can write. Only such a text goes back to a model.</summary>
    public static bool IsOwn(string problem) => Known.Contains(Place.Replace(problem, "", 1));

    /// <summary>What is wrong, in Verity's own words and never in the model's. Empty: it may be shown.</summary>
    public static List<string> Problems(SuggestionReply reply, DataSummary summary)
    {
        // The gateway's strict parser refuses a null field, but lets null through inside a list. That breaks the structure too, so nothing else is looked at.
        if (NullIn(reply.Answers, reply.Meanings, reply.Unclear, reply.Warnings) || reply.Answers.Any(a => NullIn(a.Choices, a.Evidence))
            || reply.Meanings.Any(m => NullIn(m.Values, m.Evidence)) || reply.Warnings.Any(w => NullIn(w.Evidence))) return [NoStructure];

        var problems = new List<string>();
        var (questions, facts) = (summary.Questions.ToDictionary(q => q.Id), summary.Facts.ToDictionary(f => f.Id));
        var (settled, sources) = (new HashSet<string>(), new HashSet<string>());

        if (reply.Version != Version) problems.Add(WrongVersion);
        if (reply.Answers.Length + reply.Meanings.Length + reply.Unclear.Length > questions.Count) problems.Add(TooMany);
        if (reply.Warnings.Length > 20) problems.Add(TooManyWarnings);

        foreach (var (a, at) in reply.Answers.Select((a, i) => (a, At("answers", i, a.Question))))
        {
            if (Question(a.Question, at) is not { } q) continue;
            string[]? about = null; // after a refused choice nobody can say which column the evidence should be about
            if (q.Kind == "values") problems.Add($"{at}: {Belongs}");
            else if (a.Choices.Length == 0) problems.Add($"{at}: {NoChoice}");
            else if (a.Choices.Distinct().Count() != a.Choices.Length) problems.Add($"{at}: {Repeated}");
            else if (a.Choices.Length > 1 && !q.Several) problems.Add($"{at}: {OneChoice}");
            else if (a.Choices.Any(c => !q.Choices.ContainsKey(c))) problems.Add($"{at}: {NotOffered}");
            else if (a.Choices.Any(c => q.Choices[c] != a.Operation)) problems.Add($"{at}: {WrongOperation}");
            else if (q.Kind == "column")
            {
                about = AboutChoice(q, a);
                if (a.Operation is AiOperation.TakeColumn or AiOperation.ConvertUnit && !sources.Add(about[0])) problems.Add($"{at}: {UsedTwice}");
            }
            else about = AboutChoice(q, a);
            Grounds(a.Evidence, about, a.Reason, a.Confidence, at);
        }
        foreach (var (m, at) in reply.Meanings.Select((m, i) => (m, At("meanings", i, m.Question))))
        {
            if (Question(m.Question, at) is not { } q) continue;
            if (q.Kind != "values") problems.Add($"{at}: {NotValues}");
            else if (m.Operation != AiOperation.MapValues) problems.Add($"{at}: {MustMap}");
            else if (m.Values.Length == 0 || m.Values.Any(v => !q.Values.ContainsKey(v.Value))) problems.Add($"{at}: {NotListed}");
            else if (m.Values.Select(v => v.Value).Distinct().Count() != m.Values.Length) problems.Add($"{at}: {TwoMeanings}");
            else if (m.Values.Any(v => !q.Means.Contains(v.Means))) problems.Add($"{at}: {WrongMeaning}");
            Words(m.Ask, $"{at}.ask");
            Grounds(m.Evidence, [$"{q.Dataset}.{q.Field}"], m.Reason, m.Confidence, at);
        }
        foreach (var (u, at) in reply.Unclear.Select((u, i) => (u, At("unclear", i, u.Question))))
        {
            if (Question(u.Question, at) is null) continue;
            Words(u.Ask, $"{at}.ask");
            Words(u.Reason, $"{at}.reason");
        }
        foreach (var (w, at) in reply.Warnings.Select((w, i) => (w, $"warnings[{i}]")))
            Grounds(w.Evidence, null, w.Reason, 1, at);
        return problems.Count > MostProblems ? problems[..MostProblems] : problems;

        // The model doesn't see its reply again, so a place alone would say little. An id that Verity didn't give out is never repeated.
        string At(string list, int i, string question) => (questions.ContainsKey(question) ? $"{question} in " : "") + $"{list}[{i}]";

        SummaryQuestion? Question(string id, string at)
        {
            if (!questions.TryGetValue(id, out var q)) problems.Add($"{at}: {NoQuestion}"); // also one of another batch: only this batch's questions exist here
            else if (!settled.Add(id)) problems.Add($"{at}: {Settled}");
            else return q;
            return null;
        }

        void Grounds(string[] evidence, string[]? about, string reason, double confidence, string at)
        {
            if (evidence.Length is 0 or > 12 || evidence.Any(e => !facts.ContainsKey(e))) problems.Add($"{at}: {NoEvidence}");
            else if (about is not null && !evidence.Any(e => facts[e].About.Any(about.Contains))) problems.Add($"{at}: {OtherEvidence}");
            if (confidence is not (>= 0 and <= 1)) problems.Add($"{at}: {WrongConfidence}");
            Words(reason, $"{at}.reason");
        }

        void Words(string text, string at)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > MostText || !Plain.IsMatch(text) || Command.IsMatch(text)) problems.Add($"{at}: {WrongText}");
        }
    }

    private static bool NullIn(params object?[][] lists) => lists.Any(l => l.Contains(null));

    [GeneratedRegex(@"\A(?:q[0-9]{1,4} in )?(?:answers|meanings|unclear|warnings)\[[0-9]{1,4}\](?:\.(?:ask|reason))?: ")] private static partial Regex Place { get; }
    /// <summary>What evidence for an answer has to be about: the chosen column, or else the field. A fact about another column says nothing about this one.</summary>
    public static string[] AboutChoice(SummaryQuestion q, SuggestedAnswer a) => q.Kind == "column" ? [.. Column.Matches(a.Choices[0]).Select(c => $"{q.Dataset}.{c.Value}")] : [$"{q.Dataset}.{q.Field}"];

    [GeneratedRegex("c[0-9]+")] private static partial Regex Column { get; }
    // Letters, digits, spaces and the marks of ordinary sentences. No brackets, slashes in pairs, equals signs, semicolons or line breaks, so no link, markup or code.
    [GeneratedRegex(@"^(?!.*//)[\p{L}\p{N} .,:?!'""“”‘’()/%&+_–-]+\z")] private static partial Regex Plain { get; }
    [GeneratedRegex(@"\b(?:select\b.+\bfrom|insert\s+into|delete\s+from|update\b.+\bset|(?:drop|alter|create|truncate)\s+(?:table|schema|role|function|database)|union\s+select|import\s+\w+|(?:exec|eval|system)\s*\(|www\.)", RegexOptions.IgnoreCase)]
    private static partial Regex Command { get; }
}

// ---------- What the website receives ----------
/// <param name="Available">False: AI is off or has no provider. Then nothing about suggestions is shown, and V2's questions work as always.</param>
/// <param name="Status">none, working, ready or failed, for exactly the questions that are open now. Or kept_back: the privacy filter left nothing to ask about.</param>
/// <param name="Provider">Who made it. A test's provider calls itself fake, and the website then says that no AI was involved.</param>
/// <param name="Left">How many more times suggestions can be made for this preparation.</param>
public sealed record SuggestionsView(bool Available, string Status, string? Failure = null, string? Provider = null, string? Model = null, DateTimeOffset? CreatedAt = null, int Left = 0, string[]? Withheld = null, SuggestionView[]? Items = null);

/// <param name="Kind">answer, meaning, unclear or warning.</param>
/// <param name="From">What it is about, in the words of the person's own file.</param>
/// <param name="Evidence">Verity's measurements, not the model's words.</param>
/// <param name="Uses">The answers it would give to V2's questions. Nothing is answered until a person says so.</param>
/// <param name="Unused">Values V2 has no question about, so nothing can be done with their meaning yet.</param>
/// <param name="Alike">Other columns with the same facts as the chosen one, so the choice is a guess and the person is told.</param>
/// <param name="Check">A column only: why a person has to look before they use it. Null: Verity has no doubt of its own, which proves nothing. Whoever approves the plan reads it there in place of the reason.</param>
public sealed record SuggestionView(string Kind, string Dataset, string Field, string[] From, ValueMeaning[] Values, string? Operation, string? Ask, string Reason, double? Confidence, string[] Evidence, SuggestionUse[] Uses, string[] Unused, string? Warning = null, string[]? Alike = null, string? Check = null);
public sealed record SuggestionUse(Guid Question, JsonNode Decision);

// ---------- What the worker writes into the plan ----------
/// <param name="Questions">Every question the model was told about, also those it didn't answer. When one of them no longer applies, none of this does.</param>
public sealed record PlanProposal(Guid[] Questions, ProposedAnswer[] Answers, ProposedNote[] Notes);
/// <param name="Says">What the answer would do, in Verity's words.</param>
/// <param name="Evidence">Verity's measurements, not the model's words.</param>
/// <param name="Alike">Other columns with the same facts, so the suggestion was a guess. The person who approves the plan has to see it too.</param>
public sealed record ProposedAnswer(Guid Question, string Operation, JsonNode Decision, string Says, string Reason, double Confidence, string[] Evidence, string[] Alike);
/// <param name="Says">The question the model would ask, or the kind of warning.</param>
public sealed record ProposedNote(string Kind, string Dataset, string Column, string Says, string Reason, string[] Evidence);
