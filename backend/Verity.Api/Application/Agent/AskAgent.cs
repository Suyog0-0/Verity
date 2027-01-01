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
/// Questions that Ask's fixed rules can't read. <see cref="AskOutline"/> takes the question apart here and <see cref="AskFilters"/> keeps its limits, <see cref="AskPlanner"/> asks a model which queries to run, and after that no model is asked
/// again: <see cref="AskRunner"/> adds the limits, runs them and writes the answer. A person has to press for it, and nothing it does can write. Explained in docs/v3/architecture.md.
/// </summary>
public sealed partial class AskAgent(AskPlanner planner, AskRunner runner, TenantDb db, TimeProvider clock, ILogger<AskAgent> log)
{
    public static readonly TimeSpan Longest = AskPlanner.Longest;

    private const string NoForecast = "Verity makes no forecasts. The data holds what was recorded until now.";
    private const string NoCause = "Your data doesn’t say why something happened. It only holds what was recorded. Ask for the numbers instead, such as claims by year.";
    private const string NotThere = "The loaded customers, policies and claims can’t answer that.";
    private const string Failed = "AI couldn’t answer that this time, so there is no answer. Nothing was guessed.";
    private const string Unbound = "The plan that came back doesn’t fit the limits of your question, so nothing ran and there is no answer. Name the records that you want to count, and ask for one number at a time.";
    private const string NoMeaning = "Verity can’t work out one answer to that. Ask for one thing at a time.";
    private const string Single = " You can ask for one of its numbers on its own.";
    private const string Broken = "The database couldn’t answer that, so there is no answer. Nothing was guessed.";

    /// <summary>Why the agent can't take this question, or null. Asked before anything is sent, and before the button is shown.</summary>
    public static string? Refusal(Guid user, string question, DateOnly today) => Never(question, today) ?? (AskOutline.Of(user, question, today) is { Outline: null, Choices.Count: 0 } stopped ? stopped.Message : null);

    /// <summary>What the data can never say, whoever is asked.</summary>
    private static string? Never(string question, DateOnly today) => Forecasts(question, today) ? NoForecast : Why.IsMatch(question) ? NoCause
        : AskReader.Read(question, today) is { Query: null, Why: Application.Why.Records } records ? records.Message : null;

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
        // Without a plan the person still gets the numbers that the question names, to choose from
        AgentAnswer Instead(AgentAnswer without) => Recipe.Offers(outline) is { Count: > 0 } offers ? without with { Headline = without.Headline + Single, Choices = [.. offers.Select(Schema.Write)] } : without;
        IReadOnlyList<string> sent = [.. outline.Parts.Select(p => $"{p.Kind}: {p.Is}")];
        using var late = new CancellationTokenSource(Longest, clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, late.Token);
        try
        {
            // A question with one meaning needs no model, and one without any would only get a plan that is refused
            var meanings = planner.OldForm ? null : Recipe.Meanings(outline);
            if (meanings is [var only]) return await runner.RunAsync(outline, only, limit.Token) is var found ? new(question, "answered", found.Headline, found.Evidence, found.Calculations, [], found.Notes, []) : null!;
            if (meanings is []) return Instead(Only("refused", NoMeaning));
            if (!await planner.IsAllowedAsync(outline, limit.Token)) return Only("unavailable", "You haven’t allowed Ask to use AI. Nothing was sent.", "no_permission");

            var plan = await planner.PlanAsync(outline, limit.Token);
            if (plan.Step is not { } step) return Instead(Only("unavailable", Failed, plan.Failure)) with { Sent = plan.Asked ? sent : [] };
            var (provider, model) = await db.RunAsync(user, async c => (await c.QueryAsync("select provider, model from app.ai_calls where id = $1", r => (r.GetString(0), r.GetString(1)), limit.Token, plan.Call!.Value))[0], limit.Token);
            if (Contract.Bound(outline, step) is not { } bound) return Instead(Only("unavailable", Unbound, "limits_not_added")) with { Sent = sent, Provider = provider, Model = model };
            var answer = step.Action switch
            {
                StepAction.Refuse when step.Refusal == RefusalKind.NotInData => Instead(Only("refused", NotThere)),
                StepAction.Refuse => Only("refused", step.Refusal switch { RefusalKind.Forecast => NoForecast, RefusalKind.Cause => NoCause, _ => NotThere }),
                StepAction.Ask => Only("unclear", "That can mean several things. Choose one, or change the question.") with { Choices = [.. bound.Select(Schema.Write).Distinct()] },
                _ => await runner.RunAsync(outline, step, limit.Token) is var ran ? new(question, "answered", ran.Headline, ran.Evidence, ran.Calculations, [], ran.Notes, []) : null!,
            };
            return answer with { Sent = sent, Provider = provider, Model = model };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Only("unavailable", Failed, "out_of_time") with { Sent = sent };
        }
        catch (Exception e) when (e is QueryRejected or ApiException or InvalidQuery)
        {
            log.LogWarning("A query of the Ask agent was refused: {Reason}", e.Message); // names columns and rules, never a value
            return Only("unavailable", Broken, "query_refused") with { Sent = sent };
        }
    }

    private const RegexOptions Ignore = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:forecast\w*|predict\w*|project(?:ion|ions|ed)|extrapolat\w*|future|outlook)\b", Ignore)] private static partial Regex Forecast { get; }
    [GeneratedRegex(@"\b(?:will|going to|expect(?:ed)?|next (?:year|month|quarter|week)|coming (?:year|month|quarter)s?|upcoming|tomorrow)\b", Ignore)] private static partial Regex Coming { get; }
    [GeneratedRegex(@"\b(?:ends?|ending|expir\w*|run(?:s|ning)? out|in force|active|renew\w*)\b", Ignore)] private static partial Regex Recorded { get; }
    [GeneratedRegex(@"\b(?:why|reasons?|causes?|caused|because|explain|explains|due to)\b", Ignore)] private static partial Regex Why { get; }
    [GeneratedRegex(@"\b20[0-9]{2}\b")] private static partial Regex Years { get; }
}
