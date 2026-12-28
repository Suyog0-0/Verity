using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using Npgsql;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

public enum AiPurpose { CleaningPlan, Ask, Explanation }

/// <summary>Why there is no value. The caller then goes on as V2 does, without AI.</summary>
public enum AiFailure { Disabled, NotConfigured, NotAllowed, NotCleared, TooLarge, LimitReached, TimedOut, ProviderFailed, InvalidResponse, Internal }

/// <summary>
/// One call to a model. Cleaning and explanations belong to a batch, Ask doesn't. The correlation id is the same for every call that serves one request of a person.
/// Input is data from files or people that was filtered, and never becomes an instruction. The instructions aren't here: the gateway takes them by purpose, so no caller can put anything into them.
/// </summary>
public sealed record AiRequest(AiPurpose Purpose, Guid? BatchId, Guid CorrelationId, AiInput Input);

/// <summary>Either a value that has the required structure, or the reason there is none. CallId names the row in app.ai_calls, if the call began.</summary>
public sealed record AiResult<T>(T? Value, AiFailure? Failure, Guid? CallId) where T : class;

public interface IAiGateway
{
    /// <summary>Switched on and with a provider. If not, a feature hides itself instead of failing.</summary>
    bool IsAvailable { get; }

    /// <summary>Asks for data shaped like T. Refusals and failures are results. Only the caller's own cancellation throws.</summary>
    Task<AiResult<T>> AskAsync<T>(Guid user, AiRequest request, CancellationToken ct) where T : class;
}

/// <summary>
/// The only place that may call a model. It is off unless AI_ENABLED is "true" and a provider is registered, which only the tests do.
/// The database checks whose batch it is, counts the day's calls and keeps the record. Nothing here logs or stores the input, the reply or a provider's words.
/// </summary>
public sealed class AiGateway(IConfiguration config, TenantDb db, ILogger<AiGateway> log, IAiProvider? provider = null) : IAiGateway
{
    public const int MaxCharacters = 20_000; // instructions and input together, and also a reply

    // Unknown, missing, repeated and null fields are all refused, and so are numbers in place of names.
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Strict)
        { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) } };

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20); // the API ends a request after 30

    private bool IsOn => string.Equals(config["AI_ENABLED"], "true", StringComparison.OrdinalIgnoreCase);
    public bool IsAvailable => IsOn && provider is not null;

    public async Task<AiResult<T>> AskAsync<T>(Guid user, AiRequest request, CancellationToken ct) where T : class
    {
        if (!IsOn) return new(null, AiFailure.Disabled, null);
        if (provider is null)
        {
            log.LogError("AI_ENABLED is true, but no AI provider is registered. AI stays off");
            return new(null, AiFailure.NotConfigured, null);
        }
        if (user == Guid.Empty) return new(null, AiFailure.NotAllowed, null);
        if (request.Input is not { Cleared: true } || request.Input.Purpose != request.Purpose || request.Purpose == AiPurpose.Ask && request.Input.Owner != user)
        {
            log.LogError("An AI call was refused, because its input didn't pass the privacy check"); // never what it was
            return new(null, AiFailure.NotCleared, null);
        }
        var (version, instructions) = request.Purpose switch
        {
            AiPurpose.CleaningPlan => (SuggestionService.PromptVersion, SuggestionService.Prompt),
            AiPurpose.Explanation => (ExplanationService.PromptVersion, ExplanationService.Prompt),
            _ => (AskPlanner.PromptVersion, AskPlanner.Prompt),
        };
        if (instructions.Length + request.Input.Text.Length > MaxCharacters) return new(null, AiFailure.TooLarge, null);

        var id = Guid.NewGuid();
        try
        {
            var started = await db.RunAsync(user, async c => (await c.QueryAsync("select app.start_ai_call($1, $2, $3::uuid, $4, $5, $6, $7)", r => r.GetString(0), ct,
                id, JsonNamingPolicy.SnakeCaseLower.ConvertName(request.Purpose.ToString()), request.BatchId, request.CorrelationId, provider.Name, provider.Model, version))[0], ct);
            if (started != "ok") return new(null, started == "limit_reached" ? AiFailure.LimitReached : AiFailure.NotAllowed, null);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Without a record there is no call.
            log.LogError("An AI call could not be recorded, so it was not made: {Error}", Kind(e));
            return new(null, AiFailure.Internal, null);
        }

        var watch = Stopwatch.StartNew();
        T? value = null;
        AiFailure? failure = null;
        AiReply? reply = null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            var prompt = new AiPrompt(instructions, request.Input.Text, Json.GetJsonSchemaAsNode(typeof(T)));
            reply = await provider.CompleteAsync(prompt, limit.Token).WaitAsync(limit.Token); // WaitAsync: also when a provider ignores the token
            value = reply.Json.Length <= MaxCharacters ? JsonSerializer.Deserialize<T>(reply.Json, Json) : null;
            if (value is null) failure = AiFailure.InvalidResponse;
        }
        catch (Exception e)
        {
            failure = limit.IsCancellationRequested ? AiFailure.TimedOut : reply is null ? AiFailure.ProviderFailed : e is JsonException ? AiFailure.InvalidResponse : AiFailure.Internal;
            log.LogWarning("AI call {Call} failed: {Failure}, {Error}", id, failure, Kind(e));
        }

        var outcome = ct.IsCancellationRequested ? "cancelled" : failure switch
        {
            null => "succeeded",
            AiFailure.InvalidResponse => "invalid_response",
            AiFailure.TimedOut => "timed_out",
            AiFailure.ProviderFailed => "provider_failed",
            _ => "internal_error",
        };
        try
        {
            // Not the caller's token: a person who leaves doesn't leave an open record.
            await db.RunAsync(user, c => c.ExecuteAsync("select app.finish_ai_call($1, $2, $3, $4::int, $5::int)", CancellationToken.None,
                id, outcome, (int)watch.ElapsedMilliseconds, reply?.InputTokens, reply?.OutputTokens), CancellationToken.None);
        }
        catch (Exception e)
        {
            log.LogError("The end of AI call {Call} could not be recorded: {Error}", id, Kind(e)); // it began and it counts, so the limit holds
        }
        ct.ThrowIfCancellationRequested();
        return new(value, failure, id);
    }

    /// <summary>The kind of error only. Its message could repeat the input, the reply or a key.</summary>
    internal static string Kind(Exception e) => e is PostgresException { SqlState: var state } ? $"PostgresException {state}" : e.GetType().Name;
}
