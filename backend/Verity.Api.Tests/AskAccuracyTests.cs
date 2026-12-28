using System.Globalization;
using Npgsql;
using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>
/// Questions in, numbers out, on invented data small enough to work out by hand. Every expected value was calculated on paper from the
/// rows below, not copied from a result.
/// </summary>
public class AskAccuracyTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    // customer: age, gender, region, joined       policy: customer, type, premium, from, to       claim: policy, date, amount, status
    private const string Data =
        """
        set session_replication_role = replica;
        insert into analytics.customers select '{0}', v.*, gen_random_uuid(), 1 from (values
          ('C00001', 25, 'female', 'North',   date '2023-02-10'),
          ('C00002', 34, 'male',   'South',   date '2024-03-05'),
          ('C00003', 67, 'female', 'North',   date '2024-07-01'),
          ('C00004', 45, 'male',   'East',    date '2022-11-20'),   -- no policy
          ('C00005', 29, 'other',  'Central', date '2024-01-01')) v;
        insert into analytics.policies select '{0}', v.*, gen_random_uuid(), 1 from (values
          ('P000001', 'C00001', 'motor',  500,  date '2024-01-01', date '2024-12-31'),
          ('P000002', 'C00001', 'home',   300,  date '2023-06-01', date '2024-05-31'),
          ('P000003', 'C00002', 'motor',  700,  date '2024-04-01', date '2025-03-31'),
          ('P000004', 'C00003', 'health', 1000, date '2025-01-01', date '2025-12-31'),
          ('P000005', 'C00005', 'life',   200,  date '2022-01-01', date '2022-12-31')) v;   -- no claim
        insert into analytics.claims select '{0}', v.*, gen_random_uuid(), 1 from (values
          ('CL000001', 'P000001', date '2024-02-10', 100.50, 'paid'),
          ('CL000002', 'P000001', date '2024-12-31', 200,    'rejected'),
          ('CL000003', 'P000001', date '2025-01-01', 50,     'paid'),
          ('CL000004', 'P000003', date '2024-06-15', 1000,   'pending'),
          ('CL000005', 'P000004', date '2025-03-03', 400,    'paid'),
          ('CL000006', 'P000002', date '2023-12-31', 80,     'approved'),
          ('CL000007', 'P000002', date '2024-02-10', 100.50, 'paid')) v;   -- the same day and amount as K1, and still another claim
        """;

    internal static readonly Lazy<Task<Guid>> Loaded = new(async () =>
    {
        var user = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString("supabase_admin"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(Data.Replace("{0}", user.ToString()), connection);
        await command.ExecuteNonQueryAsync();
        return user;
    });

    [Theory]
    // Counts, with zero for a group that has none
    [InlineData("How many claims are there?", "7")]
    [InlineData("How many customers are there?", "5")]
    [InlineData("Claims by region", "Central 0, East 0, North 6, South 1, West 0")]
    [InlineData("Which region has the fewest claims?", "Central 0, East 0, West 0, South 1, North 6")]
    [InlineData("claims in the North and in the South", "7")]
    [InlineData("Compare claims in the North and the South", "North 6, South 1")]
    [InlineData("claims that are not paid", "3")]
    // Sums and averages. Each premium counts once, although P1 has three claims and P5 has none
    [InlineData("What is the total premium?", "2700")]
    [InlineData("Total premium by region", "Central 200, North 1800, South 700")]
    [InlineData("What is the total premium of policies with claims?", "2500")]
    [InlineData("What is the average premium of policies with claims?", "625")]
    [InlineData("Average premium for customers under 30", "333.33")]     // 500, 300, 200
    [InlineData("What is the average claim amount?", "275.86")]          // 1931 / 7
    [InlineData("What is the average claim amount by age group?", "18-29 106.2, 30-39 1000, 60-69 400")]
    [InlineData("Median claim amount", "100.5")]
    [InlineData("What is the largest claim?", "1000")]
    [InlineData("What is the smallest premium?", "200")]
    [InlineData("standard deviation of premiums", "320.94")]             // root of 412000 / 4
    [InlineData("What is the average age of customers with a motor policy?", "29.5")]
    [InlineData("Is the average claim higher for men or women?", "female 155.17, male 1000")]
    [InlineData("How much did we pay out in 2024?", "201")]
    // Limits: the edges are what they say
    [InlineData("How many claims are over 100.50?", "3")]
    [InlineData("How many claims are at least 100.50?", "5")]
    [InlineData("claims under 80", "1")]
    [InlineData("claims between 80 and 200", "4")]
    [InlineData("How many customers are over 29?", "3")]
    [InlineData("How many customers are 29 or younger?", "2")]
    // Time: the last and first day of a year belong to that year
    [InlineData("claims in 2024", "4")]
    [InlineData("claims before 2024", "1")]
    [InlineData("claims since 2025", "2")]
    [InlineData("claims after 2024", "2")]
    [InlineData("claims in Q1 2024", "2")]
    [InlineData("claims in December 2024", "1")]
    [InlineData("claims by month in 2024", "2024-02 2, 2024-06 1, 2024-12 1")]
    [InlineData("claims by quarter in 2024", "2024-Q1 2, 2024-Q2 1, 2024-Q4 1")]
    [InlineData("Compare claims in 2024 and 2025", "2024 4, 2025 2")]
    [InlineData("How many customers joined in 2024?", "3")]
    [InlineData("How many policies were active in 2024?", "3")]
    [InlineData("How many policies have expired?", "5")]
    [InlineData("Average premium with start date in 2024", "600")]
    // Who has what: customers and policies are counted, not the rows they have
    [InlineData("How many customers have no policy?", "1")]
    [InlineData("How many customers have no claims?", "2")]
    [InlineData("How many customers have a motor policy?", "2")]
    [InlineData("How many customers have more than 1 policy?", "1")]
    [InlineData("How many customers have at least 1 claim?", "3")]
    [InlineData("How many customers have exactly 1 claim?", "2")]
    [InlineData("How many customers have at most 1 claim?", "4")]
    [InlineData("How many customers have between 1 and 4 claims?", "2")]
    [InlineData("How many customers have a paid claim?", "2")]
    [InlineData("How many policies have more than one claim?", "2")]
    [InlineData("How many customers by policy type?", "health 1, home 1, life 1, motor 2")]
    [InlineData("Number of customers by claim status", "approved 1, paid 2, pending 1, rejected 1")]
    [InlineData("Average number of claims per customer", "1.4 7 5")]     // C4 and C5 count, with none
    [InlineData("Average number of claims per customer by region", "Central 0 0 1, East 0 0 1, North 3 6 2, South 1 1 1")]
    [InlineData("How many claims per policy do we see on average?", "1.4 7 5")]
    [InlineData("Average number of paid claims per policy", "0.8 4 5")]
    // Shares
    [InlineData("What share of claims was rejected?", "14.29 1 7")]
    [InlineData("What share of claims is rejected in each region?", "North 16.67 1 6, South 0 0 1")]
    [InlineData("What percentage of motor claims was rejected?", "25 1 4")]
    [InlineData("What share of customers has a motor policy?", "40 2 5")]
    [InlineData("What proportion of policies has never had a claim?", "20 1 5")]
    [InlineData("percentage of claims by status", "approved 14.29 1, paid 57.14 4, pending 14.29 1, rejected 14.29 1")]
    // Order and rank, with equal places kept
    [InlineData("top 1 regions by total premium", "North 1800")]
    [InlineData("Top 2 regions by number of policies", "North 3, Central 1, South 1")]
    [InlineData("Bottom 3 regions by number of policies", "East 0, West 0, Central 1, South 1")]
    [InlineData("Which 2 policy types have the lowest average premium?", "life 200, home 300")]
    [InlineData("claims by region and status in the North", "North approved 1, North paid 4, North rejected 1")]
    // More than one thing at once
    [InlineData("Total claim amount by region and policy type", "North health 400, North home 180.5, North motor 350.5, South motor 1000")]
    [InlineData("Claims by region and year", "North 2023 1, North 2024 3, North 2025 2, South 2024 1")]
    [InlineData("Average premium by gender", "female 600, male 700, other 200")]
    [InlineData("Median claim amount in 2025", "225")]                 // between 50 and 400
    [InlineData("standard deviation of premium by region", "Central -, North 360.56, South -")] // root of 260000 / 2; one policy has none
    [InlineData("Total premium of customers over 30", "1700")]
    [InlineData("Average premium of policies active in 2024", "500")]
    [InlineData("How many policies have a premium between 300 and 700?", "3")]
    [InlineData("claims not paid or approved", "2")]
    [InlineData("claims from 2023 to 2024", "5")]
    [InlineData("Did we pay more in 2024 or 2025?", "2024 201, 2025 450")]
    [InlineData("How many customers have both a motor and a home policy?", "1")]
    [InlineData("customers with a policy but no claims", "1")]
    [InlineData("policies with no more than 1 claim", "3")]
    [InlineData("share of all policies by type", "health 20 1, home 20 1, life 20 1, motor 40 2")]
    [InlineData("Region with the lowest average age", "Central 29, South 34, East 45, North 46")]
    // The premium is the agreed price for one year: 500, 300, 700, 1000 and 200, whatever claims there are
    [InlineData("What is the total annual premium?", "2700")]
    [InlineData("What is the average annual premium?", "540")]
    [InlineData("What is the average premium by region?", "Central 200, North 600, South 700")]          // North: (500 + 300 + 1000) / 3
    [InlineData("Which policy type has the highest total annual premium?", "motor 1200, health 1000, home 300, life 200")]
    [InlineData("What is the average annual premium for motor and home policies combined?", "500")]      // (500 + 700 + 300) / 3
    [InlineData("Compare the average annual premium between motor and home policies", "home 300, motor 600")]
    [InlineData("What is the total annual premium for health policies?", "1000")]
    [InlineData("How does the average annual premium vary by customer age group?", "18-29 333.33, 30-39 700, 60-69 1000")]
    [InlineData("How much premium is associated with each region?", "Central 200, North 1800, South 700")]
    [InlineData("What is the average premium of policies that had a claim?", "625")]                     // P1 once, although it has three
    [InlineData("What is the lowest annual premium?", "200")]
    [InlineData("How many policies have an annual premium above 500?", "2")]
    // "among" and its relatives, and comparisons
    [InlineData("How many claims are there among the regions?", "Central 0, East 0, North 6, South 1, West 0")]
    [InlineData("Which region has the highest claim count among motor policies?", "North 3, South 1, Central 0, East 0, West 0")]
    [InlineData("Among customers over 30, how many have a claim?", "2")]
    [InlineData("How many claims came from both the North and the South?", "7")]
    [InlineData("Which region has more claims, North or South?", "North 6, South 1")]
    [InlineData("Claims in the North but not motor", "3")]
    [InlineData("How many customers have only one policy?", "3")]
    [InlineData("How many customers are in their twenties?", "2")]
    [InlineData("Claims in the first half of 2024", "3")]
    // Nothing there: a count is zero, an average has no value
    [InlineData("claims in 2010", "0")]
    [InlineData("Average claim amount in 2010", "-")]
    [InlineData("What share of claims in the West was rejected?", "- 0 0")]
    public async Task The_answer_is_the_one_worked_out_by_hand(string question, string expected)
    {
        var answer = await Ask().AskAsync(await Loaded.Value, question, TestContext.Current.CancellationToken);
        Assert.True(answer.Answered, answer.Headline);
        Assert.Equal(expected, string.Join(", ", answer.Rows.Select(r => string.Join(" ", r.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture) is { Length: > 0 } text ? text : "-")))));
        if (expected == "-") Assert.Equal("No loaded data matches that question.", answer.Headline);
    }

    /// <summary>"What will our claims be in 2027?" was once answered with 0. The clock is fixed, so the year stays in the future.</summary>
    [Theory]
    [InlineData("What will our claims be in 2027?", false)]
    [InlineData("How many claims in 2027?", true)]
    public async Task No_query_runs_for_what_has_not_happened_yet(string question, bool unclear)
    {
        var steps = new List<string>();
        var answer = await Ask(new Fixed()).AskAsync(await Loaded.Value, question, TestContext.Current.CancellationToken, step => steps.Add(step.Stage));
        Assert.Equal((false, unclear, 0, 0, null), (answer.Answered, answer.Unclear, answer.Rows.Count, answer.KeyNumbers.Count, answer.Sql));
        Assert.DoesNotMatch(@"\b0\b", answer.Headline);
        Assert.Equal(["read"], steps.Distinct()); // it never got as far as a query
        Assert.NotEmpty(answer.FollowUps);
    }

    /// <summary>A later date that is already in the data is counted: the first and last day of 2027, and not the day after.</summary>
    [Fact]
    public async Task Claims_already_recorded_in_a_later_year_are_counted_by_their_claim_date()
    {
        var user = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString("supabase_admin"));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var later = Data.Replace("{0}", user.ToString()).Replace("'P000003', date '2024-06-15'", "'P000003', date '2027-01-01'").Replace("'P000004', date '2025-03-03'", "'P000004', date '2027-12-31'").Replace("'P000002', date '2023-12-31'", "'P000002', date '2028-01-01'");
        await using var command = new NpgsqlCommand(later, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var answer = await Ask(new Fixed()).AskAsync(user, "How many claims are already recorded in 2027?", TestContext.Current.CancellationToken);
        Assert.True(answer.Answered, answer.Headline);
        Assert.Equal(2.0, answer.Rows.Single().Single());
        Assert.Contains("claim_date", answer.Sql);
        Assert.Equal("Number of claims with claim date in 2027", answer.Detail!.Read);
    }

    private sealed class Fixed : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    }

    /// <summary>A year is a label. It once was a number, so the headline named the year instead of what was counted.</summary>
    [Theory]
    [InlineData("Claims by year in 2024", "2024: number of claims 4", null)]
    [InlineData("Claims by region and year in 2024", "Number of claims is highest for North, at 3, and lowest for South, at 1.", "bar")]
    [InlineData("Claims by region and status in the South", "South, pending: number of claims 1", null)]
    [InlineData("Approved or pending claims by region and year", "2 rows", null)] // North in 2023 and South in 2024 can't be compared
    public async Task The_headline_is_about_what_was_counted(string question, string headline, string? chart)
    {
        var answer = await Ask().AskAsync(await Loaded.Value, question, TestContext.Current.CancellationToken);
        Assert.Equal((headline, chart), (answer.Headline, answer.Chart));
    }

    /// <summary>
    /// What went wrong before: with claims joined to policies, a premium is added once per claim, and policies without a claim vanish.
    /// On this data the wrong join gives 3800 instead of 2700, and the query can't be built that way.
    /// </summary>
    [Fact]
    public async Task A_total_premium_is_not_changed_by_claims()
    {
        var db = (AskDb)api.Services.GetService(typeof(AskDb))!;
        var user = await Loaded.Value;
        async Task<object?> Run(string sql, IReadOnlyList<object>? values = null) => (await db.RunAsync(user, sql, TestContext.Current.CancellationToken, null, values)).Rows[0][0];
        Assert.Equal(3800.0, await Run("select sum(p.premium) as n from ask.policies p join ask.claims c on c.policy_id = p.policy_id"));
        var (sql, values) = AskSql.Build(new(new Calculation(Aggregate.Total, Field.Premium), [], []));
        Assert.Equal(2700.0, await Run(sql, values));
        Assert.Throws<InvalidQuery>(() => AskSql.Build(new(new Calculation(Aggregate.Total, Field.Premium), [new(Field.Status)], [])));

        // No query for an amount ever joins downwards, whatever it is grouped or limited by.
        foreach (var field in new[] { Field.Premium, Field.Age })
            foreach (var by in Enum.GetValues<Field>())
                if (AskReader.Valid(new(new Calculation(Aggregate.Total, field), [new(by, Schema.Of(by).Kind == FieldKind.Date ? Grain.Year : null)], [new Has(Entity.Claims, 1, null, [])])) is { } query)
                    Assert.DoesNotMatch("join ask.claims|join ask.policies p on p.customer_id", AskSql.Build(query).Sql);
    }

    [Fact]
    public async Task Another_user_sees_none_of_it()
    {
        await Loaded.Value;
        var answer = await Ask().AskAsync(Guid.NewGuid(), "What is the total premium?", TestContext.Current.CancellationToken);
        Assert.Equal("No loaded data matches that question.", answer.Headline);
    }

    private AskService Ask(TimeProvider? clock = null) => new((AskDb)api.Services.GetService(typeof(AskDb))!, clock ?? TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<AskService>.Instance);
}
