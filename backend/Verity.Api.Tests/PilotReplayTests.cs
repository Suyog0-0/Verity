using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;
using Verity.Api.Tests.Benchmark;

namespace Verity.Api.Tests;

/// <summary>
/// The cases of the pilot as a person would meet them: signed in, over HTTP, with a permission, the switches and the adapter for Cloudflare, and a stand-in on this computer in Cloudflare's place.
/// The API has to send exactly what the page of the pilot says. VERITY_REPLAY names folders of <see cref="PilotReplies"/>, and then the real replies kept there come back in place of invented ones. It never asks a provider.
/// </summary>
public sealed class PilotReplayTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[]? Kept = Environment.GetEnvironmentVariable("VERITY_REPLAY")?.Split(':');
    private static readonly string Page = File.ReadAllText(Path.Combine(Files.Folder(), "../../docs/v3/ai-provider-integration-readiness.md"));

    public static TheoryData<string> Cases => [.. (string[])["K6", "K1", .. PilotTests.Ask]];

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task The_API_sends_the_request_of_the_page_and_shows_only_what_was_checked(string id)
    {
        var real = Kept?.Select(folder => Directory.GetFiles(folder, $"*-{id}-first.body").SingleOrDefault()).FirstOrDefault(f => f is not null);
        Assert.SkipWhen(Kept is not null && real is null, "No real reply was kept for this case.");
        var cleaning = CleaningCase.All().SingleOrDefault(c => c.Id == id);
        var body = real is not null ? await File.ReadAllTextAsync(real, Ct)
            : "{\"result\":" + StandIn.Chat(cleaning is { } c ? JsonSerializer.Serialize(HeldOutTests.Perfect(c.Round.Summary, c.Round, CleaningCase.Batches()[c.Batch].Means), Contract.Json) : new Script("ask-replies.json").For(Script.Basis, id, 1).Single().Text) + "}";
        await using var at = await StandIn.StartAsync([StandIn.Status(200, body), StandIn.Status(200, body)]); // the second one is for a correction, which the product may ask for
        await ApiFixture.ScalarAsync<int>("with u as (delete from app.ai_quota_uses where pool like 'cloudflare:%') select 1"); // the database knows one account for each provider
        await ApiFixture.ScalarAsync<int>("with p as (delete from app.ai_quota_pools where pool like 'cloudflare:%') select 1");
        var purpose = cleaning is null ? AiPurpose.Ask : AiPurpose.CleaningPlan;
        var config = new ConfigurationBuilder().AddInMemoryCollection([new("AI_CLOUDFLARE_POOL", "replay"), new("AI_CLOUDFLARE_NEURONS_PER_DAY", "8000"), new("AI_CLOUDFLARE_REQUESTS_PER_MINUTE", "10")]).Build();
        var route = AiRoutes.Candidates(config, TimeProvider.System, at.Cloudflare, at.Groq).Single(r => r.Purpose == purpose) with { Second = null };
        await using var app = api.WithWebHostBuilder(b => b.UseAi().ConfigureTestServices(s => { s.UseOldForms(); s.AddSingleton(route); }));

        var waiting = cleaning is null ? null : await SuggestionTests.Wait(cleaning.Round);
        var user = waiting?.User ?? await AskAccuracyTests.Loaded.Value;
        var http = SuggestionTests.Client(app, user);
        await http.DeleteAsync($"/api/ai/permissions/{DataSummary.Named(purpose)}", Ct); // the cases of Ask share one person
        await PressAsync(); // without a yes, or after it was taken back, nothing leaves
        Assert.Equal("0+0", at.Calls);
        // The same text as in the other tests: a newer one would take their permission away
        var notice = await ApiFixture.ScalarAsync<string>("with n as (insert into app.ai_notices (id, purpose, provider, model, body) values (md5($1 || $2 || $3), $1, $2, $3, 'A text for tests.') on conflict do nothing) select md5($1 || $2 || $3)",
            DataSummary.Named(purpose), route.First.Provider.Name, route.First.Provider.Model);
        (await http.PutAsync($"/api/ai/permissions/{notice}", null, Ct)).EnsureSuccessStatusCode();

        var shown = await PressAsync();
        TestContext.Current.TestOutputHelper!.WriteLine($"{id}, {(real is null ? "invented" : "real")} reply, {at.Calls} requests\n{shown}");
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(at.All.First().Body)))[..16];
        Assert.Contains(Page.Split('\n'), l => l.StartsWith($"| {id} |") && l.EndsWith($"| `{hash}` |"));
        Assert.EndsWith("+0", at.Calls);
        if (waiting is not null)
        {
            Assert.Equal(0L, await ApiFixture.ScalarAsync<long>("select (select count(*) from app.answers where owner_id = $1) + (select count(*) from app.approvals where owner_id = $1)", user)); // a suggestion decides nothing
            if (real is null) Assert.Contains("\"status\":\"ready\"", shown);
        }
        else if (real is null) Assert.Contains("\"outcome\":\"answered\"", shown);

        async Task<string> PressAsync() => await (waiting is not null ? await waiting.Ask(http) : await http.PostAsJsonAsync("/api/ask/agent", new { question = AskCase.All.Single(c => c.Id == id).Question }, Ct)).Content.ReadAsStringAsync(Ct);
    }
}
