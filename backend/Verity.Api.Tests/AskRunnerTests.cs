using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;
using Verity.Api.Tests.Benchmark;
using static Verity.Api.Tests.AskAgentTests;

namespace Verity.Api.Tests;

/// <summary>What Verity says about results, with the results written down by hand. No model takes part, and no database except where it says so.</summary>
public sealed class AskRunnerTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly QueryArgs ByType = Query(by: [new(Field.Type, null)]), Premiums = Query(new(MetricKind.Total, Entity.Policies, Field.Premium, null), [new(Field.Region, null)]), Average = Query(new(MetricKind.Average, Entity.Claims, Field.Amount, null));

    private static AskRows One(double? value) => new([new("number", "number")], [[value]], false);
    private static AskRows Table(params (string Label, double? Value)[] rows) => new([new("region", "text"), new("number", "number")], [.. rows.Select(r => new object?[] { r.Label, r.Value })], false);
    /// <summary>Plays the results in the order of the queries. A query too many fails.</summary>
    private static Task<Ran> RunAsync(Step plan, params AskRows[] rows) => RunAsync("How many claims are above the average by region, and which is the same?", plan, rows); // it allows everything and has no limit
    private static async Task<Ran> RunAsync(string question, Step plan, params AskRows[] rows)
    {
        Assert.Empty(Check(question, plan).Problems);
        var left = new Queue<AskRows>(rows);
        return await AskRunner.RunAsync(Outline(question), plan, (_, _) => Task.FromResult(left.Dequeue()), Ct);
    }
    private static Checked<Step> Check(string question, Step plan) => Contract.Check(System.Text.Json.JsonSerializer.Serialize(plan, Contract.Json), Outline(question));
    private const string Years = "Did claims change from 2024 to 2025?";
    private static readonly AskRows Regions = Table(("North", 77), ("South", 30), ("East", 5), ("West", 77), ("Central", 5));

    [Fact]
    public async Task A_shared_first_place_is_said()
    {
        var top = await RunAsync(Plan(ConclusionKind.Top, ["r1"], Run("r1", ByRegion)), Regions);
        Assert.Equal(("No single group has the highest number of claims. North and West share it, with 77 each.", "North,West"), (top.Headline, string.Join(",", top.Names)));
        Assert.Equal("South has the lowest number of claims: 3.", (await RunAsync(Plan(ConclusionKind.Bottom, ["r1"], Run("r1", ByRegion)), Table(("North", 7), ("South", 3)))).Headline);
        var same = await RunAsync(Plan(ConclusionKind.SameTop, ["r1", "r2"], Run("r1", ByRegion), Run("r2", Premiums)), Regions, Table(("North", 100), ("South", 50)));
        Assert.Equal(Verdict.None, same.Verdict);
        Assert.StartsWith("There is no plain yes or no", same.Headline);
    }

    [Fact]
    public async Task Equal_numbers_are_neither_more_nor_a_change()
    {
        Assert.Equal((Verdict.No, "No. Number of claims with claim date in 2025 and number of claims with claim date in 2024 are the same: 7."), await RunAsync(Years, Plan(ConclusionKind.IsMore, ["r2", "r1"], Run("r1", Of("t1")), Run("r2", Of("t2"))), One(7), One(7)) is var a ? (a.Verdict, a.Headline) : default);
        Assert.Equal((Verdict.None, "Number of claims stayed the same: 7 (in 2024) and 7 (in 2025)."), await RunAsync(Years, Plan(ConclusionKind.Change, ["r1", "r2"], Run("r1", Of("t1")), Run("r2", Of("t2"))), One(7), One(7)) is var b ? (b.Verdict, b.Headline) : default);
        var less = await RunAsync(Years, Plan(ConclusionKind.IsMore, ["r1", "r2"], Run("r1", Of("t1")), Run("r2", Of("t2"))), One(3), One(7));
        Assert.Equal((Verdict.No, "No. Number of claims with claim date in 2024 is 3, less than number of claims with claim date in 2025, which is 7."), (less.Verdict, less.Headline));
    }

    /// <summary>A missing number is never told as zero. Only a complete count may do that, because a group it doesn't list has none.</summary>
    [Fact]
    public async Task What_is_missing_is_not_zero()
    {
        var none = await RunAsync(Plan(ConclusionKind.Show, ["r1"], Run("r1", Average)), One(null));
        Assert.DoesNotContain("0", none.Headline);
        var share = Plan(ConclusionKind.Show, ["r3"], Run("r1", Of("t1")), Run("r2", Of("t2")), Work("r3", CalculationKind.PercentOf, "r1", "r2"));
        Assert.Equal("r1 as a part of r2: no number, because a part is missing or zero.", (await RunAsync(Years, share, One(4), One(0))).Headline);
        var change = Plan(ConclusionKind.Change, ["r1", "r2", "r3"], Run("r1", Of("t1")), Run("r2", Of("t2")), Work("r3", CalculationKind.PercentChange, "r1", "r2"));
        Assert.Equal("Number of claims rose, from 0 (in 2024) to 4 (in 2025).", (await RunAsync(Years, change, One(0), One(4))).Headline);
        // Premiums that aren't there for the East: the comparison leaves the East out and says so
        var where = await RunAsync(Plan(ConclusionKind.Top, ["r1"], Run("r1", Premiums)), Table(("North", 5), ("East", null)));
        Assert.StartsWith("Your data doesn’t have every number", where.Headline);
        // A region that a complete count of claims doesn't list has none
        Assert.Equal("Central has the highest total premium, 9. Its number of claims is 0.", (await RunAsync(Plan(ConclusionKind.AtTop, ["r1", "r2"], Run("r1", Premiums), Run("r2", ByRegion)), Table(("North", 5), ("Central", 9)), Table(("North", 5)))).Headline);
    }

    [Fact]
    public async Task A_cut_table_has_no_highest_group() =>
        Assert.StartsWith("Your data doesn’t have every number", (await RunAsync(Plan(ConclusionKind.Top, ["r1"], Run("r1", ByRegion)), Regions with { Truncated = true })).Headline);

    /// <summary>"Which regions have claims above the average?" The average is worked out here, and the comparison too.</summary>
    [Fact]
    public async Task Groups_above_the_average_are_found_here()
    {
        var plan = Plan(ConclusionKind.WhereMore, ["r1", "r2"], Run("r1", ByRegion), Work("r2", CalculationKind.AverageOfGroups, "r1", null));
        var ran = await RunAsync(plan, Table(("North", 6), ("South", 1), ("East", 0), ("West", 0), ("Central", 0)));
        Assert.Equal(("North", "The number of claims is more than the average of the 5 groups, 1.4, for North (6)."), (ran.Names.Single(), ran.Headline.Replace("1.40", "1.4")));
        Assert.StartsWith("In no group", (await RunAsync(plan, Table(("North", 2), ("South", 2)))).Headline);
        // The same from the database, through Ask's own queries
        var real = await AskRunner.RunAsync(Outline("Which regions have claims above the average?"), plan, Tools.From((AskDb)api.Services.GetService(typeof(AskDb))!, await AskAccuracyTests.Loaded.Value), Ct);
        Assert.Equal(["North"], real.Names);
    }

    /// <summary>A limit can use an earlier result. Verity puts it in, and the person sees the number in the query.</summary>
    [Fact]
    public async Task A_later_query_can_use_an_earlier_result_without_the_model()
    {
        var read = Tools.From((AskDb)api.Services.GetService(typeof(AskDb))!, await AskAccuracyTests.Loaded.Value);
        var above = await AskRunner.RunAsync(Outline("How many claims are above the average?"), Plan(ConclusionKind.Show, ["r2"], Run("r1", Average), Run("r2", Query(earlier: [new(Field.Amount, EarlierKind.Over, "r1")]))), read, Ct);
        Assert.Equal(2, above.Shown.Single().Value); // 1000 and 400, of 1931 / 7
        var inTop = Plan(ConclusionKind.Show, ["r2"], Run("r1", ByRegion), Run("r2", Query(earlier: [new(Field.Region, EarlierKind.Is, "r1.top")])));
        var ran = await AskRunner.RunAsync(Outline("How many claims are in the same region?"), inTop, read, Ct);
        Assert.Equal((6d, true), (ran.Shown.Single().Value, ran.Evidence[1].Result.Question.Contains("North")));
        // Two share the first place, so there is no one group to go on with. It says so and stops
        var tie = await RunAsync(inTop, Regions);
        Assert.Equal((1, 0), (tie.Evidence.Count, tie.Shown.Length));
        Assert.StartsWith("An earlier step has no single number or group", tie.Headline);
    }

    [Theory]
    [InlineData(new[] { "r2" }, ConclusionKind.Top)]                 // one number has no highest group
    [InlineData(new[] { "r1", "r2" }, ConclusionKind.Change)]        // no periods
    [InlineData(new[] { "r3", "r2" }, ConclusionKind.IsMore)]        // money and a count
    [InlineData(new[] { "r1", "r1" }, ConclusionKind.SameTop)]
    [InlineData(new[] { "r1", "r4" }, ConclusionKind.SameTop)]       // regions and types
    [InlineData(new[] { "r9" }, ConclusionKind.Show)]
    [InlineData(new[] { "r1.Rosalind" }, ConclusionKind.Show)] [InlineData(new[] { "r1.North" }, ConclusionKind.Show)] // a value has no way in
    internal void A_conclusion_has_to_fit_before_anything_runs(string[] on, ConclusionKind kind) =>
        Assert.Contains("the conclusion doesn't fit its results", Check("claims by region", Plan(kind, on, Run("r1", ByRegion), Run("r2", Query()), Run("r3", Average), Run("r4", ByType))).Problems);

    [Fact]
    public void Money_and_counts_are_never_worked_out_together() =>
        Assert.Contains("a calculation needs numbers of the same kind", Check("claims by region", Plan(ConclusionKind.Show, ["r3"], Run("r1", Average), Run("r2", Query()), Work("r3", CalculationKind.Difference, "r1", "r2"))).Problems);
}
