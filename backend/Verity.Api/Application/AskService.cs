using System.Globalization;
using System.Text.RegularExpressions;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary><c>Text</c> is the value as the headline writes it.</summary>
public sealed record KeyNumber(string Label, double Value, string? Of, string Text);

/// <summary>
/// One real step of answering: <c>Stage</c> is "read", "check", "plan" or "run", and <c>State</c> is "active", "done" or "failed".
/// The browser sees these while it waits, so they never hold the question, the query, a result, or an error's own text.
/// </summary>
public sealed record AskStep(string Stage, string State);

/// <summary>
/// <c>Answered</c> is false when Verity didn't run a query; then only the headline and follow-ups are filled. With <c>Unclear</c> the
/// question had several meanings, and the follow-ups are those meanings.
/// </summary>
public sealed record AskAnswer(
    string Question, bool Answered, bool Unclear, string Headline, string Explanation, IReadOnlyList<KeyNumber> KeyNumbers, string? Chart,
    IReadOnlyList<AskColumn> Columns, IReadOnlyList<object?[]> Rows, bool Truncated, string? Sql, IReadOnlyList<string> FollowUps);

/// <summary>
/// Question in, checked answer out, all inside this API and its database: <see cref="AskReader"/> turns the question into a typed query,
/// <see cref="AskSql"/> writes the SQL, and every number shown is worked out here from the rows Postgres returned. No AI model or other
/// outside service is involved, and there is none to fall back to.
/// </summary>
public sealed partial class AskService(AskDb db, TimeProvider clock, ILogger<AskService> log)
{
    public const int MaxQuestion = 500;
    private const int MaxBars = 20;

    public async Task<AskAnswer> AskAsync(Guid user, string? question, CancellationToken ct, Action<AskStep>? tell = null)
    {
        question = question?.Trim() ?? "";
        if (question.Length is < 3 or > MaxQuestion) throw ApiException.Invalid("invalid_question", $"Write a question of 3 to {MaxQuestion} characters.");
        if (AskGate.Sensitive(question) is { } sensitive)
        {
            log.LogInformation("Ask question refused: it may hold an id, a contact detail or an exact day"); // never the question, nor which part of it
            throw ApiException.Invalid("question_refused", sensitive);
        }
        using var late = new CancellationTokenSource(TimeSpan.FromSeconds(30), clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, late.Token);
        try
        {
            return await AnswerAsync(user, question, tell, limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ApiException(504, "ask_timeout", "That took too long, so the question wasn’t answered. Try again, or ask something simpler.");
        }
    }

    private async Task<AskAnswer> AnswerAsync(Guid user, string question, Action<AskStep>? tell, CancellationToken ct)
    {
        var stage = "";
        // The stages follow each other, so the end of one is the start of the next.
        void Begin(string next)
        {
            if (stage != "") tell?.Invoke(new(stage, "done"));
            stage = next;
            if (next != "") tell?.Invoke(new(next, "active"));
        }
        Begin("read");
        var reading = AskReader.Read(question, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        if (reading.Query is not { } query)
        {
            Begin("");
            return new(question, false, reading.Unclear, reading.Message, "", [], null, [], [], false, null, [.. reading.Choices.Select(Schema.Write)]);
        }
        try
        {
            Begin("check");
            var (sql, values) = AskSql.Build(query);
            var result = await db.RunAsync(user, SqlCheck.Validate(sql), ct, Begin, values);
            var (headline, numbers) = Describe(result);
            Begin("");
            var shown = $"{sql}\n\n{string.Join("\n", values.Select((v, i) => $"${i + 1} = {(v is DateOnly day ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : Convert.ToString(v, CultureInfo.InvariantCulture))}"))}".TrimEnd();
            return new(question, true, false, headline, Explain(query), numbers, ChartFor(result), Written(result), result.Rows, result.Truncated, shown, Others(query));
        }
        catch (QueryRejected e)
        {
            tell?.Invoke(new(stage, "failed"));
            log.LogWarning("Ask query refused at {Stage}: {Reason}", stage, e.Message); // the reason names columns and rules, never a value
            throw new ApiException(422, "no_valid_query", "The database refused or stopped that query, so there’s no answer. Try a smaller question, such as one year or one region.");
        }
    }

    /// <summary>What was worked out, in fixed words, so that a question read differently than it was meant is easy to notice.</summary>
    public static string Explain(AskQuery query)
    {
        List<string> text = [$"Verity read this as: {Schema.Write(query)}."];
        if ((query.Where.OfType<During>().Any(d => d.Field == Field.ClaimDate) || query.By.Any(g => g.Field == Field.ClaimDate))
            && query.Where.Concat(query.Measure is Share s ? s.Conditions : []).OfType<Is>().Any(f => f.Field == Field.Status))
            text.Add("The time is that of the claim. The data doesn’t say when it was decided or paid.");
        if (query.Measure is Calculation { Field: Field.Premium }) text.Add("The premium is the agreed price of a policy for one year. It doesn’t show whether it was paid.");
        if (query.Measure is Share) text.Add("The share is worked out from the number of records, not from amounts.");
        if (query.Measure is Count && query.By.Any(g => Schema.Of(g.Field).Entity > query.Measure.Of)) text.Add($"One {Schema.Singular(query.Measure.Of)} can be in several groups, so the groups can add up to more than the total.");
        if (query.By.Any(g => g.Grain is not null) || query.By.Count > 1 || query is { By.Count: 1, Measure: not (Count or Split) }) text.Add("Groups without any records aren’t listed.");
        return string.Join(" ", text);
    }

    /// <summary>The same number, grouped by something else.</summary>
    private static IReadOnlyList<string> Others(AskQuery query) =>
        [.. new[] { Field.Region, Field.AgeGroup, Field.Type, Field.Status }.Where(f => query.By.All(g => g.Field != f)).Select(f => AskReader.Valid(query with { By = [new(f)], Top = null })).OfType<AskQuery>().Take(3).Select(Schema.Write)];

    /// <summary>
    /// The columns with how their numbers are written, so the headline, chart and table all agree: one number of decimals
    /// per column, and enough of them that a small value never reads as zero.
    /// </summary>
    public static IReadOnlyList<AskColumn> Written(AskRows result) => result.Columns.Select((column, i) =>
    {
        if (column.Type != "number") return column;
        var smallest = result.Rows.Select(r => r[i]).OfType<double>().Where(v => v % 1 != 0).Select(Math.Abs).DefaultIfEmpty().Min();
        var decimals = smallest == 0 ? 0 : smallest >= 0.01 ? 2 : Math.Min(12, 1 - (int)Math.Floor(Math.Log10(smallest)));
        return column with { Decimals = decimals, Unit = Percent.IsMatch(column.Name) ? "%" : "" };
    }).ToList();

    [GeneratedRegex("(?:^|_)(?:percent|percentage|pct)$")]
    private static partial Regex Percent { get; }

    // The browser's table and chart have the same rule: isYear in ask-api.ts. Not claims_per_year or claims_last_year, which are amounts.
    [GeneratedRegex("(?:^|_)(?<!_(?:per|a|each|every|this|last|previous|prior|in)_)year$")]
    private static partial Regex Year { get; }

    /// <summary>The headline and key numbers, from the returned rows only.</summary>
    public static (string Headline, IReadOnlyList<KeyNumber> Numbers) Describe(AskRows result)
    {
        var (columns, rows) = (Written(result), result.Rows);
        if (rows.All(r => r.All(v => v is null))) return ("No loaded data matches that question.", []);
        if (rows.Count == 1 && columns.Any(c => c.Type == "number"))
        {
            var all = columns.Index().Where(c => c.Item.Type == "number" && rows[0][c.Index] is double).Select(c => new KeyNumber(Name(c.Item), (double)rows[0][c.Index]!, null, Shown((double)rows[0][c.Index]!, c.Item))).ToList();
            // "Health: total premium 2,545.5" when the row says what it is about, as the answer to "which type ...?"
            var about = string.Join(", ", rows[0].TakeWhile((_, i) => columns[i].Type != "number").Select(Label)) is { Length: > 0 } label ? char.ToUpperInvariant(label[0]) + label[1..] : null;
            if (all.Count > 0) return (about is null ? $"{all[0].Label}: {all[0].Text}" : $"{about}: {Lower(all[0].Label)} {all[0].Text}", all);
        }
        var number = NumberColumn(columns);
        var found = number < 0 ? [] : rows.Where(r => r[number] is double).Select(r => (Label: Label(r[0]), Value: (double)r[number]!)).ToList();
        // Highest and lowest mean nothing on a list that was cut short, or when the labels repeat.
        if (result.Truncated || found.Count < 2 || !DistinctLabels(rows, number)) return ($"{(result.Truncated ? "The first " : "")}{rows.Count:N0} {(rows.Count == 1 ? "row" : "rows")}", []);

        var name = Name(columns[number]);
        var (low, high) = (found.Min(f => f.Value), found.Max(f => f.Value));
        var (lowest, highest) = (Shown(low, columns[number]), Shown(high, columns[number]));
        if (low == high) return ($"{name} is the same everywhere: {highest}", [new(name, high, null, highest)]);
        string Who(double value) => found.Where(f => f.Value == value).Select(f => f.Label).ToList() is var who && who.Count <= 3 ? string.Join(", ", who) : $"{who.Count} groups";
        return ($"{name} is highest for {Who(high)}, at {highest}, and lowest for {Who(low)}, at {lowest}.",
            [new($"Highest {Lower(name)}", high, Who(high), highest), new($"Lowest {Lower(name)}", low, Who(low), lowest)]);
    }

    /// <summary>"line" for a series over time, "bar" for groups, null when a chart would say nothing. The first column labels, the first number is drawn.</summary>
    public static string? ChartFor(AskRows result)
    {
        var (columns, rows) = (result.Columns, result.Rows);
        var number = NumberColumn(columns);
        if (result.Truncated || number < 0 || rows.Count(r => r[number] is double) < 2 || !DistinctLabels(rows, number)) return null;
        var labels = rows.Select(r => Label(r[0])).ToList();
        var time = columns[0].Type == "date" || labels.All(l => Period.IsMatch(l));
        if (time && labels.Count > 2 && labels.SequenceEqual(labels.Order(StringComparer.Ordinal))) return "line";
        return rows.Count <= MaxBars ? "bar" : null;
    }

    [GeneratedRegex(@"^(?:19|20)[0-9]{2}(?:-[0-9]{2}|-Q[1-4])?$")]
    private static partial Regex Period { get; }

    private static int NumberColumn(IReadOnlyList<AskColumn> columns) => columns.Index().Skip(1).FirstOrDefault(c => c.Item.Type == "number", (-1, null!)).Item1;
    /// <summary>Whether the first column alone says what a row is about: not if a second label differs from row to row.</summary>
    private static bool DistinctLabels(IReadOnlyList<object?[]> rows, int number) => rows.DistinctBy(r => r[0]).Count() == rows.Count && (number < 2 || rows.All(r => Equals(r[1], rows[0][1])));
    private static string Label(object? value) => value switch { null => "(none)", double d => d.ToString(CultureInfo.InvariantCulture), _ => value.ToString()! };
    // Through decimal, so that 43328.325 becomes .33 here as it does in the browser's table. As a double it would become .32.
    private static string Shown(double value, AskColumn column)
    {
        // A year is a label, not an amount: 2025, not 2,025.
        var format = $"{(value is >= 1900 and < 2100 && Year.IsMatch(column.Name) ? "F" : "N")}{column.Decimals}";
        return (decimal.TryParse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var exact)
            ? exact.ToString(format, CultureInfo.InvariantCulture) : value.ToString(format, CultureInfo.InvariantCulture)) + column.Unit;
    }
    private static string Name(AskColumn column) => column.Name.Replace('_', ' ') is { Length: > 0 } name ? char.ToUpperInvariant(name[0]) + name[1..] : "Result";
    private static string Lower(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
