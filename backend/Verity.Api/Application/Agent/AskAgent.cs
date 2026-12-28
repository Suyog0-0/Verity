using System.Globalization;
using System.Text.RegularExpressions;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application.Agent;

/// <summary>A number Verity worked out from others that it had read.</summary>
public sealed record AgentCalculation(string Id, string Says, string Value);

/// <param name="Outcome">answered, unclear, refused or unavailable.</param>
/// <param name="Headline">Always Verity's own words, with numbers it read or worked out.</param>
/// <param name="Evidence">Every query that ran, each as Ask itself shows it, with the exact numbers.</param>
/// <param name="Choices">Questions that Ask without AI can answer.</param>
/// <param name="Sent">Everything about the question that an AI was given, in the same words. Empty: no AI was asked.</param>
/// <param name="Failure">Why there is no answer, although it was allowed to ask.</param>
/// <param name="Provider">Set only if a model answered.</param>
public sealed record AgentAnswer(string Question, string Outcome, string Headline, IReadOnlyList<AgentEvidence> Evidence, IReadOnlyList<AgentCalculation> Calculations, IReadOnlyList<string> Choices,
    IReadOnlyList<string> Notes, IReadOnlyList<string> Sent, string? Failure = null, string? Provider = null, string? Model = null);
public sealed record AgentEvidence(string Id, AskAnswer Result);

/// <summary>
/// Questions that Ask's fixed rules can't read. <see cref="AskOutline"/> takes the question apart here, <see cref="AskPlanner"/> asks a model which queries to run, and after that no model is asked
/// again: <see cref="AskRunner"/> runs them and writes the answer. A person has to press for it, and nothing it does can write. Explained in docs/v3/architecture.md.
/// </summary>
public sealed partial class AskAgent(AskPlanner planner, AskRunner runner, TenantDb db, TimeProvider clock, ILogger<AskAgent> log)
{
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(30); // for the whole question

    private const string NoForecast = "Verity makes no forecasts. The data holds what was recorded until now.";
    private const string NoCause = "Your data doesn’t say why something happened. It only holds what was recorded. Ask for the numbers instead, such as claims by year.";
    private const string NotThere = "The loaded customers, policies and claims can’t answer that.";
    private const string Failed = "AI couldn’t answer that this time, so there is no answer. Nothing was guessed.";
    private const string Broken = "The database couldn’t answer that, so there is no answer. Nothing was guessed.";

    /// <summary>Why the agent can't take this question, or null. Asked before anything is sent, and before the button is shown.</summary>
    public static string? Refusal(Guid user, string question, DateOnly today) => Never(question, today) ?? (AskOutline.Of(user, question, today) is { Outline: null, Choices.Count: 0 } stopped ? stopped.Message : null);

    /// <summary>What the data can never say, whoever is asked.</summary>
    private static string? Never(string question, DateOnly today) => Forecasts(question, today) ? NoForecast : Why.IsMatch(question) ? NoCause : null;

    /// <summary>Asks about something that hasn't happened yet, or the fixed rules already declined it as a forecast. When a policy ends is recorded, so that isn't one.</summary>
    public static bool Forecasts(string question, DateOnly today) => AskReader.Read(question, today).Message == AskReader.NoForecast || Forecast.IsMatch(question)
        || !Recorded.IsMatch(question) && (Coming.IsMatch(question) || Years.Matches(question).Any(y => int.Parse(y.Value, CultureInfo.InvariantCulture) > today.Year));

    public async Task<AgentAnswer> AskAsync(Guid user, string? question, CancellationToken ct)
    {
        question = question?.Trim() ?? "";
        if (question.Length is < 3 or > AskService.MaxQuestion) throw ApiException.Invalid("invalid_question", $"Write a question of 3 to {AskService.MaxQuestion} characters.");
        AgentAnswer Only(string outcome, string headline, string? failure = null) => new(question, outcome, headline, [], [], [], [], [], failure);
        if (!planner.IsAvailable) return Only("unavailable", "AI isn’t available. Ask still answers the questions it can read by its own rules.", "disabled");
        var today = planner.Today;
        if (Never(question, today) is { } never) return Only("refused", never);
        var read = AskOutline.Of(user, question, today);
        if (read.Outline is not { } outline) return Only(read.Choices.Count > 0 ? "unclear" : "refused", read.Message) with { Choices = [.. read.Choices.Select(Schema.Write).Distinct()] };

        IReadOnlyList<string> sent = [.. outline.Parts.Select(p => $"{p.Kind}: {p.Is}")];
        using var late = new CancellationTokenSource(Longest, clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, late.Token);
        try
        {
            var plan = await planner.PlanAsync(outline, limit.Token);
            if (plan.Step is not { } step) return Only("unavailable", Failed, plan.Failure) with { Sent = plan.Asked ? sent : [] };
            var (provider, model) = await db.RunAsync(user, async c => (await c.QueryAsync("select provider, model from app.ai_calls where id = $1", r => (r.GetString(0), r.GetString(1)), limit.Token, plan.Call!.Value))[0], limit.Token);
            var answer = step.Action switch
            {
                StepAction.Refuse => Only("refused", step.Refusal switch { RefusalKind.Forecast => NoForecast, RefusalKind.Cause => NoCause, _ => NotThere }),
                StepAction.Ask => Only("unclear", "That can mean several things. Choose one, or change the question.") with { Choices = [.. step.Choices.Select(c => Schema.Write(Contract.ToQuery(c))).Distinct()] },
                _ => await runner.RunAsync(user, step, limit.Token) is var ran ? new(question, "answered", ran.Headline, ran.Evidence, ran.Calculations, [], [.. ran.Notes, .. Added(step, outline)], []) : null!,
            };
            return answer with { Sent = sent, Provider = provider, Model = model };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Only("unavailable", Failed, "out_of_time") with { Sent = sent };
        }
        catch (Exception e) when (e is QueryRejected or ApiException)
        {
            log.LogWarning("A query of the Ask agent was refused: {Reason}", e.Message); // names columns and rules, never a value
            return Only("unavailable", Broken, "query_refused") with { Sent = sent };
        }
    }

    /// <summary>A limit that the question doesn't name. It may be right, but the person should look.</summary>
    private static IEnumerable<string> Added(Step plan, AskOutline outline)
    {
        var queries = plan.Calls.Select(c => c.Query).OfType<QueryArgs>().ToList();
        var values = queries.SelectMany(q => q.Filters.Concat(q.Having.SelectMany(h => h.Filters))).Where(f => f.Is is LimitKind.Is or LimitKind.IsNot)
            .SelectMany(f => f.Values.Where(v => !Contract.Reference.IsMatch(v) && f.Field != Field.AgeGroup && !outline.Parts.Contains(new("value", $"{DataSummary.Named(f.Field)}: {v}"))));
        if (queries.Any(q => q.Filters.Any(f => f.Is is not (LimitKind.Is or LimitKind.IsNot) && !f.Values.Any(Contract.Reference.IsMatch))) && !outline.Parts.Any(p => p.Kind == "limit")) values = values.Append("a number");
        if (queries.Any(q => q.Period is not null) && !outline.Parts.Any(p => p.Kind == "period" || p.Is is "active" or "expired")) values = values.Append("a period");
        return values.Distinct().ToList() is { Count: > 0 } added ? [$"The AI added a limit that your question doesn’t name: {string.Join(", ", added)}. Check that you want it."] : [];
    }

    private const RegexOptions Ignore = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:forecast\w*|predict\w*|project(?:ion|ions|ed)|extrapolat\w*|future|outlook)\b", Ignore)] private static partial Regex Forecast { get; }
    [GeneratedRegex(@"\b(?:will|going to|expect(?:ed)?|next (?:year|month|quarter|week)|coming (?:year|month|quarter)s?|upcoming|tomorrow)\b", Ignore)] private static partial Regex Coming { get; }
    [GeneratedRegex(@"\b(?:ends?|ending|expir\w*|run(?:s|ning)? out|in force|active|renew\w*)\b", Ignore)] private static partial Regex Recorded { get; }
    [GeneratedRegex(@"\b(?:why|reasons?|causes?|caused|because|explain|explains|due to)\b", Ignore)] private static partial Regex Why { get; }
    [GeneratedRegex(@"\b20[0-9]{2}\b")] private static partial Regex Years { get; }
}
