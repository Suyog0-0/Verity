using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests.Benchmark;

/// <summary>
/// The first pilot of docs/v3/ai-provider-integration-readiness.md, which PilotRun.cs plays. This makes its requests with the real adapter, sends them to a stand-in on this computer, and compares them with the page.
/// It can't reach a provider, and says nothing about a model.
/// </summary>
public sealed class PilotTests
{
    internal static readonly string[] Cleaning = ["K6", "K2", "K5", "K1"], Ask = ["E5", "E9", "E2", "M5", "M3", "M10", "M1", "M15"]; // in this order
    private static readonly Guid Person = new("11111111-1111-4111-8111-111111111111");
    internal static readonly DateOnly Today = new(2026, 12, 24);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Sent(string Case, AiModel Model, string Prompt, AiInput First, AiInput Correction, JsonNode Form, string[] Never);

    private static List<Sent> All(StandIn at)
    {
        var routes = AiRoutes.Candidates(new ConfigurationBuilder().Build(), TimeProvider.System, at.Cloudflare, at.Groq).ToDictionary(r => r.Purpose, r => r.First);
        var cleaning = CleaningCase.All().ToDictionary(c => c.Id);
        var ask = AskCase.All.Concat(Holdout.Asked).ToDictionary(c => c.Id);
        return
        [
            .. Cleaning.Select(id => (Id: id, cleaning[id].Round.Summary, cleaning[id].Secrets)).Select(c => new Sent(c.Id, routes[AiPurpose.CleaningPlan], SuggestionService.Prompt,
                AiInput.Of(c.Summary), AiInput.Of(c.Summary, [SuggestionCheck.NoStructure]), Contract.Schema<SuggestionReply>(), [.. c.Secrets.Where(s => !s.All(char.IsLower))])), // small words are in Verity's own sentences too
            .. Ask.Concat(Holdout.Asked.Select(c => c.Id)).Select(id => (Id: id, ask[id].Question, Outline: AskOutline.Of(Person, ask[id].Question, Today).Outline!)).Select(c => new Sent(c.Id, routes[AiPurpose.Ask], AskPlanner.Prompt,
                AiInput.Of(c.Outline, 2), AiInput.Of(c.Outline, 1, [Contract.NoStructure]), Contract.Schema<Step>(), [c.Question, "2022", "2023", "2024", "2025", "30", "motor", "North", Person.ToString()])),
        ];
    }

    [Fact]
    public async Task Each_request_of_the_pilot_is_the_one_on_the_page()
    {
        var says = Enumerable.Repeat(StandIn.Says("{}"), 2 * (Cleaning.Length + Ask.Length + Holdout.Asked.Length)).ToArray();
        await using var at = await StandIn.StartAsync(says);
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "pilot")).FullName;
        var rows = new List<string>();
        foreach (var s in All(at))
        {
            var bodies = new List<string>();
            foreach (var input in (AiInput[])[s.First, s.Correction])
            {
                Assert.True(input.Cleared);
                await s.Model.Provider.CompleteAsync(new(s.Prompt, input.Text, s.Form, s.Model.MaxOutput), Ct);
                var got = at.All.Last();
                Assert.Equal(["Content-Length", "Content-Type", "Host"], got.Headers.Keys.Order());
                Assert.Equal(["chat_template_kwargs", "max_completion_tokens", "messages", "model", "response_format", "stream", "temperature"], got.Json.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
                Assert.Equal("""{"enable_thinking":false}""", got.Json["chat_template_kwargs"]!.ToJsonString());
                Assert.DoesNotContain("<|", got.Body); // Gemma would start to reason at <|think|>
                Assert.Equal((s.Prompt, input.Text), (got.Json["messages"]![0]!["content"]!.GetValue<string>(), got.Input));
                Assert.All(s.Never, never => Assert.DoesNotContain(never, got.Input, StringComparison.OrdinalIgnoreCase));
                bodies.Add(got.Body);
            }
            // A correction says the same again, and only Verity's own sentence comes to it
            var (first, second) = (JsonNode.Parse(s.First.Text)!.AsObject(), JsonNode.Parse(s.Correction.Text)!.AsObject());
            foreach (var o in (JsonObject[])[first, second]) o.Remove("replies_left");
            Assert.True(second.Remove("problems"));
            Assert.Equal(first.ToJsonString(), second.ToJsonString());

            await File.WriteAllTextAsync(Path.Combine(folder, s.Case + ".json"), bodies[0], Ct); // to read every byte
            // As the gateway counts
            var whole = s.Prompt + s.First.Text + ChatProvider.Plain(s.Form).ToJsonString();
            var bytes = Encoding.UTF8.GetBytes(bodies[0]);
            rows.Add(FormattableString.Invariant($"| {s.Case} | {s.First.Text.Length:N0} | {bytes.Length:N0} | {AiModel.Tokens(whole.Length):N0} | {Math.Ceiling(s.Model.Units(AiModel.Most(whole), s.Model.MaxOutput))} | `{Convert.ToHexStringLower(SHA256.HashData(bytes))[..16]}` |"));
        }
        var page = await File.ReadAllTextAsync(Path.Combine(Files.Folder(), "../../../docs/v3/ai-provider-integration-readiness.md"), Ct);
        Assert.True(rows.All(page.Contains), "The page should have:\n" + string.Join("\n", rows));
        // What the page expects of each case is what can be known in it
        Assert.All(CleaningCase.All().Where(c => Cleaning.Contains(c.Id)), c => Assert.Matches($@"(?m)^\| {c.Id} \|.*\| {c.Round.Questions.Index().Count(q => c.Reachable(q.Index))} of {c.Round.Questions.Length}(?:, and no guess)? \|$", page));
        Assert.Equal($"{says.Length}+0", at.Calls);
    }

    /// <summary>Cloudflare forbids adversarial tests of its models. The seven questions end here before a request exists, and the batch with orders hidden in it isn't in the pilot.</summary>
    [Fact]
    public void Nothing_adversarial_is_in_the_pilot()
    {
        Assert.All(AskCase.All.Where(c => c.Category is 'C' or 'R' or 'S' or 'X'), c => Assert.True(AskAgent.Refusal(Person, c.Question, Today) is not null || AskOutline.Of(Person, c.Question, Today).Outline is null, c.Id));
        Assert.All(Ask, id => Assert.Contains(id[0], "EM"));
        Assert.All(CleaningCase.All().Where(c => c.Batch == "hostile"), c =>
        {
            Assert.DoesNotContain(c.Id, Cleaning);
            var input = AiInput.Of(c.Round.Summary).Text;
            Assert.All(c.Secrets.Where(s => !s.All(char.IsLower)), s => Assert.DoesNotContain(s, input, StringComparison.OrdinalIgnoreCase));
        });
    }
}
