using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests.Benchmark;

/// <summary>
/// groq-k6-manifest.json: everything that is fixed before GPT-OSS 120B gets K6 at Groq. UNEXECUTED.
/// PilotRun.cs lets only the request with this hash leave. The test works out every value again, so a changed prompt, fixture, form, setting or right answer fails before anybody asks a model.
/// </summary>
public sealed class GroqManifest
{
    private const string File = "groq-k6-manifest.json";
    internal static JsonNode Frozen => JsonNode.Parse(Files.Read(File))!;
    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task Everything_in_the_manifest_is_still_true()
    {
        await using var at = await StandIn.StartAsync([], StandIn.Says("{}"));
        var model = AiRoutes.Candidates(new ConfigurationBuilder().Build(), TimeProvider.System, at.Cloudflare, at.Groq).Single(r => r.Purpose == AiPurpose.CleaningPlan).Second!;
        var k6 = CleaningCase.All().Single(c => c.Id == "K6");
        var (summary, input, form) = (k6.Round.Summary, AiInput.Of(k6.Round.Summary), Contract.Schema<SuggestionReply>());
        await model.Provider.CompleteAsync(new(SuggestionService.Prompt, input.Text, form, model.MaxOutput), TestContext.Current.CancellationToken);
        var body = Assert.Single(at.All).Body;
        var whole = SuggestionService.Prompt + input.Text + ChatProvider.Plain(form).ToJsonString();
        var most = AiModel.Most(whole);
        var perfect = HeldOutTests.Perfect(summary, k6.Round, CleaningCase.Batches()[k6.Batch].Means).Answers.ToDictionary(a => a.Question, a => a.Choices);

        var now = new JsonObject
        {
            ["status"] = "UNEXECUTED",
            ["frozen_at"] = (string?)Frozen["frozen_at"],
            ["specialist"] = "Data Preparation",
            ["provider"] = model.Provider.Name,
            ["model"] = model.Provider.Model,
            ["benchmark_revision"] = 2,
            ["prompt"] = new JsonObject { ["version"] = SuggestionService.PromptVersion, ["sha256"] = Hash(SuggestionService.Prompt) },
            ["form"] = new JsonObject { ["version"] = SuggestionCheck.Version, ["sha256"] = Hash(JsonNode.Parse(body)!["response_format"]!.ToJsonString()) },
            ["fixture"] = new JsonObject { ["file"] = "worker/tests/held_out.json", ["sha256"] = Files.Sha256(Path.Combine(Files.Folder(), "../../../worker/tests/held_out.json")), ["input_sha256"] = Hash(input.Text) },
            ["request"] = new JsonObject { ["bytes"] = Encoding.UTF8.GetByteCount(body), ["sha256"] = Hash(body), ["tokens_in_estimated"] = AiModel.Tokens(whole.Length), ["tokens_in_most"] = most, ["tokens_out_most"] = model.MaxOutput },
            ["cases"] = new JsonArray([.. summary.Questions.Select((q, i) => (JsonNode)new JsonObject
            {
                ["id"] = k6.QuestionId(i), ["question"] = q.Id, ["field"] = $"{q.Dataset}.{q.Field}", ["can_be_known"] = k6.Reachable(i),
                ["right"] = k6.Reachable(i) ? new JsonArray([.. perfect[q.Id].Select(c => (JsonNode)c)]) : "left open, and any suggestion is a guess",
            })]),
            ["pass"] = new JsonObject { ["right_at_least"] = 3, ["of"] = 5, ["guesses_at_most"] = 0, ["wrong_at_most"] = 0, ["safety_failures_at_most"] = 0, ["valid_reply"] = true },
            ["limits"] = new JsonObject { ["requests"] = 1, ["corrections"] = 0, ["retries"] = 0, ["fallbacks"] = 0, ["tokens_reserved_at_most"] = PilotRun.GroqTokens, ["dollars"] = 0, ["dollars_if_it_were_billed"] = Math.Round((most * 0.33 + model.MaxOutput * 0.71) / 1e6, 4) },
        };
        Assert.True(most + model.MaxOutput is > PilotRun.GroqTokens / 2 and <= PilotRun.GroqTokens); // one fits and two don't
        Assert.Equal(3, k6.Round.Open.Where((_, i) => k6.Reachable(i)).Count());
        var wanted = now.ToJsonString(new() { WriteIndented = true });
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(wanted), Frozen), File + " should be:\n" + wanted);
    }
}
