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
    public const string PromptVersion = "ask-agent-4";
    public static readonly string Prompt = SuggestionService.ReadPrompt(PromptVersion);

    public bool IsAvailable => ai.IsAvailable(AiPurpose.Ask);
    public Task<bool> IsAllowedAsync(AskOutline outline, CancellationToken ct) => ai.IsAllowedAsync(outline.User, AiPurpose.Ask, ct);
    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    internal async Task<Planned> PlanAsync(AskOutline outline, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var talked = await ai.TalkAsync<Step>(outline.User, problems => new(AiPurpose.Ask, null, id, AiInput.Of(outline, problems is null ? MostReplies : MostReplies - 1, problems)), Longest, Contract.NoStructure,
            step => Contract.Check(JsonSerializer.Serialize(step, Contract.Json), outline).Problems is { Count: > 0 } wrong ? wrong : Contract.Strays(step, outline), log, ct);
        return new(talked.Value, talked.Call, talked.Asked, talked.Failure is { } f ? DataSummary.Named(f) : null);
    }
}
