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
    public const int MostReplies = 2; // the plan, and one correction
    public const string PromptVersion = "ask-agent-3";
    public static readonly string Prompt = SuggestionService.ReadPrompt(PromptVersion);

    public bool IsAvailable => ai.IsAvailable;
    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    internal async Task<Planned> PlanAsync(AskOutline outline, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        IReadOnlyList<string>? problems = null;
        var asked = false;
        for (var left = MostReplies; left > 0; left--)
        {
            var result = await ai.AskAsync<Step>(outline.User, new(AiPurpose.Ask, null, id, PromptVersion, Prompt, AiInput.Of(outline, left, problems)), ct);
            asked |= result.CallId is not null;
            if (result.Failure is { } f and not AiFailure.InvalidResponse) return new(null, null, asked, DataSummary.Named(f));
            var read = result.Value is { } value ? Contract.Check(JsonSerializer.Serialize(value, Contract.Json), outline) : new(null, false, [Contract.NoStructure], []);
            if (read is { Value: { } step, Problems.Count: 0 }) return new(step, result.CallId, asked);
            problems = read.Problems;
            log.LogWarning("A plan for question {Id} was refused: {Problems}", id, string.Join("; ", problems)); // Verity's own words
        }
        return new(null, null, asked, "invalid_response");
    }
}
