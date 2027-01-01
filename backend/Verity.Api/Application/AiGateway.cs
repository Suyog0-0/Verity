using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using Npgsql;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

public enum AiPurpose { CleaningPlan, Ask, Explanation }

/// <summary>Why there is no value. The caller then goes on as V2 does, without AI.</summary>
/// <remarks>NoPermission: this person didn't say yes to this use of this model. LimitReached: the person's own calls of the day. NoRoom: this model can't be asked now, because its provider is used up, busy with others or paused.</remarks>
public enum AiFailure { Disabled, NotConfigured, NotAllowed, NoPermission, NotCleared, TooLarge, LimitReached, NoRoom, TimedOut, ProviderFailed, InvalidResponse, Internal }

/// <summary>
/// One call to a model. Cleaning and explanations belong to a batch, Ask doesn't. The correlation id is the same for every call that serves one request of a person.
/// Input is data from files or people that was filtered, and never becomes an instruction. The instructions aren't here: the gateway takes them by purpose, so no caller can put anything into them.
/// </summary>
/// <param name="Second">Ask the second model of this purpose. It passes the same checks as the first.</param>
/// <param name="Left">What is left of the time for the whole request. Null: only the gateway's own limit counts.</param>
public sealed record AiRequest(AiPurpose Purpose, Guid? BatchId, Guid CorrelationId, AiInput Input, bool Second = false, TimeSpan? Left = null);

/// <summary>Either a value that has the required structure, or the reason there is none. CallId names the row in app.ai_calls, if the call began.</summary>
/// <param name="Fault">What the provider's failure was, if it said.</param>
public sealed record AiResult<T>(T? Value, AiFailure? Failure, Guid? CallId, AiFault? Fault = null) where T : class;

internal sealed record AiTrial(string Version, string Instructions, string Input, JsonNode Form, JsonArray? Turns = null, int? MaxOutput = null, bool Think = false);

public interface IAiGateway
{
    /// <summary>This use is switched on and has a model. If not, the feature hides itself instead of failing.</summary>
    bool IsAvailable(AiPurpose purpose);

    /// <summary>This person said yes to the first model of this use. To look before something else begins: every call is checked again by itself.</summary>
    Task<bool> IsAllowedAsync(Guid user, AiPurpose purpose, CancellationToken ct);

    /// <summary>One call to one model, for data shaped like T. Refusals and failures are results. Only the caller's own cancellation throws.</summary>
    Task<AiResult<T>> AskAsync<T>(Guid user, AiRequest request, CancellationToken ct) where T : class;
}

/// <summary>
/// The only place that may call a model. Each use has a switch of its own, and is off unless that says "true" and a route is registered, which only the tests do.
/// A switch is not a person's consent. The database checks that, for exactly this use, provider and model (AiPermissions). It also checks whose batch it is, counts the day's calls and keeps the record. Nothing here logs or stores the input, the reply or a provider's words.
/// </summary>
public sealed class AiGateway(IConfiguration config, TenantDb db, ILogger<AiGateway> log, IEnumerable<AiRoute> routes) : IAiGateway
{
    public const int MaxCharacters = 20_000; // instructions and input together, and also a reply

    // Unknown, missing, repeated and null fields are all refused, and so are numbers in place of names.
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Strict)
        { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) } };

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20); // the API ends a request after 30

    /// <summary>
    /// Other instructions and another form, to compare two prompts by the same rules. ONLY THE TESTS set it (PilotRun.Comparison.cs), and nothing in the API can. The input still has to be cleared,
    /// and <see cref="AiTrial.Input"/> may only put the same facts in another order.
    /// </summary>
    internal AiTrial? Trial { get; init; }

    private readonly Dictionary<AiPurpose, AiRoute> _routes = routes.ToDictionary(r => r.Purpose);

    private static string Switch(AiPurpose purpose) => purpose switch
    {
        AiPurpose.CleaningPlan => "AI_CLEANING_ENABLED",
        AiPurpose.Ask => "AI_ASK_ENABLED",
        _ => "AI_EXPLANATIONS_ENABLED", // no model is chosen for it, so in the running API it changes nothing
    };
    private bool IsOn(AiPurpose purpose) => string.Equals(config[Switch(purpose)], "true", StringComparison.OrdinalIgnoreCase);
    public bool IsAvailable(AiPurpose purpose) => IsOn(purpose) && _routes.ContainsKey(purpose);

    public async Task<bool> IsAllowedAsync(Guid user, AiPurpose purpose, CancellationToken ct) => _routes.TryGetValue(purpose, out var route)
        && (await db.RunAsync(user, c => c.QueryAsync("select app.has_ai_permission($1, $2, $3)", r => r.GetBoolean(0), ct, DataSummary.Named(purpose), route.First.Provider.Name, route.First.Provider.Model), ct))[0];

    public async Task<AiResult<T>> AskAsync<T>(Guid user, AiRequest request, CancellationToken ct) where T : class
    {
        if (!IsOn(request.Purpose)) return new(null, AiFailure.Disabled, null);
        if (user == Guid.Empty || !Enum.IsDefined(request.Purpose)) return new(null, AiFailure.NotAllowed, null);
        if (!_routes.TryGetValue(request.Purpose, out var route))
        {
            log.LogError("{Switch} is true, but no AI model is registered for it. It stays off", Switch(request.Purpose));
            return new(null, AiFailure.NotConfigured, null);
        }
        if ((request.Second ? route.Second : route.First) is not { } model) return new(null, AiFailure.NotConfigured, null);
        if (request.Input is not { Cleared: true } || request.Input.Purpose != request.Purpose || request.Purpose == AiPurpose.Ask && request.Input.Owner != user)
        {
            log.LogError("An AI call was refused, because its input didn't pass the privacy check"); // never what it was
            return new(null, AiFailure.NotCleared, null);
        }
        var (version, instructions) = request.Purpose switch
        {
            _ when Trial is { } t => (t.Version, t.Instructions),
            AiPurpose.CleaningPlan when request.Input.Form is not null => (Columns.PromptVersion, Columns.Prompt),
            AiPurpose.CleaningPlan => (SuggestionService.PromptVersion, SuggestionService.Prompt),
            AiPurpose.Explanation => (ExplanationService.PromptVersion, ExplanationService.Prompt),
            _ when typeof(T) == typeof(Recipe) => (Recipe.PromptVersion, Recipe.Prompt),
            _ => (AskPlanner.PromptVersion, AskPlanner.Prompt),
        };
        var input = Trial?.Input ?? request.Input.Text;
        if (instructions.Length + input.Length > MaxCharacters) return new(null, AiFailure.TooLarge, null);

        var schema = Trial?.Form ?? request.Input.Form ?? Contract.Schema<T>();
        var whole = instructions + Trial?.Turns?.ToJsonString() + input + ChatProvider.Plain(schema).ToJsonString(); // the form as it is sent, which is longer

        var (id, most) = (Guid.NewGuid(), Trial?.MaxOutput ?? model.MaxOutput);
        try
        {
            // The record and the room at the provider in one transaction: both, or neither.
            await db.RunAsync(user, async c =>
            {
                var started = (await c.QueryAsync("select app.start_ai_call($1, $2, $3::uuid, $4, $5, $6, $7)", r => r.GetString(0), ct,
                    id, JsonNamingPolicy.SnakeCaseLower.ConvertName(request.Purpose.ToString()), request.BatchId, request.CorrelationId, model.Provider.Name, model.Provider.Model, version))[0];
                if (started == "ok") started = await model.Quota.ReserveAsync(c, id, AiModel.Tokens(whole.Length) + most, model.Units(AiModel.Most(whole), most), ct);
                return started == "ok" ? started : throw new NotStarted(started);
            }, ct);
        }
        catch (NotStarted e) when (e.Why is "limit_reached") { return new(null, AiFailure.LimitReached, null); }
        catch (NotStarted e) when (e.Why is "no_permission") { return new(null, AiFailure.NoPermission, null); }
        catch (NotStarted e) when (e.Why is "not_allowed") { return new(null, AiFailure.NotAllowed, null); }
        catch (NotStarted e) when (e.Why is "used_up" or "rate_limited" or "paused") { return new(null, AiFailure.NoRoom, null, e.Why switch { "used_up" => AiFault.UsedUp, "paused" => AiFault.Paused, _ => AiFault.RateLimited }); }
        catch (NotStarted e) when (e.Why is "key_rejected" or "overrun" or "other_account")
        {
            log.LogError("{Provider} isn't asked until a person has looked: {Reason}. See docs/v3/ai-provider-integration-readiness.md", model.Provider.Name, e.Why);
            return e.Why == "key_rejected" ? new(null, AiFailure.ProviderFailed, null, AiFault.KeyRejected) : new(null, AiFailure.NoRoom, null, AiFault.UsedUp);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Without a record and a reservation there is no call.
            log.LogError("An AI call could not be recorded, so it was not made: {Error}", Kind(e));
            return new(null, AiFailure.Internal, null);
        }

        var watch = Stopwatch.StartNew();
        T? value = null;
        AiFailure? failure = null;
        AiFault? fault = null;
        AiReply? reply = null;
        (string? Health, TimeSpan? Close) means = default;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(request.Left is { } left && left < Timeout ? left > TimeSpan.Zero ? left : TimeSpan.Zero : Timeout);
        try
        {
            var prompt = new AiPrompt(instructions, input, schema, most, Trial?.Turns, Trial?.Think ?? false);
            reply = await model.Provider.CompleteAsync(prompt, limit.Token).WaitAsync(limit.Token); // WaitAsync: also when a provider ignores the token
            means = ("worked", null);
            value = reply.Json.Length <= MaxCharacters ? JsonSerializer.Deserialize<T>(reply.Json, Json) : null;
            if (value is null) failure = AiFailure.InvalidResponse;
        }
        catch (Exception e)
        {
            failure = limit.IsCancellationRequested ? AiFailure.TimedOut : reply is null ? AiFailure.ProviderFailed : e is JsonException ? AiFailure.InvalidResponse : AiFailure.Internal;
            fault = (e as AiProviderException)?.Fault;
            // A person who left says nothing about the provider.
            if (reply is null && !ct.IsCancellationRequested) means = model.Quota.Failed(failure == AiFailure.TimedOut ? null : fault ?? AiFault.Unreachable, (e as AiProviderException)?.RetryAfter);
            log.Log(fault == AiFault.KeyRejected ? LogLevel.Error : LogLevel.Warning, "AI call {Call} failed: {Failure}, {Error}, {Fault}", id, failure, Kind(e), fault);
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
            await db.RunAsync(user, async c =>
            {
                // Without a size, as after a timeout, nothing is given back: the provider may have done the work.
                if (reply is { InputTokens: { } tokensIn, OutputTokens: { } tokensOut }) await AiQuota.SettleAsync(c, id, (int)Math.Min(int.MaxValue, (long)tokensIn + tokensOut), model.Units(tokensIn, tokensOut), means, CancellationToken.None);
                else await AiQuota.SettleAsync(c, id, null, null, means, CancellationToken.None);
                return await c.ExecuteAsync("select app.finish_ai_call($1, $2, $3, $4::int, $5::int)", CancellationToken.None,
                    id, outcome, (int)watch.ElapsedMilliseconds, reply?.InputTokens, reply?.OutputTokens);
            }, CancellationToken.None);
        }
        catch (Exception e)
        {
            log.LogError("The end of AI call {Call} could not be recorded: {Error}", id, Kind(e)); // it began and it counts, so the limit holds
        }
        ct.ThrowIfCancellationRequested();
        return new(value, failure, id, fault);
    }

    /// <summary>Rolls back what was begun for a call that may not be made.</summary>
    private sealed class NotStarted(string why) : Exception { public string Why { get; } = why; }

    /// <summary>The kind of error only. Its message could repeat the input, the reply or a key.</summary>
    internal static string Kind(Exception e) => e is PostgresException { SqlState: var state } ? $"PostgresException {state}" : e.GetType().Name;
}
