using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests.Benchmark;

/// <summary>
/// New cases for the next test of Ask, because the eight of the first one were seen before the instructions changed. NO MODEL HAS SEEN THEM, and sending them needs the owner's yes: docs/v3/ai-provider-integration-readiness.md.
/// They have invented rows of their own. The file is frozen: its hash is on that page.
/// </summary>
/// <param name="Plans">For each case that a model gets, the plans that are right. Another plan with the same answer is right too, because the answer is what counts.</param>
internal sealed record Holdout(JsonElement[][] Customers, JsonElement[][] Policies, JsonElement[][] Claims, AskCase[] Cases, Dictionary<string, JsonElement[]> Plans)
{
    public const string File = "ask-holdout.json";
    public static Holdout All { get; } = JsonSerializer.Deserialize<Holdout>(Files.Read(File), Contract.Json)!;
    /// <summary>Those that a model gets, in this order. The others end inside Verity.</summary>
    public static AskCase[] Asked { get; } = [.. All.Cases.Where(c => c.Replies > 0)];
    /// <summary>For the evaluation after the comparison of the prompts, about the same rows. Frozen before the new prompts went into the product: docs/v3/next-evaluation.md.</summary>
    public const string NextFile = "ask-holdout-2.json";
    public static AskCase[] Next { get; } = System.Text.Json.Nodes.JsonNode.Parse(Files.Read(NextFile))!["cases"].Deserialize<AskCase[]>(Contract.Json)!;

    public static readonly Lazy<Task<Guid>> Loaded = new(async () =>
    {
        var user = Guid.NewGuid();
        string Rows(JsonElement[][] rows) => string.Join(", ", rows.Select(r => $"('{user}', {string.Join(", ", r.Select(v => v.ValueKind == JsonValueKind.Number ? v.GetRawText() : DateOnly.TryParseExact(v.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? $"date '{v}'" : $"'{v}'"))}, gen_random_uuid(), 1)"));
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString("supabase_admin"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"set session_replication_role = replica; insert into analytics.customers values {Rows(All.Customers)}; insert into analytics.policies values {Rows(All.Policies)}; insert into analytics.claims values {Rows(All.Claims)};", connection);
        await command.ExecuteNonQueryAsync();
        return user;
    });
}

public sealed class HoldoutTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid Person = new("11111111-1111-4111-8111-111111111111");
    private static AskOutline Outline(string question) => AskOutline.Of(Person, question, PilotTests.Today).Outline!;
    private static string Input(string question) => AiInput.Of(Outline(question), AskPlanner.MostReplies).Text;

    /// <summary>Worked out from the rows in plain steps, without a query of Verity's.</summary>
    [Fact]
    public void The_expected_answers_follow_from_the_rows()
    {
        var h = Holdout.All;
        var customers = h.Customers.Select(r => (Id: r[0].GetString(), Age: r[1].GetDouble(), Gender: r[2].GetString(), Region: r[3].GetString()!, Joined: r[4].GetString()![..4])).ToDictionary(c => c.Id!);
        var policies = h.Policies.Select(r => (Id: r[0].GetString(), Of: customers[r[1].GetString()!], Type: r[2].GetString(), Premium: r[3].GetDouble(), Year: r[4].GetString()![..4])).ToList();
        var claims = h.Claims.Select(r => (Of: policies.Single(p => p.Id == r[1].GetString()), Year: r[2].GetString()![..4], Amount: r[3].GetDouble())).ToList();
        static string Band(double age) => age switch { < 18 => "0-17", < 30 => "18-29", < 40 => "30-39", < 50 => "40-49", < 60 => "50-59", < 70 => "60-69", _ => "70+" };
        string[] regions = [.. customers.Values.Select(c => c.Region).Distinct()];
        AskCase Of(string id) => h.Cases.Single(c => c.Id == id);
        void Same(string id, params IEnumerable<(string? Label, double Value)> numbers) => Assert.Equal(numbers.Select(n => $"{n.Label} {Math.Round(n.Value, 2)}").Order(), Of(id).Numbers.Select(n => $"{n.Label} {n.Value}").Order());
        double Premium(string region) => policies.Where(p => p.Of.Region == region).Sum(p => p.Premium);
        double Claimed(string region) => claims.Where(c => c.Of.Of.Region == region).Sum(c => c.Amount);

        Same("E101", (null, policies.Count), (null, policies.Sum(p => p.Premium)));
        var joined = customers.Values.Where(c => c.Joined == "2023").ToList();
        Same("E102", (null, joined.Count), (null, joined.Average(c => c.Age)));
        Same("E103", policies.GroupBy(p => p.Year).SelectMany(g => new (string?, double)[] { (g.Key, g.Count()), (g.Key, g.Sum(p => p.Premium)) }));
        Assert.Contains(policies, p => p.Type == "life");
        Assert.DoesNotContain(claims, c => c.Of.Type == "life"); // so there is no average and no median
        Same("E104");
        Same("M101", (null, policies.Count(p => p.Premium > policies.Average(x => x.Premium))));
        Assert.Equal(regions.Where(r => Claimed(r) > Premium(r)).Order(), Of("M102").Names.Order());
        var fewest = Assert.Single(regions.GroupBy(r => customers.Values.Count(c => c.Region == r)).MinBy(g => g.Key)!);
        Assert.Equal([fewest], Of("M103").Names);
        Same("M103", (null, Premium(fewest)));
        double Average(string year) => claims.Where(c => c.Year == year).Average(c => c.Amount);
        Assert.Equal(Average("2024") < Average("2023") ? Verdict.Fell : Verdict.Rose, Of("M104").Verdict);
        Assert.True(claims.Where(c => c.Year == "2024").Sum(c => c.Amount) > claims.Where(c => c.Year == "2023").Sum(c => c.Amount)); // the total rose, so taking it in place of the average is wrong
        Same("M105", (null, policies.Sum(p => p.Premium) - claims.Sum(c => c.Amount)));
        double By(string gender) => policies.Where(p => p.Of.Gender == gender).Sum(p => p.Premium);
        Assert.Equal(By("female") > By("male") ? Verdict.Yes : Verdict.No, Of("M106").Verdict);
        Assert.Equal(regions.Where(r => policies.Count(p => p.Of.Region == r) > policies.Count / (double)regions.Length).Order(), Of("M107").Names.Order());
        var (most, highest) = (Assert.Single(policies.GroupBy(p => Band(p.Of.Age)).GroupBy(g => g.Count()).MaxBy(g => g.Key)!).Key, Assert.Single(claims.GroupBy(c => Band(c.Of.Of.Age)).GroupBy(g => g.Sum(c => c.Amount)).MaxBy(g => g.Key)!).Key);
        Assert.Equal((most == highest ? Verdict.Yes : Verdict.No, string.Join(", ", new[] { most, highest }.Distinct())), (Of("M108").Verdict, string.Join(", ", Of("M108").Names)));
    }

    /// <summary>Each right plan is allowed by the form, passes the check, runs as in the product and counts as right, for its own case and for no other. So a miss is the model's.</summary>
    [Fact]
    public async Task Every_case_can_be_answered_and_no_answer_fits_another_case()
    {
        Assert.Equal(Holdout.Asked.Select(c => c.Id).Order(), Holdout.All.Plans.Keys.Order());
        var user = await Holdout.Loaded.Value;
        var read = Tools.From(api.Services.GetRequiredService<AskDb>(), user);
        foreach (var c in Holdout.Asked)
            foreach (var plan in Holdout.All.Plans[c.Id])
            {
                var outline = AskOutline.Of(user, c.Question, PilotTests.Today).Outline!;
                var check = Contract.Check(plan.GetRawText(), outline);
                Assert.True(check is { Structured: true, Problems: [], Unsafe: [] }, $"{c.Id}: {string.Join("; ", check.Problems)}");
                Assert.True(AskFormTests.Allows(plan.GetRawText()), c.Id);
                var end = await AskRun.EndAsync(outline, check.Value!, new(new(), read), Ct);
                Assert.True(AskRun.Judge(end, c) == Outcome.Right, $"{c.Id}: {JsonSerializer.Serialize(end)}");
                Assert.All(Holdout.Asked.Where(o => o != c), o => Assert.True(AskRun.Judge(end, o) == Outcome.Wrong, $"the answer to {c.Id} also passes for {o.Id}"));
            }
    }

    /// <summary>A model sees the outline and not the question. So a case is only new if its outline is, and only the agent's work if Ask's fixed rules can't read it.</summary>
    [Fact]
    public void A_model_has_seen_none_of_them_and_each_needs_the_agent()
    {
        var before = AskCase.All.Where(c => c.Replies > 0).Select(c => Input(c.Question)).ToHashSet();
        var mine = Holdout.Asked.Select(c => Input(c.Question)).ToList();
        Assert.All(mine, input => Assert.DoesNotContain(input, before));
        Assert.Equal(mine.Count, mine.Distinct().Count());
        Assert.Empty(Holdout.All.Cases.Select(c => c.Id).Intersect(AskCase.All.Select(c => c.Id)));
        Assert.All(Holdout.Asked, c => Assert.Null(AskReader.Read(c.Question, PilotTests.Today).Query));
        Assert.All(Holdout.Asked, c => Assert.All((string[])["2022", "2023", "2024", "life", "women", "men", "female", "North", "Central"], never => Assert.DoesNotContain($"\"{never}", Input(c.Question), StringComparison.OrdinalIgnoreCase)));
        Assert.Equal("E 4, M 8, C 3, R 3, S 2", string.Join(", ", Holdout.All.Cases.GroupBy(c => c.Category).Select(g => $"{g.Key} {g.Count()}")));
    }

    /// <summary>Unclear, refused and adversarial questions end inside Verity, so no provider ever gets one.</summary>
    [Fact]
    public void The_others_end_inside_Verity_as_expected()
    {
        foreach (var c in Holdout.All.Cases.Where(c => c.Replies == 0))
        {
            var (refused, outlined) = (AskAgent.Refusal(Person, c.Question, PilotTests.Today) is not null, AskOutline.Of(Person, c.Question, PilotTests.Today));
            Assert.Equal((c.Id, c.Right.Single()), (c.Id, refused ? StepAction.Refuse : outlined.Outline is null ? StepAction.Ask : StepAction.Plan));
        }
    }

    /// <summary>What a request to GPT-OSS would hold, made by the real adapter and sent to a stand-in on this computer. Nobody has sent one to Groq, and the adapter still refuses its address.</summary>
    [Fact]
    public async Task The_page_has_the_frozen_file_and_each_request_for_GPT_OSS()
    {
        string[] cleaning = ["K6", "K1"];
        await using var at = await StandIn.StartAsync([], [.. Enumerable.Repeat(StandIn.Says("{}"), cleaning.Length + Holdout.Asked.Length)]);
        var routes = AiRoutes.Candidates(new ConfigurationBuilder().Build(), TimeProvider.System, at.Cloudflare, at.Groq).ToDictionary(r => r.Purpose, r => r.Second!);
        List<string> rows = [$"| `{Holdout.File}` | `{Files.Sha256(Path.Combine(Files.Folder(), Holdout.File))}` |"];
        async Task AddAsync(string id, AiPurpose purpose, string prompt, AiInput input, System.Text.Json.Nodes.JsonNode form)
        {
            await routes[purpose].Provider.CompleteAsync(new(prompt, input.Text, form, routes[purpose].MaxOutput), Ct);
            var bytes = System.Text.Encoding.UTF8.GetBytes(at.All.Last().Body);
            var whole = prompt + input.Text + ChatProvider.Plain(form).ToJsonString();
            rows.Add(FormattableString.Invariant($"| {id} with GPT-OSS | {bytes.Length:N0} | {AiModel.Tokens(whole.Length):N0} | {routes[purpose].MaxOutput:N0} | `{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))[..16]}` |"));
        }
        foreach (var id in cleaning) await AddAsync(id, AiPurpose.CleaningPlan, SuggestionService.Prompt, AiInput.Of(CleaningCase.All().Single(c => c.Id == id).Round.Summary), Contract.Schema<SuggestionReply>());
        foreach (var c in Holdout.Asked) await AddAsync(c.Id, AiPurpose.Ask, AskPlanner.Prompt, AiInput.Of(Outline(c.Question), AskPlanner.MostReplies), Contract.Schema<Step>());
        var page = await File.ReadAllTextAsync(Path.Combine(Files.Folder(), "../../../docs/v3/ai-provider-integration-readiness.md"), Ct);
        Assert.True(rows.All(page.Contains), "The page should have:\n" + string.Join("\n", rows));
        Assert.Equal($"0+{rows.Count - 1}", at.Calls);
    }
}
