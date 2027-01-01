using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Verity.Api.Application;

namespace Verity.Api.Infrastructure;

/// <summary>
/// Translates between Verity and a provider that speaks the "chat completions" format. NOT CONNECTED: the running API makes none of these. It refuses every address that isn't on this computer, except the one of Cloudflare and the one of Groq for a pilot. No key is in the code.
/// It sends the three parts of the prompt and fixed settings, nothing about a person or a batch. It logs nothing, repeats nothing and trusts nothing: the gateway judges the reply. docs/v3/ai-provider-integration-readiness.md.
/// </summary>
public abstract class ChatProvider : IAiProvider
{
    public const int MaxReplyBytes = 256 * 1024;

    // As the prompt was checked: readable, not turned into \u0022.
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly HttpClient _http;
    private readonly string _path;

    /// <param name="path">What comes after the address.</param>
    /// <param name="allowed">The owner said yes to this address outside this computer.</param>
    /// <param name="transport">Only for tests and the pilot. Without it, <see cref="Direct"/>.</param>
    private protected ChatProvider(string name, string model, Uri address, string path, bool allowed, HttpMessageHandler? transport, string? key)
    {
        // Connecting another provider needs the owner's separate yes, and then a change here that everybody can see.
        if (!address.IsLoopback && !allowed) throw new InvalidOperationException("This AI provider may not be connected. Only a stand-in on this computer is allowed.");
        (Name, Model, _path) = (name, model, path);
        _http = new(transport ?? Direct()) { BaseAddress = address, Timeout = Timeout.InfiniteTimeSpan /* the gateway's token ends it */, MaxResponseContentBufferSize = MaxReplyBytes };
        if (key is not null) _http.DefaultRequestHeaders.Authorization = new("Bearer", key);
    }

    /// <summary>A plain connection. It follows no redirect, so a key never reaches another address.</summary>
    internal static SocketsHttpHandler Direct() => new()
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        ActivityHeadersPropagator = null, // or .NET adds "traceparent", an id of the person's own request
    };

    public string Name { get; }
    public string Model { get; }

    // The parts of a reply that Verity reads. Providers add others, and those are passed over.
    private sealed record Reply(Choice[]? Choices, Usage? Usage, Reply? Result = null); // Cloudflare puts the reply into "result"
    private sealed record Choice(Message? Message, string? Finish_reason);
    private sealed record Message(string? Content, string? Refusal, JsonElement? Tool_calls);
    private sealed record Usage(int? Prompt_tokens, int? Completion_tokens, int? Total_tokens);

    public async Task<AiReply> CompleteAsync(AiPrompt prompt, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = Model,
            ["messages"] = new JsonArray([new JsonObject { ["role"] = "system", ["content"] = prompt.Instructions }, .. prompt.Turns?.Select(t => t!.DeepClone()) ?? [], new JsonObject { ["role"] = "user", ["content"] = prompt.Input }]),
            ["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = Form(Plain(prompt.Schema)) },
            ["max_completion_tokens"] = prompt.MaxOutput,
            ["temperature"] = 0,
            ["stream"] = false,
        };
        AddSettings(body, prompt);

        HttpStatusCode status;
        TimeSpan? retryAfter;
        byte[] bytes;
        try
        {
            using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, Json)) { Headers = { ContentType = new("application/json") } };
            using var response = await _http.PostAsync(_path, content, ct); // reads the whole reply, up to the limit
            (status, retryAfter, bytes) = (response.StatusCode, response.Headers.RetryAfter is { } wait ? wait.Delta ?? wait.Date - DateTimeOffset.UtcNow : null, await response.Content.ReadAsByteArrayAsync(ct));
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded) { return new(""); } // too long to be a reply
        catch (HttpRequestException) { throw new AiProviderException(AiFault.Unreachable); }

        if (status != HttpStatusCode.OK) return Failed((int)status, bytes) is { } fault ? throw new AiProviderException(fault, retryAfter) : new("");
        return Read(bytes);
    }

    /// <summary>The model's text if there is exactly one finished reply. Otherwise an empty one, which no check lets through.</summary>
    private static AiReply Read(byte[] bytes)
    {
        Reply? reply;
        try { reply = JsonSerializer.Deserialize<Reply>(bytes, JsonSerializerOptions.Web); reply = reply?.Result ?? reply; }
        catch (JsonException) { return new(""); }
        // No size, or one that can't be true: none. Every request has a text and every reply took some work. If the parts are less than the whole, the rest counts as output, which costs more.
        AiReply Of(string text) => reply?.Usage is { Prompt_tokens: int tokensIn and > 0, Completion_tokens: int tokensOut and > 0 } usage ? new(text, tokensIn, Math.Max(tokensOut, (usage.Total_tokens ?? 0) - tokensIn)) : new(text);
        if (reply?.Choices is not [{ Message: { } message } choice]) return Of("");
        if (message.Refusal is { Length: > 0 } || choice.Finish_reason == "content_filter") throw new AiProviderException(AiFault.Refused);
        var tools = message.Tool_calls is { ValueKind: not JsonValueKind.Null } calls && (calls.ValueKind != JsonValueKind.Array || calls.GetArrayLength() > 0);
        return Of(choice.Finish_reason == "stop" && !tools ? message.Content ?? "" : ""); // "length": cut off
    }

    /// <summary>What a failure means. Null: the provider threw away the model's own reply, because it didn't fit the form.</summary>
    private AiFault? Failed(int status, byte[] body)
    {
        string? code = null;
        try
        {
            var error = JsonNode.Parse(body);
            code = (error?["errors"] is JsonArray { Count: > 0 } all ? all[0]?["code"] : error?["error"]?["code"])?.ToString();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { } // no code, so the status decides
        return status switch
        {
            400 when code == "json_validate_failed" => null,
            401 or 403 => AiFault.KeyRejected,
            429 => Limited(code),
            408 or >= 500 => AiFault.ServerError,
            _ => AiFault.Rejected, // also a redirect: it isn't followed
        };
    }

    // ---------- What differs ----------
    private protected abstract JsonObject Form(JsonNode schema);
    private protected virtual void AddSettings(JsonObject body, AiPrompt prompt) { }
    private protected virtual AiFault Limited(string? code) => AiFault.RateLimited;

    /// <summary>The same form in the plainest words, because a strict mode knows only some of JSON Schema: no references, a type for every list of names, and no null where Verity's checks refuse it. Free text gets its longest length, which a provider may ignore.</summary>
    internal static JsonNode Plain(JsonNode schema)
    {
        var plain = Copy(schema);
        plain["type"] = "object";
        return plain;

        JsonNode Copy(JsonNode node)
        {
            if (node is JsonObject o)
            {
                if (o["$ref"]?.GetValue<string>() is { } path) return Copy(path[2..].Split('/').Aggregate(schema, (at, part) => at[part]!)); // "#/properties/…". Verity's forms don't contain themselves
                var copy = new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, p.Value is null ? null : Copy(p.Value))));
                if (copy["enum"] is JsonArray names && copy["type"] is null) copy["type"] = names.Contains(null) ? new JsonArray("string", "null") : "string";
                if (copy["items"] is JsonObject item && item["type"] is JsonArray types) item["type"] = types.First(t => t!.GetValue<string>() != "null")!.DeepClone();
                foreach (var text in (string[])["reason", "ask"]) if (copy[text] is JsonObject words) words["maxLength"] = SuggestionCheck.MostText; // free text, where a model can repeat itself without end
                return copy;
            }
            return node is JsonArray a ? new JsonArray([.. a.Select(n => n is null ? null : Copy(n))]) : node.DeepClone();
        }
    }
}

/// <summary>
/// Cloudflare Workers AI. The form is only a wish there: neither candidate is on its list for JSON Mode, and a fit is never promised.
/// Outside this computer it takes only Cloudflare's own address for one account, only the two candidates, and only with a key.
/// </summary>
public sealed partial class CloudflareProvider(string model, Uri address, HttpMessageHandler? transport = null, string? key = null)
    : ChatProvider("cloudflare", model, address, model, Real().IsMatch(address.OriginalString) && (model is AiRoutes.Gemma or AiRoutes.Glm) && key is { Length: > 0 }, transport, key)
{
    [GeneratedRegex(@"\Ahttps://api\.cloudflare\.com/client/v4/accounts/[0-9a-f]{32}/ai/run/\z")] private static partial Regex Real();

    private protected override JsonObject Form(JsonNode schema) => new() { ["name"] = "reply", ["schema"] = schema };
    private protected override void AddSettings(JsonObject body, AiPrompt prompt) => body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = prompt.Think }; // both models reason unless told not to
    private protected override AiFault Limited(string? code) => code switch { "3036" => AiFault.UsedUp, "3040" => AiFault.Busy, _ => AiFault.RateLimited };
}

/// <summary>
/// Groq. Its strict mode holds the model to the form. Verity checks the reply all the same.
/// Outside this computer it takes only Groq's own address, only GPT-OSS 120B, and only with a key.
/// </summary>
public sealed partial class GroqProvider(string model, Uri address, HttpMessageHandler? transport = null, string? key = null)
    : ChatProvider("groq", model, address, "chat/completions", Real().IsMatch(address.OriginalString) && model is AiRoutes.GptOss && key is { Length: > 0 }, transport, key)
{
    [GeneratedRegex(@"\Ahttps://api\.groq\.com/openai/v1/\z")] private static partial Regex Real();

    /// <summary>Its page doesn't name this word among those that strict mode knows, and an unknown one may cost the whole request. SuggestionCheck refuses a text that is too long all the same.</summary>
    [GeneratedRegex(@",""maxLength"":\d+")] private static partial Regex Longest();

    private protected override JsonObject Form(JsonNode schema) => new() { ["name"] = "reply", ["strict"] = true, ["schema"] = JsonNode.Parse(Longest().Replace(schema.ToJsonString(), "")) };
    private protected override void AddSettings(JsonObject body, AiPrompt prompt) => (body["reasoning_effort"], body["include_reasoning"]) = ("low", false); // it always reasons, and nobody here may read or keep that
}
