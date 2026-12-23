using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Verity.Api.Application;
using Verity.Api.Domain;

namespace Verity.Api.Infrastructure;

/// <summary>What a model must reply for one question. It never contains results: the model never sees any.</summary>
public sealed record AskDraft(bool Answerable, string Reason, string Sql, string Explanation, string[] FollowUps);

/// <summary>
/// Ask's model calls, with the same chain (MODEL_CHAIN) and rules as worker/verity_worker/llm/service.py: one call per
/// model, one corrective call only when the reply doesn't match the schema, no waiting, and a rejected key skips that provider.
/// </summary>
public sealed class ModelService(HttpClient http, IConfiguration config, ILogger<ModelService> log)
{
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };
    private const string Schema =
        """
        {"type":"object","additionalProperties":false,"required":["answerable","reason","sql","explanation","followUps"],"properties":{
          "answerable":{"type":"boolean","description":"false if the views can't answer the question"},
          "reason":{"type":"string","description":"if not answerable: one short sentence saying what is missing; otherwise empty"},
          "sql":{"type":"string","description":"one SELECT; empty if not answerable"},
          "explanation":{"type":"string","description":"one or two plain sentences on how the answer is worked out, without any results or numbers"},
          "followUps":{"type":"array","maxItems":3,"items":{"type":"string"},"description":"up to 3 other complete questions the views can answer"}}}
        """;

    private sealed class ModelException(string kind, string detail = "") : Exception(kind)
    {
        public string Kind { get; } = kind;
        public string Detail { get; } = detail;
    }

    public async Task<(AskDraft Draft, string Model)> DraftAsync(string prompt, CancellationToken ct, Action<AskStep>? tell = null)
    {
        var keyRejected = false;
        foreach (var entry in config.Required("MODEL_CHAIN").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var local = entry.StartsWith("ollama:", StringComparison.Ordinal);
            var model = local ? entry["ollama:".Length..] : entry;
            if (!local && keyRejected) continue;
            var current = prompt;
            var ready = config[local ? "OLLAMA_BASE_URL" : "GEMINI_API_KEY"] is { Length: > 0 }; // one that isn't set up is never called, so it's never shown
            void Tell(string state, string? note = null)
            {
                if (ready) tell?.Invoke(new("model", state, model, local ? "Ollama" : "Gemini", note));
            }
            for (var call = 0; call < 2; call++)
            {
                try
                {
                    Tell("active");
                    var draft = Parse(local ? await OllamaAsync(model, current, ct) : await GeminiAsync(model, current, ct));
                    log.LogInformation("Ask model call ok: {Model}", entry);
                    Tell("done");
                    return (draft, model);
                }
                catch (ModelException e)
                {
                    log.LogWarning("Ask model call failed: {Model} {Kind}", entry, e.Kind); // never the prompt, the reply or the key
                    Tell("failed", e.Kind switch
                    {
                        "rate_limited" => "had reached its limit",
                        "http_503" => "was overloaded",
                        "timeout" => "took too long to reply",
                        "network" => "couldn’t be reached",
                        "invalid_reply" => "sent a reply Verity couldn’t use",
                        "authentication" or "model_not_found" => "wasn’t available",
                        _ => "couldn’t reply",
                    });
                    keyRejected |= e.Kind == "authentication" && !local;
                    if (e.Kind != "invalid_reply") break;
                    current = $"{prompt}\n\nYour previous reply was rejected ({e.Detail}). Reply again with only a JSON object that matches the schema exactly.";
                }
            }
        }
        throw new ApiException(503, "models_unavailable", "No AI model is available right now, so the question wasn’t answered. Try again in a few minutes.");
    }

    private static AskDraft Parse(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<AskDraft>(text, Strict) is { } draft && draft.FollowUps.All(f => f is not null) && (!draft.Answerable || draft.Sql.Trim() != "")
                ? draft : throw new ModelException("invalid_reply", "a value is missing");
        }
        catch (JsonException)
        {
            throw new ModelException("invalid_reply", "it isn't JSON that matches the schema");
        }
    }

    private async Task<string> GeminiAsync(string model, string prompt, CancellationToken ct)
    {
        if (config["GEMINI_API_KEY"] is not { Length: > 0 } key) throw new ModelException("authentication");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent");
        request.Headers.Add("x-goog-api-key", key);
        request.Content = JsonContent.Create(new
        {
            contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } },
            generationConfig = new { responseMimeType = "application/json", responseJsonSchema = JsonNode.Parse(Schema), temperature = 0, maxOutputTokens = 8192 }, // thinking counts too, and used all of 2048 on some questions
        });
        var reply = await SendAsync(request, TimeSpan.FromSeconds(30), ct);
        // Thinking parts, if any, are marked and left out. No text: blocked, or every token was spent on thinking.
        var parts = reply?["candidates"]?[0]?["content"]?["parts"]?.AsArray() ?? [];
        return string.Concat(parts.Where(p => p?["thought"]?.GetValue<bool>() != true).Select(p => p?["text"]?.GetValue<string>()));
    }

    private async Task<string> OllamaAsync(string model, string prompt, CancellationToken ct)
    {
        if (config["OLLAMA_BASE_URL"] is not { Length: > 0 } url) throw new ModelException("local_unavailable"); // normal when hosted
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{url.TrimEnd('/')}/api/chat");
        request.Content = JsonContent.Create(new
        {
            model, messages = new[] { new { role = "user", content = prompt } }, format = JsonNode.Parse(Schema),
            stream = false, think = false, keep_alive = 0, options = new { temperature = 0, num_ctx = 4096, num_predict = 1024 },
        });
        return (await SendAsync(request, TimeSpan.FromSeconds(180), ct))?["message"]?["content"]?.GetValue<string>() ?? "";
    }

    private async Task<JsonNode?> SendAsync(HttpRequestMessage request, TimeSpan limit, CancellationToken ct)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(limit);
        try
        {
            using var response = await http.SendAsync(request, timer.Token);
            var body = await response.Content.ReadAsStringAsync(timer.Token);
            if (response.IsSuccessStatusCode) return JsonNode.Parse(body);
            throw new ModelException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "authentication",
                HttpStatusCode.BadRequest when body.Contains("api key", StringComparison.OrdinalIgnoreCase) => "authentication", // Gemini reports a bad key as 400
                HttpStatusCode.NotFound => "model_not_found",
                HttpStatusCode.TooManyRequests => "rate_limited",
                var status => $"http_{(int)status}",
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ModelException("timeout");
        }
        catch (HttpRequestException)
        {
            throw new ModelException("network");
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            throw new ModelException("invalid_reply", "it isn't JSON that matches the schema");
        }
    }
}
