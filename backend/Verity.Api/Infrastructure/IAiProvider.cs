using System.Text.Json.Nodes;

namespace Verity.Api.Infrastructure;

/// <summary>
/// The one door to an AI model. ChatProvider.cs has the two adapters, and nothing in the running API makes one: only the tests do, with a stand-in on this computer.
/// Only AiGateway may use it. The names go into the record of calls, so they must be plain identifiers.
/// The table app.ai_calls has the rules for both, and without a record there is no call. The model is the provider's exact name for it, also with "@" and "/".
/// </summary>
public interface IAiProvider
{
    string Name { get; }
    string Model { get; }
    /// <summary>One call and no repeat. A provider that gives no reply throws <see cref="AiProviderException"/>.</summary>
    Task<AiReply> CompleteAsync(AiPrompt prompt, CancellationToken ct);
}

/// <summary>What a provider receives. The schema describes the only JSON that will be accepted.</summary>
/// <param name="MaxOutput">The longest reply, in tokens, reasoning included.</param>
/// <param name="Turns">Invented examples as earlier messages of the conversation, before the input. Only a comparison of prompts has them.</param>
/// <param name="Think">The model may reason first, where the provider has a switch for it. Only a comparison of settings says yes.</param>
public sealed record AiPrompt(string Instructions, string Input, JsonNode Schema, int MaxOutput, JsonArray? Turns = null, bool Think = false);

/// <summary>What a model answered, not checked yet. Empty: there was a reply, but none that can be used. Tokens are null when the provider doesn't say.</summary>
public sealed record AiReply(string Json, int? InputTokens = null, int? OutputTokens = null);

public enum AiFault
{
    // Another provider may be asked
    Unreachable, ServerError, Busy, RateLimited, UsedUp, Paused,
    // Nobody else is asked: the key, the model's own refusal, or Verity's request is the reason
    KeyRejected, Refused, Rejected,
}

/// <summary>Why a provider gave no reply. It has no place for the provider's words, which could repeat the input or a key.</summary>
public sealed class AiProviderException(AiFault fault, TimeSpan? retryAfter = null) : Exception(fault.ToString())
{
    public AiFault Fault => fault;
    public TimeSpan? RetryAfter => retryAfter;
}
