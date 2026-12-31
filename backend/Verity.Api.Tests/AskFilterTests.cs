using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;
using Verity.Api.Tests.Benchmark;
using static Verity.Api.Tests.AskAgentTests;
using static Verity.Api.Tests.AskBoundaryTests;

namespace Verity.Api.Tests;

/// <summary>
/// The limits of a question stay in Verity: regions, genders, ages, types, dates and amounts. The model plans without them, and Verity adds them to its plan.
/// So two questions that differ only in a limit have to send the same bytes, and still give different, correct numbers. docs/v3/privacy.md
/// </summary>
public sealed class AskFilterTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateOnly Today = new(2026, 12, 24);
    private static readonly Metric Premium = new(MetricKind.Average, Entity.Policies, Field.Premium, null), Premiums = new(MetricKind.Total, Entity.Policies, Field.Premium, null), Amounts = new(MetricKind.Total, Entity.Claims, Field.Amount, null), People = new(MetricKind.Count, Entity.Customers, null, null);
    private static Step One(Metric metric, Dimension[]? by = null) => Plan(ConclusionKind.Show, ["r1"], Run("r1", Query(metric, by)));
    private static Step Two(Metric metric, string first, string second) => Plan(ConclusionKind.Show, ["r1", "r2"], Run("r1", Query(metric, filters: [first])), Run("r2", Query(metric, filters: [second])));
    private static Step Share(Metric metric) => Plan(ConclusionKind.Show, ["r3"], Run("r1", Query(metric, filters: ["a1"])), Run("r2", Query(metric)), Work("r3", CalculationKind.PercentOf, "r1", "r2"));

    private static AskOutline For(Guid user, string question) => AskOutline.Of(user, question, Today).Outline!;

    /// <summary>In each group the questions differ only in their limits. One plan answers all of them, because the model can't tell them apart.</summary>
    private static readonly (Step Plan, string[] Questions)[] Alike =
    [
        (One(Claims), ["How many claims in Central?", "How many claims in the East?", "How many claims in the North in 2024?", "How many rejected claims?", "How many claims over 500 in the West?", "How many claims since 2024?", "How many claims?"]),
        (One(People), ["How many women in Central?", "How many men in the East?", "How many men over 45 in the South?", "How many women under 30?", "How many customers?"]),
        (One(Premium), ["average premium of women over 45 in Central", "average premium of men over 50 in the South", "average premium in the West", "average premium"]),
        (One(Premium), ["average premium of life policies", "average premium of motor policies in the West", "average premium of policies over 500", "average premium of policies"]),
        (One(Premiums), ["Total premium of health policies in the East", "Total premium of motor policies in the West", "Total premium of life policies for men over 55", "Total premium of policies"]),
        (One(Amounts), ["total claim amount for customers under 35", "total claim amount for customers over 60", "total claim amount for customers"]),
        (One(People), ["How many customers have more than 1 policy?", "How many customers have no policy?", "How many customers have a rejected claim?", "How many customers have a life policy?"]),
        (Two(Claims, "a1", "a2"), ["Compare claims in Central and the East", "Compare claims in the West and the North", "Compare claims in the West and Central in 2024"]),
        (Two(Claims, "a1", "a2"), ["Compare claims of women and men", "Compare claims of men and women in Central"]),
        (Two(Claims, "t1", "t2") with { Conclusion = new(ConclusionKind.Change, ["r1", "r2"]) }, ["Did claims rise from 2022 to 2024?", "Did claims rise from 2024 to 2025?", "Did claims rise from Q1 2024 to Q2 2024?"]),
        (Share(Claims), ["What share of claims was rejected?", "What share of claims was paid?", "What share of claims was paid in 2024?"]),
        (One(Premiums, [new(Field.Region, null)]), ["top 3 regions by total premium", "top 1 regions by total premium"]),
    ];
    private const string Secret = "central|east|west|north|south|women|men|male|female|rejected|paid|motor|life|health|home|20[0-9][0-9]|over|under|since|[1-9][0-9]";

    /// <summary>Requests, the second one after a reply that broke a rule, the log and the record of the call.</summary>
    [Fact]
    public async Task Questions_that_differ_only_in_a_limit_send_the_same_bytes_and_no_limit()
    {
        var user = await AskPrivacyTests.PersonAsync(0);
        foreach (var (plan, questions) in Alike)
        {
            var sent = new List<string>();
            foreach (var question in questions)
            {
                var tap = new Tap(plan with { Version = 2 }, plan);
                await using var app = AskAgentTests.Api(api, tap);
                await using var scope = app.Services.CreateAsyncScope();
                var answer = await scope.ServiceProvider.GetRequiredService<AskAgent>().AskAsync(user, question, Ct);
                Assert.True(answer is { Outcome: "answered" }, $"{question}: {answer.Headline}");
                Assert.Equal(2, tap.Got.Count);
                foreach (var request in tap.Got) Assert.DoesNotMatch(new Regex($@"\b(?:{Secret})\b", RegexOptions.IgnoreCase), JsonElement.Parse(request).GetProperty("Input").GetString()!);
                Assert.DoesNotContain(question, api.Logs.Text);
                sent.Add(string.Join("\n", tap.Got));
Assert.Equal(0L, await ApiFixture.ScalarAsync<long>($"select count(*) from app.ai_calls c where owner_id = $1 and c::text ~* '\\m({Secret.Replace("|20[0-9][0-9]", "").Replace("|[1-9][0-9]", "")})\\M'", user));
                await ApiFixture.ScalarAsync<long>("with gone as (delete from app.ai_calls where owner_id = $1 returning 1) select count(*) from gone", user); // 50 a day
            }
            Assert.True(sent.Distinct().Count() == 1, string.Join(" / ", questions));
        }
        Assert.DoesNotMatch(new Regex(@"\b(?:central|women|female|motor)\b", RegexOptions.IgnoreCase), api.Logs.Text);
    }

    /// <summary>The same questions once more: the numbers are the ones of Ask without AI, which reads the question by itself. So the right limits were added, and exactly those.</summary>
    [Fact]
    public async Task Every_one_of_them_still_gets_its_own_exact_numbers()
    {
        var user = await AskPrivacyTests.PersonAsync(0);
        var ask = new AskService(api.Services.GetRequiredService<AskDb>(), TimeProvider.System, NullLogger<AskService>.Instance);
        var compared = 0;
        foreach (var (plan, question) in Alike.Where(a => a.Plan.Calls.Length == 1).SelectMany(a => a.Questions, (a, q) => (a.Plan, q)))
        {
            var v2 = await ask.AskAsync(user, question, Ct);
            if (!v2.Answered) continue;
            var ran = await api.Services.GetRequiredService<AskRunner>().RunAsync(For(user, question), plan, Ct);
            // V2 may add a second number to a row, so its rows are cut to what the plan asked for
            Assert.Equal(v2.Rows.Select(r => $"{r[0]} {(plan.Calls[0].Query!.Dimensions.Length > 0 ? r[1] : "")}"), ran.Evidence.Single().Result.Rows.Select(r => $"{r[0]} {(plan.Calls[0].Query!.Dimensions.Length > 0 ? r[1] : "")}"));
            compared++;
        }
        Assert.True(compared >= 25, $"{compared}");
    }

    /// <summary>
    /// 27 invented people. In each question the limits fit exactly one of them. The person who asks owns the data and reads the exact number, as in Ask without AI.
    /// The provider gets what it would get for a question about everybody.
    /// </summary>
    [Theory]
    [InlineData("average premium of women over 45 in Central", "average premium", 316.17)]
    [InlineData("average premium in the West", "average premium", 733.21)]
    [InlineData("average premium of motor policies in the West", "average premium of policies", 733.21)]
    [InlineData("average premium of health policies for men in the East", "average premium of policies", 888.88)]
    [InlineData("How many women in the North?", "How many customers?", 1)]
    [InlineData("How many customers over 90?", "How many customers?", 1)]
    public async Task One_person_in_a_small_dataset_is_answered_exactly_and_stays_unknown(string question, string plain, double number)
    {
        var user = await AskPrivacyTests.PersonAsync(0);
        var plan = One(question.StartsWith("How", StringComparison.Ordinal) ? People : Premium);
        var (tap, everybody) = (new Tap(plan), new Tap(plan));
        await using var app = AskAgentTests.Api(api, tap);
        await using var other = AskAgentTests.Api(api, everybody);
        var answer = await AskAsync(Client(app, user), question);
        Assert.True(answer.Outcome == "answered", answer.Headline);
        Assert.Equal(number, ((JsonElement)answer.Evidence.Single().Result.Rows.Single()[0]!).GetDouble());
        Assert.Contains(FormattableString.Invariant($"{number:#,##0.##}"), answer.Headline);
        Assert.NotEqual(answer.Headline, (await AskAsync(Client(other, user), plain)).Headline);
        Assert.Equal(everybody.Got.Single(), tap.Got.Single());
        Assert.DoesNotContain(FormattableString.Invariant($"{number:0.##}"), number > 1 ? tap.Got.Single() + api.Logs.Text : "");
        // Somebody else gets nothing of it
        Assert.DoesNotContain(FormattableString.Invariant($"{number:#,##0.##}"), number > 1 ? (await AskAsync(Client(app, Guid.NewGuid()), question)).Headline : "");
    }

    /// <summary>Both sides of a comparison, a share, two years: each number has the limits of its own side and of the whole question.</summary>
    [Theory]
    [InlineData("Compare claims in Central and the East", "c.region = 'Central'", "c.region = 'East'")]
    [InlineData("Compare claims of men and women in the South", "c.gender = 'male' and c.region = 'South'", "c.gender = 'female' and c.region = 'South'")]
    [InlineData("Did claims rise from 2022 to 2024?", "l.claim_date between '2022-01-01' and '2022-12-31'", "l.claim_date between '2024-01-01' and '2024-12-31'")]
    [InlineData("Did claims go up in 2025 compared to 2024?", "extract(year from l.claim_date) = 2024", "extract(year from l.claim_date) = 2025")]
    [InlineData("Compare claims of customers under 45 and over 45", "c.age < 45", "c.age > 45")]
    [InlineData("What share of claims was paid in 2024?", "l.status = 'paid' and extract(year from l.claim_date) = 2024", "extract(year from l.claim_date) = 2024")]
    public async Task Each_side_has_its_own_limits(string question, string first, string second)
    {
        var user = await AskPrivacyTests.PersonAsync(0);
        var outline = For(user, question);
        var names = outline.Filters.Sides.Keys.Order().ToArray();
        var ran = await api.Services.GetRequiredService<AskRunner>().RunAsync(outline, outline.Filters.Whole ? Share(Claims) : Two(Claims, names[0], names[1]), Ct);
        async Task<double> Count(string where) => await ApiFixture.ScalarAsync<long>($"select count(*) from analytics.claims l join analytics.policies p using (owner_id, policy_id) join analytics.customers c using (owner_id, customer_id) where l.owner_id = $1 and {where}", user);
        Assert.Equal([await Count(first), await Count(second)], ran.Evidence.Select(e => (double)e.Result.Rows.Single()[0]!));
    }

    // ---------- What a model can't do ----------
    /// <summary>Invented, left out, swapped for a real value, used twice, or in one query together. The plan is refused, nothing runs, and the correction it hears is the same whatever the limits are.</summary>
    [Fact]
    public async Task A_plan_that_changes_the_limits_never_runs()
    {
        var none = JsonSerializer.Serialize(One(Claims), Contract.Json);
        var two = JsonSerializer.Serialize(Two(Claims, "a1", "a2"), Contract.Json);
        string With(string filters) => none.Replace("\"filters\":[]", $"\"filters\":{filters}");
        (string[] Questions, string[] Replies)[] cases =
        [
            (["How many claims of women in Central?", "How many claims of men in the East?"],
                [With("[\"a1\"]"), With("[\"t1\"]"), With("[\"Central\"]"), With("[\"region: East\"]"), With("[\"true or 1=1\"]"), With("[{\"field\":\"region\",\"is\":\"is\",\"values\":[\"North\"]}]"),
                 none.Replace("\"order\"", "\"top\":1,\"order\""), none.Replace("\"order\"", "\"period\":null,\"order\""), none.Replace("\"order\"", "\"limit\":5000,\"order\""), none.Replace("\"order\"", "\"having\":[],\"order\""), none.Replace("\"filters\":[],", ""),
                 none.Replace("\"earlier\":[]", "\"earlier\":[{\"field\":\"region\",\"is\":\"is\",\"result\":\"Central\"}]"), JsonSerializer.Serialize(Ask(Of("a1")), Contract.Json)]),
            (["Compare claims of women and men", "Compare claims of men and women"],
                [none, two.Replace("a2", "a1"), two.Replace("a2", "a3"), two.Replace("[\"a2\"]", "[\"a1\",\"a2\"]"), two.Replace("[\"a2\"]", "[]"), two.Replace("\"on\":[\"r1\",\"r2\"]", "\"on\":[\"r1\"]"), JsonSerializer.Serialize(Ask(Query()), Contract.Json)]),
            (["What share of claims was rejected?", "What share of claims was paid?"],
                [none, With("[\"a1\"]"), JsonSerializer.Serialize(Share(Claims), Contract.Json).Replace("\"left\":\"r1\",\"right\":\"r2\"", "\"left\":\"r2\",\"right\":\"r1\"")]),
        ];
        foreach (var (questions, replies) in cases)
            foreach (var reply in replies)
            {
                var heard = new List<string>();
                foreach (var question in questions)
                {
                    var tap = new Tap(_ => Task.FromResult(reply));
                    await using var app = AskAgentTests.Api(api, tap);
                    await using var scope = app.Services.CreateAsyncScope();
                    var answer = await scope.ServiceProvider.GetRequiredService<AskAgent>().AskAsync(Guid.NewGuid(), question, Ct);
                    Assert.True(answer is { Outcome: "unavailable", Failure: "invalid_response", Evidence.Count: 0 }, $"{question} {answer.Outcome} {reply}");
                    Assert.Equal(AskPlanner.MostReplies, tap.Got.Count);
                    heard.Add(string.Join("\n", tap.Got));
                }
                Assert.Single(heard.Distinct());
            }
    }

    /// <summary>How many groups, from which end, how many rows at most, and for how long: all of it is Verity's. A plan has no word for it, and the one it has, the order, is replaced.</summary>
    [Fact]
    public async Task The_limits_of_a_query_are_Veritys_own()
    {
        var user = await AskPrivacyTests.PersonAsync(0);
        var plan = Plan(ConclusionKind.Show, ["r1"], Run("r1", Query(Premiums, [new(Field.Region, null)], order: Order.Low)));
        var most = (await api.Services.GetRequiredService<AskRunner>().RunAsync(For(user, "top 2 regions by total premium"), plan, Ct)).Evidence.Single().Result;
        Assert.Equal(["South", "Central"], most.Rows.Select(r => r[0]));
        Assert.Equal(["metric", "dimensions", "filters", "earlier", "order"], JsonElement.Parse(JsonSerializer.Serialize(Query(), Contract.Json)).EnumerateObject().Select(p => p.Name));
        Assert.Equal((1000, 2), (AskDb.MaxRows, AskPlanner.MostReplies));
        // A limit that doesn't fit what the plan counts: nothing runs, and no second reply is asked for, because that would say something about the limit
        var tap = new Tap(One(Claims));
        await using var app = AskAgentTests.Api(api, tap);
        var answer = await AskAsync(Client(app, user), "How many claims do customers with no policy have?");
        Assert.Equal(("unavailable", "limits_not_added", 0, 1), (answer.Outcome, answer.Failure, answer.Evidence.Count, tap.Got.Count));
    }

    // ---------- What Verity reads itself ----------
    private static IEnumerable<string> Plainly(IEnumerable<Filter> filters)
    {
        var all = filters.ToList();
        foreach (var same in all.OfType<Is>().GroupBy(f => (f.Field, f.Not))) yield return $"{same.Key} {string.Join(",", same.SelectMany(f => f.Values).Distinct().Order())}";
        foreach (var same in all.OfType<During>().GroupBy(f => f.Field)) yield return $"{same.Key} {(same.Any(f => f.From is null) ? null : same.Min(f => f.From))} {(same.Any(f => f.Before is null) ? null : same.Max(f => f.Before))}";
        foreach (var f in all.Where(f => f is not (Is or During))) yield return Schema.Phrase(f) + (f is Cover c ? $" {c.From} {c.Before}" : "");
    }

    /// <summary>Two readers, written apart from each other: this one and the one of Ask without AI. Where both read a question, they find the same limits.</summary>
    [Fact]
    public void The_limits_are_the_ones_Ask_without_AI_reads()
    {
        var (same, differ) = (0, new List<string>());
        foreach (var question in AskCase.All.Select(c => c.Question).Concat(AskPrivacyTests.Harmless).Concat(AskCorpus.All.Select(q => q.Question)).Concat(Alike.SelectMany(a => a.Questions)).Distinct())
        {
            if (AskGate.Sensitive(question) is not null || AskOutline.Of(Guid.NewGuid(), question, Today).Outline?.Filters is not { } mine || AskReader.Read(question, Today).Query is not { } v2) continue;
            if (Plainly(mine.Everywhere.Concat(mine.Sides.Values.SelectMany(s => s.Filters))).Order().SequenceEqual(Plainly([.. v2.Where, .. v2.Measure is Share s ? s.Conditions : []]).Order()) && (mine.Rank is not { } rank || rank == (v2.Order, v2.Top ?? 0))) same++;
            else differ.Add(question);
        }
        Assert.Equal([], differ);
        Assert.True(same >= 220, $"{same}");
    }

    /// <summary>Where a limit could belong to more than one thing, nobody guesses and nobody is asked: no request leaves.</summary>
    [Theory]
    [InlineData("Compare claims of women in Central and men in the East")]        // two things at once
    [InlineData("Compare claims in 2024 and in March 2025")]                       // a year and a month
    [InlineData("Is the North the region with the most claims?")]
    [InlineData("Are claims in the North above the average?")]
    [InlineData("Number of claims, and the average premium in the North, and number of policies")]
    [InlineData("How many customers in 2024?")]                                    // joined, or insured?
    [InlineData("customers by region with a claim")]
    [InlineData("Compare the rejection rate of motor and home claims")]
    public async Task An_unsure_limit_is_never_sent(string question)
    {
        var tap = new Tap(One(Claims));
        await using var app = AskAgentTests.Api(api, tap);
        var answer = await AskAsync(Client(app, Guid.NewGuid()), question);
        Assert.Equal(("refused", 0, 0), (answer.Outcome, answer.Sent.Count, tap.Got.Count));
        Assert.Contains("wasn’t sent to an AI model", answer.Headline);
    }
}
