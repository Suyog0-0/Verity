using System.Text.Json;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application.Agent;

/// <param name="Asked">A call to a model began, whatever came of it.</param>
/// <param name="Step">A plan that passed every check, a question back or a refusal. Null: there is none, and <c>Failure</c> says why.</param>
internal sealed record Planned(Step? Step, Guid? Call, bool Asked, string? Failure = null);

/// <summary>
/// The only part of Ask that talks to a model. It sends an outline without its limits and gives back a plan, before any query has run. It has no way to the data or to a result:
/// no database, no runner, and nobody hands it one. AskBoundaryTests reads the types to keep it so. Explained in docs/v3/architecture.md.
/// </summary>
public sealed class AskPlanner(IAiGateway ai, TimeProvider clock, ILogger<AskPlanner> log)
{
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(30); // for the whole question
    public const int MostReplies = 2; // the plan, and one correction. A second model gets the same first request
    /// <summary>The older prompt, whose reply is the whole plan. Kept as the way back until a model passes with the new one.</summary>
    public const string PromptVersion = "ask-agent-4";
    public static readonly string Prompt = SuggestionService.ReadPrompt(PromptVersion);

    /// <summary>Asks as before the <see cref="Recipe"/>. ONLY THE TESTS set it: a whole plan can say far more than a recipe, so it is how the checks behind both are attacked.</summary>
    internal bool OldForm { get; init; }

    public bool IsAvailable => ai.IsAvailable(AiPurpose.Ask);
    public Task<bool> IsAllowedAsync(AskOutline outline, CancellationToken ct) => ai.IsAllowedAsync(outline.User, AiPurpose.Ask, ct);
    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    internal async Task<Planned> PlanAsync(AskOutline outline, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        IReadOnlyList<string> Wrong(Step step) => Contract.Check(JsonSerializer.Serialize(step, Contract.Json), outline).Problems is { Count: > 0 } wrong ? wrong : Contract.Strays(step, outline);
        if (!OldForm)
        {
            // One reply and no correction, as it was tried. The second model gets the same request.
            var said = await ai.TalkAsync<Recipe>(outline.User, _ => new(AiPurpose.Ask, null, id, AiInput.Of(outline)), Longest, Contract.NoStructure, recipe => recipe.Plan(outline) is { } step ? Wrong(step) : [Recipe.Apart], log, ct, correct: false);
            return new(said.Value?.Plan(outline), said.Call, said.Asked, said.Failure is { } why ? DataSummary.Named(why) : null);
        }
        var talked = await ai.TalkAsync<Step>(outline.User, problems => new(AiPurpose.Ask, null, id, AiInput.Of(outline, problems is null ? MostReplies : MostReplies - 1, problems)), Longest, Contract.NoStructure,
            Wrong, log, ct);
        return new(talked.Value, talked.Call, talked.Asked, talked.Failure is { } f ? DataSummary.Named(f) : null);
    }
}
