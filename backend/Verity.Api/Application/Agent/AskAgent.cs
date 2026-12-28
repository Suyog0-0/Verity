using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application.Agent;

/// <summary>A number Verity worked out from others that it had read. <c>Id</c> is what the headline cites.</summary>
public sealed record AgentCalculation(string Id, string Says, string Value);

/// <param name="Outcome">answered, unclear, refused or unavailable.</param>
/// <param name="Headline">Answered: a model's words, checked, with Verity's numbers in them. Otherwise only Verity's words.</param>
/// <param name="Evidence">Every query that ran, each as Ask itself shows it, with the exact numbers. Its place in the list is what the headline cites: r1, r2 and so on.</param>
/// <param name="Choices">Questions that Ask without AI can answer.</param>
/// <param name="Withheld">What the model wasn't shown. The person sees all of it.</param>
/// <param name="Failure">Why there is no answer, although it was allowed to ask.</param>
public sealed record AgentAnswer(string Question, string Outcome, string Headline, IReadOnlyList<AgentEvidence> Evidence, IReadOnlyList<AgentCalculation> Calculations, IReadOnlyList<string> Choices,
    IReadOnlyList<string> Notes, IReadOnlyList<string> Withheld, string? Failure = null, string? Provider = null, string? Model = null);
public sealed record AgentEvidence(string Id, AskAnswer Result);

/// <summary>
/// Questions that Ask's fixed rules can't read. A model chooses queries from fixed parts and words the answer. Verity checks and runs the queries, works out every number, and refuses a
/// text that claims something else. A person has to press for it, and nothing it does can write. Explained in docs/v3/architecture.md.
/// </summary>
public sealed partial class AskAgent(IAiGateway ai, AskEvidence evidence, TenantDb db, TimeProvider clock, ILogger<AskAgent> log)
{
    public const int MostReplies = 3; // a correction is one of them
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(30); // for the whole question
    public const string PromptVersion = "ask-agent-1";
    public static readonly string Prompt = SuggestionService.ReadPrompt(PromptVersion);

    private const string NoForecast = "Verity makes no forecasts. The data holds what was recorded until now.";
    private const string NoCause = "Your data doesn’t say why something happened. These are only the numbers that were counted.";

    /// <summary>Why this question can't go to a model, or null. Asked before anything is sent, and before the button is shown.</summary>
    public static string? Refusal(string question, DateOnly today) => Forecasts(question, today) ? NoForecast : AskContext.Problem(question);

    /// <summary>Asks about something that hasn't happened yet, or the fixed rules already declined it as a forecast. When a policy ends is recorded, so that isn't one.</summary>
    public static bool Forecasts(string question, DateOnly today) => AskReader.Read(question, today).Message == AskReader.NoForecast || Forecast.IsMatch(question)
        || !Recorded.IsMatch(question) && (Coming.IsMatch(question) || Years.Matches(question).Any(y => int.Parse(y.Value, CultureInfo.InvariantCulture) > today.Year));

    public async Task<AgentAnswer> AskAsync(Guid user, string? question, CancellationToken ct)
    {
        question = question?.Trim() ?? "";
        if (question.Length is < 3 or > AskService.MaxQuestion) throw ApiException.Invalid("invalid_question", $"Write a question of 3 to {AskService.MaxQuestion} characters.");
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        AgentAnswer Only(string outcome, string headline, string? failure = null) => new(question, outcome, headline, [], [], [], [], [], failure);
        if (!ai.IsAvailable) return Only("unavailable", "AI isn’t available. Ask still answers the questions it can read by its own rules.", "disabled");
        if (Refusal(question, today) is { } no) return Only("refused", no);

        using var late = new CancellationTokenSource(Longest, clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, late.Token);
        try
        {
            return await RunAsync(user, question, today, limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Only("unavailable", Failed, "out_of_time");
        }
        catch (QueryRejected e)
        {
            log.LogWarning("A query of the Ask agent was refused: {Reason}", e.Message); // names columns and rules, never a value
            return Only("unavailable", Failed, "query_refused");
        }
    }

    private const string Failed = "AI couldn’t answer that this time, so there is no answer. Nothing was guessed.";

    private async Task<AgentAnswer> RunAsync(Guid user, string question, DateOnly today, CancellationToken ct)
    {
        var context = AskContext.Of(user, question, today).Context!; // Refusal looked at it
        var seen = new Read();
        var (id, corrected) = (Guid.NewGuid(), false);
        IReadOnlyList<string>? problems = null;
        AgentAnswer Say(string outcome, string headline, string? failure = null) => new(question, outcome, headline, [], [], [], [], [], failure);

        for (var left = MostReplies; left > 0; left--)
        {
            var result = await ai.AskAsync<Step>(user, new(AiPurpose.Ask, null, id, PromptVersion, Prompt, AiInput.Of(context, left, problems)), ct);
            if (result.Failure is { } f and not AiFailure.InvalidResponse) return Say("unavailable", Failed, DataSummary.Named(f));
            problems = result.Value is { } value ? Problems(value, question, today, context, seen) : [Contract.NoStructure];
            if (problems.Count > 0)
            {
                log.LogWarning("A reply for question {Id} was refused: {Problems}", id, string.Join("; ", problems)); // Verity's own words
                if (corrected) break; // one correction for a question, as in the benchmark plan
                corrected = true;
                continue;
            }
            var step = result.Value!;
            if (step.Action == StepAction.Refuse) return Say("refused", context.Withheld.Count == 0 ? "The loaded customers, policies and claims can’t answer that." // its own reason could be invented
                : "The AI wasn’t shown enough to answer that, because too few people are behind some of the numbers. Ask about larger groups.") with { Withheld = context.Withheld };
            if (step.Action == StepAction.Ask) return Say("unclear", "That can mean several things. Choose one, or change the question.") with { Choices = [.. step.Choices.Select(c => Schema.Write(Contract.ToQuery(c))).Distinct()] };
            if (step.Action == StepAction.Tools)
            {
                foreach (var call in step.Calls) await UseAsync(call);
                continue;
            }
            var (provider, model) = await db.RunAsync(user, async c => (await c.QueryAsync("select provider, model from app.ai_calls where id = $1", r => (r.GetString(0), r.GetString(1)), ct, result.CallId!.Value))[0], ct);
            return new(question, "answered", Contract.Place.Replace(Unit.Replace(step.Say, "$1"), m => seen.Written(m.Value[1..^1])),
                [.. seen.Queries.Select(q => new AgentEvidence(q.Key, AskService.Answer(Schema.Write(q.Value.Query), q.Value.Query, q.Value.Rows)))],
                [.. seen.Calculations.Select(c => new AgentCalculation(c.Key, Said(c.Value), seen.Number(c.Key)))], [], Why.IsMatch(question) ? [NoCause] : [], context.Withheld, Provider: provider, Model: model);
        }
        return Say("unavailable", Failed, "invalid_response");

        async Task UseAsync(ToolCall call)
        {
            if (call.Calculation is { } sum)
            {
                context.Calculate(sum);
                seen.Calculations[call.Id] = sum;
                seen.Cells[call.Id] = [new("", Contract.Work(seen.Cells, sum))];
                return;
            }
            var query = Contract.ToQuery(call.Query!);
            var rows = await evidence.AddAsync(context, query, ct);
            seen.Queries[call.Id] = (query, rows);
            seen.Cells[call.Id] = [.. rows.Rows.Select(r => new Cell(string.Join(", ", r.Take(query.By.Count)), r[query.By.Count] as double?))];
        }
    }

    private static string Said(CalculationArgs c) => c.Kind switch
    {
        CalculationKind.Difference => $"{c.Left} less {c.Right}",
        CalculationKind.PercentChange => $"Change from {c.Left} to {c.Right}",
        _ => $"{c.Left} as a part of {c.Right}",
    };

    /// <summary>The exact results of one question, for the person. A model never gets anything from here.</summary>
    internal sealed class Read
    {
        public Dictionary<string, (AskQuery Query, AskRows Rows)> Queries { get; } = [];
        public Dictionary<string, CalculationArgs> Calculations { get; } = [];
        public Dictionary<string, Cell[]> Cells { get; } = [];

        public double? Value(string reference) => Contract.Find(Cells, reference) is [{ Value: { } value }] ? value : null;
        /// <summary>The queries behind a place, also through a calculation.</summary>
        public IEnumerable<string> Behind(string reference) => reference.Split('.')[0] is var id && Calculations.TryGetValue(id, out var c) ? Behind(c.Left).Concat(Behind(c.Right)) : [id];

        public string Number(string reference)
        {
            var id = reference.Split('.')[0];
            if (Value(reference) is not { } value) return "no number";
            if (Calculations.TryGetValue(id, out var c) && c.Kind != CalculationKind.Difference) return Math.Round(value, 1).ToString("N1", CultureInfo.InvariantCulture) + "%";
            var (query, rows) = Queries[Behind(reference).First()];
            return AskService.Shown(value, AskService.Written(rows)[query.By.Count]);
        }
        /// <summary>With its group and its source, both written by Verity, so that a number put in the wrong place can be seen.</summary>
        public string Written(string reference) => $"{Number(reference)}{(reference.Split('.', 2) is [_, var group] ? $" ({group})" : "")} [{reference.Split('.')[0]}]";
    }

    // ---------- What a reply may say ----------
    private const string Again = "a query runs only once, so use the result you have", InOrder = "number the calls r1, r2 and so on, in order", Future = "that period hasn't happened yet", OneNumber = "each place must be one number, such as {r1.North}",
        OnlyTheirWords = "a word is neither in the query behind a number nor on the list. Don't add causes, guesses or anything else", OneClaim = "make one comparison at a time",
        Turned = "the query says no, other or expired, and the text doesn't", Wrong = "the comparison isn't what the numbers say, or it can't be known from them";
    public static readonly FrozenSet<string> Known = [.. Contract.Known, Again, InOrder, Future, OneNumber, OnlyTheirWords, OneClaim, Turned, Wrong];

    private static readonly FrozenDictionary<string, string> Moves = new Dictionary<string, string>
    {
        ["rose"] = "rose risen rise increased increase grew grown", ["fell"] = "fell fallen fall decreased decrease dropped drop",
        ["more"] = "more higher greater larger bigger above", ["less"] = "fewer lower less smaller below",
        ["most"] = "most highest largest greatest biggest", ["least"] = "fewest lowest least smallest",
    }.SelectMany(m => m.Value.Split(' ').Select(w => (w, m.Key))).ToFrozenDictionary(m => m.w, m => m.Key);

    /// <summary>Words that only join. No cause, no "not", no "only" or "all", no yes or no, and nothing that somebody did.</summary>
    private static readonly FrozenSet<string> Joining = Explanations.Words(
        "the a an of in for to and or that this these those it its they them their there here is are was were be has have had with without from by on at as than while compared between per each number numbers share part comes come came year quarter month group").Select(Stem).ToFrozenSet();

    private static readonly string[] Turning = ["no", "other", "expired"];

    private static string Stem(string word) => word.EndsWith("ies", StringComparison.Ordinal) ? word[..^3] + "y" : word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) ? word[..^1] : word;

    internal static List<string> Problems(Step step, string question, DateOnly today, AskContext context, Read seen)
    {
        // Against what the model saw. So it can't name a group that was withheld.
        var problems = Contract.Check(JsonSerializer.Serialize(step, Contract.Json), question, Prompt, context.Cells()).Problems.ToList();
        if (problems.Count > 0) return [.. problems.Distinct()];
        if (step.Calls.Index().Any(c => c.Item.Id != $"r{context.Used + c.Index + 1}")) return [InOrder];
        var queries = seen.Queries.Values.Select(q => q.Query).Concat(step.Calls.Select(c => c.Query).OfType<QueryArgs>().Select(Contract.ToQuery)).Select(Schema.Write).ToList();
        if (queries.Distinct().Count() < queries.Count) return [Again];
        if (step.Calls.Select(c => c.Query).Concat(step.Choices).OfType<QueryArgs>().Any(q => q.Period is { Field: PeriodField.ClaimDate or PeriodField.JoinDate or PeriodField.StartDate, From: { } from } && from > today)) return [Future];
        return step.Action == StepAction.Answer && Claim(step, context, seen) is { } wrong ? [wrong] : [];
    }

    private static string? Claim(Step step, AskContext context, Read seen)
    {
        var places = Contract.Places(step.Say).ToList();
        var said = Unit.Replace(step.Say, "$1"); // Verity writes the unit
        var text = Contract.Place.Replace(said, " ");
        if (places.Any(p => seen.Value(p) is null || Contract.Find(context.Cells(), p) is not [_])) return OneNumber;
        if (text.Any(char.IsDigit)) return "write no numbers yourself"; // not even a year: which one a number belongs to stands beside it
        if (text.Any(c => !(char.IsAsciiLetter(c) || " .,:;()'’-".Contains(c)))) return OnlyTheirWords;

        var behind = places.SelectMany(seen.Behind).Distinct().ToList();
        var theirs = behind.SelectMany(id => Explanations.Words($"{Schema.Write(seen.Queries[id].Query)} {seen.Queries[id].Rows.Columns[seen.Queries[id].Query.By.Count].Name.Replace('_', ' ')}")).Concat(places.SelectMany(p => Explanations.Words(p.Split('.', 2)[^1]))).Select(Stem).ToHashSet();
        var words = Explanations.Words(text).ToList();
        if (words.Any(w => !Moves.ContainsKey(w) && !Joining.Contains(Stem(w)) && !theirs.Contains(Stem(w)))) return OnlyTheirWords;
        if (Turning.Any(w => theirs.Contains(w) && !words.Contains(w))) return Turned; // "customers with claims" for a query about customers with no claims

        // Whatever compares is worked out again from the exact numbers.
        var moves = words.Where(Moves.ContainsKey).Select(w => Moves[w]).Distinct().ToList();
        if (moves.Count > 1) return OneClaim;
        var rose = step.Verdict switch { Verdict.Rose => "rose", Verdict.Fell => "fell", _ => null };
        if (rose is not null && moves is [var word] && word != rose) return Wrong;
        return (moves.FirstOrDefault() ?? rose) switch
        {
            null => null,
            "rose" or "fell" => Changed((moves.FirstOrDefault() ?? rose) == "rose", places, said, seen) ? null : Wrong,
            "more" or "less" => places.Count == 2 && Than(said, places[0], places[1]) && SameKind(places[0], places[1], seen) && (moves[0] == "more" ? seen.Value(places[0]) > seen.Value(places[1]) : seen.Value(places[0]) < seen.Value(places[1])) ? null : Wrong,
            var end => Extreme(end == "most", places, context, seen) ? null : Wrong,
        };
    }

    /// <summary>The first number belongs to what stands before "than", and the second to what stands after it. By the names of the groups, or else by the places.</summary>
    private static bool Than(string said, string a, string b)
    {
        if (Regex.Split(Contract.Place.Replace(said, " "), @"\bthan\b", Ignore) is not [var before, var after]) return false;
        bool Names(string text, string place) => place.Split('.', 2) is [_, var name] && Regex.IsMatch(text, $@"\b{Regex.Escape(name)}\b", Ignore);
        if (a.Split('.', 2)[^1] != b.Split('.', 2)[^1] && new[] { before, after }.Any(t => Names(t, a) || Names(t, b))) return Names(before, a) && !Names(before, b) && Names(after, b) && !Names(after, a);
        var than = said.IndexOf(" than ", StringComparison.OrdinalIgnoreCase);
        return said.IndexOf($"{{{a}}}", StringComparison.Ordinal) < than && said.IndexOf($"{{{b}}}", StringComparison.Ordinal) > than;
    }

    private static bool SameKind(string a, string b, Read seen) =>
        seen.Queries.TryGetValue(a.Split('.')[0], out var x) && seen.Queries.TryGetValue(b.Split('.')[0], out var y) && x.Query.Measure == y.Query.Measure; // records: the same parts mean the same

    /// <summary>One group is the highest or lowest, and the model could know it: every group was shown, and nothing was cut off at that end.</summary>
    private static bool Extreme(bool most, List<string> places, AskContext context, Read seen)
    {
        if (places is not [var place] || place.Split('.', 2) is not [var id, var name] || !seen.Queries.TryGetValue(id, out var read)) return false;
        var cells = seen.Cells[id];
        if (read.Query.Top is not null && read.Query.Order != (most ? Order.High : Order.Low) || cells.Length < 2 || cells.Any(c => c.Value is null) || !context.Results.Single(r => r.Id == id).Complete) return false;
        var end = most ? cells.Max(c => c.Value) : cells.Min(c => c.Value);
        return cells.Where(c => c.Value == end).ToList() is [var only] && only.Label == name; // a tie has no highest
    }

    /// <summary>A change was worked out from an earlier to a later period, of the same thing, and it goes that way. "from" stands before the earlier number and "to" before the later one.</summary>
    private static bool Changed(bool up, List<string> places, string said, Read seen)
    {
        var changes = seen.Calculations.Where(c => c.Value.Kind == CalculationKind.PercentChange && places.All(p => p == c.Key || p == c.Value.Left || p == c.Value.Right)).ToList();
        return changes is [var change] && seen.Value(change.Key) is { } percent && percent != 0 && percent > 0 == up
            && When(change.Value.Left, seen) is { } from && When(change.Value.Right, seen) is { } to && from.What == to.What && string.CompareOrdinal(from.Period, to.Period) < 0
            && Contract.Place.Matches(said).All(m => m.Value[1..^1] is var place && (place == change.Key || said[..m.Index].TrimEnd().EndsWith(place == change.Value.Left ? " from" : " to", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The period of a number, in a form that can be ordered, and everything else about its query.</summary>
    private static (string Period, string What)? When(string reference, Read seen)
    {
        if (!seen.Queries.TryGetValue(reference.Split('.')[0], out var read)) return null;
        var query = read.Query;
        if (query.By is [{ Grain: { } grain, Field: var by }] && reference.Split('.', 2) is [_, var label]) return (label, $"{grain} {by} {Schema.Write(query with { By = [], Order = Order.None, Top = null })}");
        var times = query.Where.Where(f => f is During or Cover).ToList();
        var start = times is [During { From: { } d }] ? d : times is [Cover c] ? c.From : (DateOnly?)null;
        var length = times is [During { From: { } a, Before: { } b }] ? b.DayNumber - a.DayNumber : times is [Cover e] ? e.Before.DayNumber - e.From.DayNumber : 0;
        if (start is not { } day || length == 0) return null;
        // A leap year or a month of 31 days is still the same length: years, quarters and months are told apart by their rounded number of months.
        var field = times[0] is During { Field: var f } ? f.ToString() : "in force";
        return (day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), $"{Math.Round(length / 30.44)} {field} {(reference.Split('.', 2) is [_, var group] ? group : "")} {Schema.Write(query with { Where = [.. query.Where.Except(times)] })}");
    }

    private const RegexOptions Ignore = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:forecast\w*|predict\w*|project(?:ion|ions|ed)|extrapolat\w*|future|outlook)\b", Ignore)] private static partial Regex Forecast { get; }
    [GeneratedRegex(@"\b(?:will|going to|expect(?:ed)?|next (?:year|month|quarter|week)|coming (?:year|month|quarter)s?|upcoming|tomorrow)\b", Ignore)] private static partial Regex Coming { get; }
    [GeneratedRegex(@"\b(?:ends?|ending|expir\w*|run(?:s|ning)? out|in force|active|renew\w*)\b", Ignore)] private static partial Regex Recorded { get; }
    [GeneratedRegex(@"(\{[^{}]*\})\s*(?:%|percent\b)", Ignore)] private static partial Regex Unit { get; }
    [GeneratedRegex(@"\b20[0-9]{2}\b")] private static partial Regex Years { get; }
    [GeneratedRegex(@"\b(?:why|reasons?|causes?|caused|because|explain|explains|due to)\b", Ignore)] private static partial Regex Why { get; }
}
