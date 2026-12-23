using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

public class SqlCheckTests
{
    public static TheoryData<string> Allowed =>
    [
        "select count(*) as customers from ask.customers",
        "SELECT c.region, round(avg(cl.amount), 2) AS average_claim_amount FROM ask.claims cl JOIN ask.policies p ON p.policy_id = cl.policy_id JOIN ask.customers c ON c.customer_id = p.customer_id GROUP BY c.region ORDER BY 2 DESC;",
        "with totals as (select policy_id, sum(amount) as total from ask.claims group by policy_id), big as (select * from totals t where t.total > 1000) select count(*) as n from big",
        "select extract(year from claim_date)::int as year, count(*) filter (where status = 'paid') as paid from ask.claims group by 1 order by 1",
        "select to_char(date_trunc('month', claim_date), 'YYYY-MM') as month, sum(amount) as total from ask.claims where claim_date >= current_date - interval '12 months' group by 1 order by 1",
        "select region, count(*) as n, rank() over (partition by gender order by count(*) desc) as place from ask.customers group by region, gender",
        "select percentile_cont(0.5) within group (order by amount) as median_amount from ask.claims where claim_date between date '2025-01-01' and date '2025-12-31'",
        "select cast(premium as numeric(10,2)) as p, substring(policy_id from 2) as code, case when premium > 100 then 'high; -- not a comment' else 'low' end as band from ask.policies",
        "select q.region, q.n from (select region, count(*) as n from ask.customers group by region) q where q.n > (select avg(age) from ask.customers) and exists (select 1 from ask.policies)",
        "select count(distinct region) as r, count(case when status = 'paid' then 1 end) as paid, round(100.0 * count(*) filter (where status = 'paid') / nullif(count(*), 0), 2) as share from ask.customers",
        "select region as area from ask.customers union all select type from ask.policies",
        "select count(*) as n from ask.customers where region = 'O''Hara' or region like 'N%'",
    ];

    [Theory, MemberData(nameof(Allowed))]
    public void Ordinary_questions_pass(string sql) => Assert.StartsWith(sql[..6], SqlCheck.Validate(sql));

    [Theory]
    // writes, DDL and administration
    [InlineData("delete from ask.claims")]
    [InlineData("update ask.claims set amount = 0")]
    [InlineData("insert into ask.claims select * from ask.claims")]
    [InlineData("drop table ask.claims")]
    [InlineData("truncate ask.claims")]
    [InlineData("copy ask.claims to stdout")]
    [InlineData("do 'begin end'")]
    [InlineData("set role postgres")]
    [InlineData("explain select 1")]
    [InlineData("table ask.claims")]
    [InlineData("values (1)")]
    [InlineData("with gone as (delete from ask.claims returning *) select * from gone")]
    [InlineData("select * into copied from ask.claims")]
    [InlineData("select amount from ask.claims for update")]
    [InlineData("select amount from ask.claims for share")]
    // more than one statement, comments and other ways to hide text
    [InlineData("select 1; select 2")]
    [InlineData("select 1;;")]
    [InlineData("select 1 -- comment")]
    [InlineData("select 1 /* comment */")]
    [InlineData("select $$text$$")]
    [InlineData("select e'\\x41'")]
    [InlineData("select U&'\\0061'")]
    [InlineData("select \"pg_sleep\"(1)")]
    [InlineData("select 'open")]
    [InlineData("select 1) q; delete from ask.claims")]
    [InlineData("select (1")]
    [InlineData("select ｃount(*) from ask.claims")]
    // tables and schemas that aren't the three views
    [InlineData("select * from analytics.claims")]
    [InlineData("select * from app.batches")]
    [InlineData("select * from ask.load_log")]
    [InlineData("select * from claims")]
    [InlineData("select * from pg_class")]
    [InlineData("select * from pg_catalog.pg_class")]
    [InlineData("select * from information_schema.tables")]
    [InlineData("select amount from ask.claims, pg_class")]
    [InlineData("select amount from ask.claims join pg_roles on true")]
    [InlineData("select distinct from pg_class")]
    [InlineData("select extract(year from claim_date) from pg_class")]
    [InlineData("select (select count(*) from pg_class) as n")]
    [InlineData("with pg_class as (select 1 as x) select x from pg_class")]
    [InlineData("select rolname from ask.customers")]
    [InlineData("select owner_id from ask.customers")]
    // functions that aren't listed, including the tenant function
    [InlineData("select ask.set_tenant('00000000-0000-0000-0000-000000000001')")]
    [InlineData("select analytics.current_tenant()")]
    [InlineData("select set_config('transaction_read_only', 'off', true)")]
    [InlineData("select current_setting('app.user_id')")]
    [InlineData("select pg_sleep(10)")]
    [InlineData("select count(*) from generate_series(1, 1000000000)")]
    [InlineData("select query_to_xml('select 1', true, true, '')")]
    [InlineData("select c.pg_sleep from ask.customers c")]
    [InlineData("select repeat('a', 1000000000) as x")]
    [InlineData("select left(region, 1) from ask.customers")]
    // Postgres calls a function for "(value).name" and "row.name"; the second column makes the name look like the query's own
    [InlineData("select ('server_version').current_setting as a, 1 as current_setting from ask.customers")]
    [InlineData("select (region).md5 as a, 1 as md5 from ask.customers")]
    [InlineData("select c.region.md5 as a, 1 as md5 from ask.customers c")]
    [InlineData("select c.to_json, 1 as to_json from ask.customers c")]
    [InlineData("select 1 as system_user, system_user from ask.customers")]
    [InlineData("select region||region||region||region||region||region||region||region||region||region as x from ask.customers")]
    [InlineData("select concat(region,region,region,region,region,region,region,region,region,region) as x from ask.customers")]
    [InlineData("select current_user")]
    [InlineData("select 1 as user")]
    [InlineData("select 'pg_class'::regclass")]
    [InlineData("select cast('pg_class' as regclass)")]
    [InlineData("with recursive t as (select 1 as n union all select n + 1 from t) select n from t")]
    [InlineData("select amount from ask.claims tablesample system (1)")]
    // safe, but gives a wrong answer
    [InlineData("select count(status = 'rejected') as rejected from ask.claims")]
    [InlineData("select count(status in ('paid', 'approved')) as settled from ask.claims")]
    [InlineData("")]
    [InlineData("I'm sorry, I can't do that")]
    public void Everything_else_is_refused(string sql) => Assert.Throws<QueryRejected>(() => SqlCheck.Validate(sql));

    [Theory]
    [InlineData("claims", new[] { 0.0, 43328132456 }, "43,328,132,456")]
    [InlineData("average", new[] { 1200, 43328.325 }, "43,328.33")] // rounded as the browser rounds it
    [InlineData("average", new[] { 1200, 0.5 }, "1,200.00")] // as many decimals as the rest of its column
    [InlineData("rate", new[] { 0.0004, 0.00031 }, "0.00040")] // never "0.00"
    [InlineData("balance", new[] { -5.25, -7 }, "-5.25")]
    [InlineData("share_percent", new[] { 12, 12.5 }, "12.50%")]
    [InlineData("claim_year", new[] { 2023.0, 2025 }, "2025")] // the same cases as in ask-api.spec.ts
    [InlineData("average_join_year", new[] { 2022.0, 2023.5 }, "2023.50")]
    [InlineData("claims", new[] { 600000.0, 2023 }, "600,000")]
    [InlineData("claims", new[] { 1.0, 2023 }, "2,023")]
    [InlineData("claims_per_year", new[] { 1.0, 2023 }, "2,023")]
    [InlineData("claims_last_year", new[] { 1.0, 2023 }, "2,023")]
    [InlineData("amount_by_year", new[] { 1.0, 600000 }, "600,000")]
    public void The_highest_value_is_written_with_the_decimals_and_unit_of_its_column(string name, double[] values, string highest)
    {
        var result = Result(["region", name], ["text", "number"], [.. values.Select((v, i) => new object?[] { $"R{i}", v })]);
        var (headline, numbers) = AskService.Describe(result);
        Assert.Equal(highest, numbers[0].Text);
        Assert.Contains($", at {highest}, and lowest", headline);
        Assert.Equal(values.Max(), numbers[0].Value); // the number itself is never rounded
        Assert.Equal(highest.EndsWith('%') ? "%" : "", AskService.Written(result)[1].Unit);
    }

    [Fact]
    public void Very_long_queries_are_refused() => Assert.Throws<QueryRejected>(() => SqlCheck.Validate("select " + new string('1', SqlCheck.MaxLength)));

    private static AskRows Result(string[] names, string[] types, params object?[][] rows) => new(names.Zip(types, (n, t) => new AskColumn(n, t)).ToList(), rows, false);

    [Fact]
    public void Headline_and_chart_come_from_the_rows()
    {
        var groups = Result(["age_group", "average_claim_amount"], ["text", "number"], ["18-29", 1234.5], ["30-39", 99.0], ["40-49", null]);
        var (headline, numbers) = AskService.Describe(groups);
        Assert.Equal("Average claim amount is highest for 18-29, at 1,234.50, and lowest for 30-39, at 99.00.", headline);
        Assert.Equal([1234.5, 99.0], numbers.Select(n => n.Value));
        Assert.Equal("bar", AskService.ChartFor(groups));

        Assert.Equal("line", AskService.ChartFor(Result(["month", "claims"], ["text", "number"], ["2025-01", 1.0], ["2025-02", 2.0], ["2025-03", 2.0])));
        Assert.Null(AskService.ChartFor(Result(["region", "status", "claims"], ["text", "text", "number"], ["North", "paid", 1.0], ["North", "pending", 2.0]))); // a label twice
        Assert.Null(AskService.ChartFor(groups with { Truncated = true }));
        Assert.Null(AskService.ChartFor(Result(["region", "average"], ["text", "number"], ["North", 1.0], ["South", null], ["East", null]))); // one value: nothing to compare

        var one = Result(["customers"], ["number"], [4935.0]);
        Assert.Equal("Customers: 4,935", AskService.Describe(one).Headline);
        Assert.Null(AskService.ChartFor(one));
        Assert.Equal("Claim year: 2023", AskService.Describe(Result(["claim_year", "claims"], ["number", "number"], [2023.0, 2021.0])).Headline);
        Assert.Equal("Health: total premium 2,545.50", AskService.Describe(Result(["type", "total_premium"], ["text", "number"], ["health", 2545.5])).Headline);
        Assert.Equal("No loaded data matches that question.", AskService.Describe(Result(["average"], ["number"], new object?[] { null })).Headline);
        Assert.Equal("No loaded data matches that question.", AskService.Describe(Result(["average"], ["number"])).Headline);
        Assert.Equal("The first 2 rows", AskService.Describe(Result(["id", "amount"], ["text", "number"], ["a", 1.0], ["b", 2.0]) with { Truncated = true }).Headline);
    }

    [Fact]
    public void Text_with_a_number_the_model_cannot_know_is_dropped()
    {
        Assert.Equal("Claims from 2025, averaged.", AskService.Honest(" Claims from 2025, averaged. ", "Average claim in 2025?", "select 1"));
        Assert.Equal("", AskService.Honest("The average is 4,310.22.", "Average claim in 2025?", "select 1"));
    }
}
