using System.Text.Json.Nodes;

namespace Verity.Api.Infrastructure;

/// <summary>
/// The one door to an AI model. V3 has no class behind it yet: M1 connects no provider, and the only implementation is the tests' own fake.
/// Only AiGateway may use it. The names go into the record of calls, so they must be plain identifiers.
/// The table app.ai_calls has the rules for both, and without a record there is no call. The model is the provider's exact name for it, also with "@" and "/".
/// </summary>
public interface IAiProvider
{
    string Name { get; }
    string Model { get; }
    Task<AiReply> CompleteAsync(AiPrompt prompt, CancellationToken ct);
}

/// <summary>What a provider receives. The schema describes the only JSON that will be accepted.</summary>
public sealed record AiPrompt(string Instructions, string Input, JsonNode Schema);

/// <summary>What a model answered, not checked yet. Tokens are null when the provider doesn't say.</summary>
public sealed record AiReply(string Json, int? InputTokens = null, int? OutputTokens = null);
