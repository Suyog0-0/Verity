using Verity.Api.Application;

namespace Verity.Api.Tests;

/// <summary>How questions are read. The expected sentence names every part of the query, so nothing can be dropped unnoticed.</summary>
public class AskReaderTests
{
    private static readonly DateOnly Today = new(2026, 12, 24);
    private static Reading Read(string question) => AskReader.Read(question, Today);

    [Theory]
    // Counting, in different words
    [InlineData("How many claims are there?", "Number of claims")]
    [InlineData("Claims by region?", "Number of claims by region")]
    [InlineData("Give me the claim count for each status", "Number of claims by claim status")]
    [InlineData("How many clients live in the North?", "Number of customers with region North")]
    [InlineData("How many women do we have?", "Number of customers with gender female")]
    [InlineData("How many are paid?", "Number of claims with claim status paid")]
    [InlineData("How many motor claims were denied?", "Number of claims with policy type motor and claim status rejected")]
    [InlineData("How many claims are awaiting a decision?", "Number of claims with claim status pending")]
    [InlineData("claims that are not paid", "Number of claims with claim status other than paid")]
    // Averages, totals and the rest
    [InlineData("What is the average claim amount by age group?", "Average claim amount by age group")]
    [InlineData("Whats the avg premium for car insurance", "Average premium with policy type motor")]
    [InlineData("What do home policies cost on average?", "Average premium with policy type home")]
    [InlineData("Show me the total premium per region", "Total premium by region")]
    [InlineData("What is the total value of pending claims?", "Total claim amount with claim status pending")]
    [InlineData("How much did we pay out in 2024 in total?", "Total claim amount with claim status paid and claim date in 2024")]
    [InlineData("What's the median claim amount for health policies?", "Median claim amount with policy type health")]
    [InlineData("What is the largest claim?", "Largest claim amount")]
    [InlineData("cheapest motor policy", "Smallest premium with policy type motor")]
    [InlineData("What is the average age of customers with a life policy?", "Average customer age of customers with at least 1 life policy")]
    // Limits
    [InlineData("How many claims are over 10,000?", "Number of claims with claim amount over 10,000")]
    [InlineData("How many policies cost more than 1500?", "Number of policies with premium over 1,500")]
    [InlineData("How many customers are older than 60?", "Number of customers with customer age over 60")]
    [InlineData("Average claim for 18-29 year olds", "Average claim amount with customer age between 18 and 29")]
    [InlineData("How many customers have more than 2 policies?", "Number of customers with at least 3 policies")]
    [InlineData("How many customers joined but never bought a policy?", "Number of customers with no policies")]
    [InlineData("customers with 2 or more claims and no motor policy", "Number of customers with at least 2 claims and no motor policies")]
    // Time
    [InlineData("claims in 2025-03", "Number of claims with claim date in March 2025")]
    [InlineData("Total payouts in Q3 2025", "Total claim amount with claim status paid and claim date in Q3 2025")]
    [InlineData("How many claims were rejected last year?", "Number of claims with claim status rejected and claim date in 2025")]
    [InlineData("claims after March 2024", "Number of claims with claim date since April 2024")]
    [InlineData("claims from 2023 onwards", "Number of claims with claim date since 2023")]
    [InlineData("How many customers joined each year?", "Number of customers by join year")]
    [InlineData("How many policies expired before 2024?", "Number of policies with end date before 2024")]
    [InlineData("How many active policies do we have?", "Number of policies with cover active today")]
    [InlineData("How many policies were active in 2024?", "Number of policies with cover active in 2024")]
    // Groups, order, comparison
    [InlineData("Which region has the fewest claims?", "Number of claims by region, lowest first")]
    [InlineData("Top three regions by number of policies", "Number of policies by region, top 3")]
    [InlineData("Which 2 policy types have the lowest average premium?", "Average premium by policy type, bottom 2")]
    [InlineData("Are home claims more expensive than motor claims?", "Average claim amount with policy type home or motor by policy type")]
    [InlineData("How many new customers did we get in 2025 compared to 2024?", "Number of customers with join date from 2024 to 2025 by join year")]
    [InlineData("claims in the North and in the South", "Number of claims with region North or South")]
    // Shares
    [InlineData("What share of claims is rejected in each region?", "Share of claims that have claim status rejected by region")]
    [InlineData("What percentage of motor claims was rejected?", "Share of claims with policy type motor that have claim status rejected")]
    [InlineData("What percentage of policies that started in 2024 have a claim?", "Share of policies with start date in 2024 that have at least 1 claim")]
    [InlineData("percentage of claims by status", "Share of all claims by claim status")]
    [InlineData("Average number of claims per customer", "Average number of claims per customer")]
    public void Different_wordings_are_read_as_the_query_they_mean(string question, string expected)
    {
        var reading = Read(question);
        Assert.Equal(expected, reading.Query is { } query ? Schema.Write(query) : reading.Message);
    }

    [Theory]
    [InlineData("Average premium in 2024", "Average premium with start date in 2024", "Average premium with end date in 2024", "Average premium with cover active in 2024")]
    [InlineData("What are the top 5 regions by claim amount?", "Average claim amount by region, top 5", "Total claim amount by region, top 5")]
    [InlineData("Which region has the highest claims?", "Number of claims by region, highest first", "Total claim amount by region, highest first", "Average claim amount by region, highest first")]
    [InlineData("What percentage of customers are women over 60?", "Share of customers with customer age over 60 that have gender female", "Share of customers with gender female that have customer age over 60", "Share of customers that have gender female and customer age over 60")]
    [InlineData("Which policy type gets rejected the most?", "Number of claims with claim status rejected by policy type, highest first", "Share of claims that have claim status rejected by policy type, highest first")]
    [InlineData("How has the number of claims changed over time?", "Number of claims by claim year", "Number of claims by claim quarter", "Number of claims by claim month")]
    [InlineData("What are the average and median claim amounts?", "Average claim amount", "Median claim amount")]
    [InlineData("How many new customers by year and total claims", null)] // two questions in one
    public void Several_meanings_become_choices_and_no_query(string question, params string?[]? choices)
    {
        var reading = Read(question);
        Assert.Null(reading.Query);
        if (choices is null or [null]) return;
        Assert.True(reading.Unclear);
        Assert.Equal(choices, reading.Choices.Select(Schema.Write));
    }

    [Theory]
    [InlineData("Which agent sold most?", "no agents")]
    [InlineData("How much premium did we collect in 2024?", "agreed price")]
    [InlineData("Loss ratio by policy type", "agreed price")]
    [InlineData("What did Rose claim?", "word 3")]
    [InlineData("what did rose claim?", "word 3")]
    [InlineData("How many claims rose in 2025?", "word 4")]
    [InlineData("premium by claim status", "more than once")]
    [InlineData("Average age by policy type", "more than once")]
    [InlineData("Which customers have more than 3 claims?", "groups")]
    [InlineData("Which regions have a total premium over 10000?", "which number")]
    [InlineData("How many customers with a policy over 1000?", "which number")]
    [InlineData("How many customers are in regions with more than 5 policies?", "word 6")]
    [InlineData("Claims between 2000 and 2020", "year or an amount")]
    [InlineData("claims by 2024", "which time")]
    [InlineData("customers with claims in 2024", "that time")]
    [InlineData("customers with a policy with no claims", "whose claims")]
    [InlineData("How many active claims are there?", "Only a policy")]
    [InlineData("How many claims started in 2024?", "Customers join")]
    [InlineData("How many new customers?", "Say when")]
    [InlineData("Is motor insurance more expensive in the North?", "what to compare")]
    [InlineData("claims in the North and policies in the South", "belong together")]
    [InlineData("total premium and number of claims by region", "one number at a time")]
    [InlineData("policies, customers by region", "one number at a time")]
    [InlineData("claims in 2023 and 2025", "follow each other")]
    [InlineData("customers between 30 and 20", "Check the numbers")]
    [InlineData("Claims by region or by age group", "word 4")]
    [InlineData("policies that have not expired", "word 4")]
    [InlineData("claims over 99999999999999999999999999999999999", "too large")]
    [InlineData("not", "word 1")]
    [InlineData("'; drop table claims; --", "one number at a time")]
    [InlineData("claims where region = 'North' or 1=1", "word 2")]
    [InlineData("Number of claims by region; select 1", "one number at a time")]
    [InlineData("claims by region union select * from customers", "word 4")]
    public void What_cannot_be_read_safely_is_refused_with_a_reason(string question, string why)
    {
        var reading = Read(question);
        Assert.Null(reading.Query);
        Assert.Contains(why, reading.Message);
    }

    [Fact]
    public void A_word_that_could_be_a_name_is_not_repeated() => Assert.All(["What did Miller claim?", "what did rose claim?"], q => Assert.DoesNotMatch("(?i)miller|rose", Read(q).Message));

    /// <summary>The 150 everyday questions of the gate: at least 90 were asked for; the rest get choices or a reason.</summary>
    [Fact]
    public void Two_thirds_of_the_everyday_questions_are_answered_and_every_sentence_reads_back_as_itself()
    {
        var readings = AskGateTests.Ordinary.Select(q => Read(q.Data)).ToList();
        Assert.InRange(readings.Count(r => r.Query is not null), 100, 150);
        Assert.All(readings, r => Assert.True(r.Query is not null || r.Message.Length > 20));
        foreach (var query in readings.SelectMany(r => r.Choices.Append(r.Query)).OfType<AskQuery>())
        {
            var sentence = Schema.Write(query);
            var again = Read(sentence).Query;
            Assert.Equal(sentence, again is null ? Read(sentence).Message : Schema.Write(again));
            Assert.Equal(Text(AskSql.Build(query)), Text(AskSql.Build(again!)));
        }
        static string Text((string Sql, IReadOnlyList<object> Values) built) => $"{built.Sql} {string.Join("|", built.Values)}";
    }

    [Fact]
    public void Values_are_parameters_and_every_query_passes_the_old_checker_too()
    {
        foreach (var query in AskGateTests.Ordinary.Select(q => Read(q.Data)).SelectMany(r => r.Choices.Append(r.Query)).OfType<AskQuery>())
        {
            var (sql, values) = AskSql.Build(query);
            Assert.Equal(sql, SqlCheck.Validate(sql));
            Assert.All(values.OfType<string>(), value => Assert.DoesNotContain($"'{value}'", sql));
            Assert.Equal(values.Count, Enumerable.Range(1, 40).Count(n => System.Text.RegularExpressions.Regex.IsMatch(sql, $@"\${n}(?!\d)")));
        }
        Assert.DoesNotContain("777", AskSql.Build(Read("claims over 777").Query!).Sql);
    }

    private static readonly AskQuery[] Malformed =
    [
        new(new Count((Entity)9), [], []),
        new(new Count(Entity.Claims), [new((Field)99)], []),
        new(new Calculation((Aggregate)9, Field.Amount), [], []),
        new(new Calculation(Aggregate.Total, Field.Region), [], []),
        new(new Calculation(Aggregate.Total, Field.Premium), [new(Field.Status)], []),                                // would repeat a premium for every claim
        new(new Calculation(Aggregate.Total, Field.Premium), [], [new Is(Field.Status, ["paid"])]),
        new(new Count(Entity.Claims), [], [new Is(Field.Region, ["North'; drop table claims; --"])]),
        new(new Count(Entity.Claims), [], [new Is(Field.Region, [])]),
        new(new Count(Entity.Claims), [], [new Is(Field.Amount, ["paid"])]),
        new(new Count(Entity.Claims), [], [new Number(Field.Region, Compare.Over, 1)]),
        new(new Count(Entity.Claims), [], [new Number(Field.Amount, Compare.Over, -1)]),
        new(new Count(Entity.Claims), [], [new Number(Field.Amount, Compare.Between, 5)]),
        new(new Count(Entity.Claims), [], [new Number(Field.Amount, (Compare)9, 5)]),
        new(new Count(Entity.Claims), [], [new During(Field.ClaimDate, null, null)]),
        new(new Count(Entity.Claims), [], [new During(Field.Amount, new(2024, 1, 1), null)]),
        new(new Count(Entity.Claims), [], [new Has(Entity.Policies, 1, null, [])]),
        new(new Count(Entity.Customers), [], [new Has(Entity.Policies, 1, null, [new(Field.Status, ["paid"])])]),
        new(new Count(Entity.Customers), [], [new Has(Entity.Policies, 0, null, [])]),
        new(new Count(Entity.Claims), [new(Field.ClaimDate)], []),
        new(new Count(Entity.Claims), [new(Field.Region, Grain.Year)], []),
        new(new Count(Entity.Claims), [new(Field.Region), new(Field.Region)], []),
        new(new Count(Entity.Claims), [new(Field.Region), new(Field.Type), new(Field.Status)], []),
        new(new Count(Entity.Claims), [new(Field.Region)], [], Order.High, 0),
        new(new Count(Entity.Claims), [new(Field.Region)], [], Order.High, 101),
        new(new Count(Entity.Claims), [], [], Order.High, 5),
        new(new Per(Entity.Customers, Entity.Claims), [], []),
        new(new Share(Entity.Claims, []), [], []),
        new(new Split(Entity.Claims), [], []),
    ];

    [Fact]
    public void A_query_that_breaks_a_rule_never_becomes_sql() => Assert.All(Malformed, query => Assert.Throws<InvalidQuery>(() => AskSql.Build(query)));

    // ---------- What an independent review found on 24 December 2026: each of these once got a confident wrong answer ----------
    [Theory]
    [InlineData("How many claims ?", "Number of claims")]
    [InlineData("Which region has the least expensive claims?", "Average claim amount by region, lowest first")]
    [InlineData("Which policy type is the least costly?", "Average premium by policy type, lowest first")]
    [InlineData("How many claims from 2024 to now?", "Number of claims with claim date since 2024")]
    [InlineData("From 2023 to now, claims by region", "Number of claims with claim date since 2023 by region")]
    [InlineData("What percentage of all policies are motor by region?", "Share of policies that have policy type motor by region")]
    [InlineData("Average yearly premium of policies that started in 2024", "Average premium with start date in 2024")]
    [InlineData("How many claims were paid in 2024?", "Number of claims with claim status paid and claim date in 2024")]
    [InlineData("How many active policies in 2024?", "Number of policies with cover active in 2024")]
    [InlineData("How many customers older than 60 years?", "Number of customers with customer age over 60")]
    [InlineData("Which region had the most claims in the last quarter of 2024?", "Number of claims with claim date in Q4 2024 by region, highest first")]
    [InlineData("How many customers have made a claim?", "Number of customers with at least 1 claim")]
    [InlineData("How many women have made a claim?", "Number of customers with at least 1 claim and gender female")]
    [InlineData("How many customers over 60 have made a claim?", "Number of customers with at least 1 claim and customer age over 60")]
    [InlineData("What is the average age of customers who made a claim?", "Average customer age of customers with at least 1 claim")]
    [InlineData("Which policy type is less expensive, motor or home?", "Average premium with policy type motor or home by policy type, lowest first")]
    [InlineData("How many claims per policy type?", "Number of claims by policy type")]
    [InlineData("Number of claims for each policy type", "Number of claims by policy type")]
    [InlineData("How many customers have health insurance?", "Number of customers with at least 1 health policy")]
    [InlineData("What percentage of customers have health insurance?", "Share of customers that have at least 1 health policy")]
    [InlineData("How many claims in 2023, 2024 and 2025?", "Number of claims with claim date from 2023 to 2025")]
    [InlineData("Compare claims in 2023, 2024 and 2025", "Number of claims with claim date from 2023 to 2025 by claim year")]
    [InlineData("I want to see claims by region", "Number of claims by region")]
    [InlineData("How many claims came from the north and the south?", "Number of claims with region North or South")]
    [InlineData("Compare motor claims and home claims", "Number of claims with policy type motor or home by policy type")]
    [InlineData("How many customers have had a claim rejected?", "Number of customers with at least 1 rejected claim")]
    [InlineData("How many policies had claims rejected?", "Number of policies with at least 1 rejected claim")]
    [InlineData("How many customers have a motor policy and a home policy?", "Number of customers with at least 1 motor policy and at least 1 home policy")]
    [InlineData("Total claim amount in 2024 and 2025", "Total claim amount with claim date from 2024 to 2025")]
    // Refused before, although they can only mean one thing
    [InlineData("How many customers have both a motor and a home policy?", "Number of customers with at least 1 motor policy and at least 1 home policy")]
    [InlineData("customers with a motor and a home policy and no claims", "Number of customers with at least 1 motor policy, at least 1 home policy and no claims")]
    [InlineData("customers with a policy but no claims", "Number of customers with at least 1 policy and no claims")]
    [InlineData("policies with no more than 2 claims", "Number of policies with at most 2 claims")]
    [InlineData("customers with 1 to 3 claims", "Number of customers with between 1 and 3 claims")]
    [InlineData("Region with the lowest average age", "Average customer age by region, lowest first")]
    [InlineData("The 3 regions with the most claims", "Number of claims by region, top 3")]
    [InlineData("Policy types by average premium, lowest first", "Average premium by policy type, lowest first")]
    [InlineData("last year's claims", "Number of claims with claim date in 2025")]
    [InlineData("Did we pay more in 2024 or 2025?", "Total claim amount with claim status paid and claim date from 2024 to 2025 by claim year")]
    public void Questions_that_were_misread_are_read_as_meant(string question, string expected) => Assert.Equal(expected, Read(question).Query is { } query ? Schema.Write(query) : null);

    [Theory]
    [InlineData("Top 3 regions with the lowest premium", "Average premium by region, bottom 3 | Total premium by region, bottom 3 | Smallest premium by region, bottom 3")]
    [InlineData("Claims by region ordered from lowest", "Number of claims by region, lowest first | Total claim amount by region, lowest first | Average claim amount by region, lowest first")]
    [InlineData("What are the total and average premium by region?", "Average premium by region | Total premium by region")]
    [InlineData("Average and total claim amount by policy type", "Average claim amount by policy type | Total claim amount by policy type")]
    [InlineData("What is the average premium and the total?", "Average premium | Total premium")]
    [InlineData("Highest total premium by policy type", "Total premium by policy type | Largest premium by policy type")]
    [InlineData("How much do we get from motor policies?", "Total premium with policy type motor | Average premium with policy type motor")]
    [InlineData("How much is a motor policy?", "Total premium with policy type motor | Average premium with policy type motor")]
    [InlineData("How much was rejected in 2024?", "Total claim amount with claim status rejected and claim date in 2024 | Average claim amount with claim status rejected and claim date in 2024")]
    [InlineData("How much is pending?", "Total claim amount with claim status pending | Average claim amount with claim status pending")]
    [InlineData("How much did claims come to in 2024?", "Total claim amount with claim date in 2024 | Average claim amount with claim date in 2024")]
    [InlineData("How much did we receive in claims?", "Total claim amount | Average claim amount")]
    [InlineData("How much are claims in the north?", "Total claim amount with region North | Average claim amount with region North")]
    [InlineData("How much was paid and rejected?", "Total claim amount with claim status paid or rejected | Average claim amount with claim status paid or rejected")]
    [InlineData("What is the total amount of claims?", "Total claim amount | Number of claims")]
    [InlineData("Percentage of customers with a claim by region", "Share of all customers with at least 1 claim by region | Share of customers that have at least 1 claim by region")]
    [InlineData("Percentage of claims rejected by region", "Share of all claims with claim status rejected by region | Share of claims that have claim status rejected by region")]
    [InlineData("Percentage of women by region", "Share of all customers with gender female by region | Share of customers that have gender female by region")]
    [InlineData("Percentage of claims over 5000 by region", "Share of all claims with claim amount over 5,000 by region | Share of claims that have claim amount over 5,000 by region")]
    [InlineData("Share of rejected claims that are motor", "Share of claims with policy type motor that have claim status rejected | Share of claims that have claim status rejected and policy type motor | Share of claims with claim status rejected that have policy type motor")]
    [InlineData("Average claims per month", "Average claim amount by claim month | Number of claims by claim month")]
    [InlineData("Average monthly claims in 2024", "Average claim amount with claim date in 2024 by claim month | Number of claims with claim date in 2024 by claim month")]
    [InlineData("Which region has the most expensive claim?", "Average claim amount by region, highest first | Largest claim amount by region, highest first")]
    [InlineData("What is the total amount by region?", "Total claim amount by region | Total premium by region")]
    [InlineData("What is the total amount for motor?", "Total claim amount with policy type motor | Total premium with policy type motor")]
    [InlineData("What are average premiums for men and women?", "Average premium with gender male or female by gender | Average premium with gender male or female")]
    [InlineData("Rejection rate for motor and home", "Share of claims with policy type motor or home that have claim status rejected by policy type | Share of claims with policy type motor or home that have claim status rejected")]
    [InlineData("Bottom 3 regions with the lowest premium", "Average premium by region, bottom 3 | Total premium by region, bottom 3 | Smallest premium by region, bottom 3")]
    [InlineData("Average claims for motor and home policies", "Average claim amount with policy type motor or home | Number of claims with policy type motor or home | Average number of claims per customer with policy type motor or home")]
    [InlineData("What percentage of policies are motor and home?", "Share of all policies by policy type | Share of policies that have policy type motor or home")]
    [InlineData("What percentage of claims are paid, approved, pending and rejected?", "Share of all claims by claim status | Share of claims that have claim status paid or approved or pending or rejected")]
    [InlineData("Average claim amount in 2024 and 2025", "Average claim amount with claim date from 2024 to 2025 by claim year | Average claim amount with claim date from 2024 to 2025")]
    [InlineData("Rejection rate this year and last year", "Share of claims with claim date from 2025 to 2026 that have claim status rejected by claim year | Share of claims with claim date from 2025 to 2026 that have claim status rejected")]
    [InlineData("What is the average premium of claims?", "Average premium of policies with at least 1 claim | Number of policies | Number of claims | Average number of claims per policy")]
    [InlineData("Average premium by region for motor and home policies", "Average premium with policy type motor or home by region and policy type | Average premium with policy type motor or home by region")]
    [InlineData("Are claims higher in the north than in the south?", "Number of claims with region North or South by region | Total claim amount with region North or South by region | Average claim amount with region North or South by region")]
    public void Questions_that_were_misread_are_asked_back(string question, string choices)
    {
        var reading = Read(question);
        Assert.True(reading.Unclear);
        Assert.Equal(choices, string.Join(" | ", reading.Choices.Select(Schema.Write)));
        Assert.All(reading.Choices, c => Assert.Equal(Schema.Write(c), Read(Schema.Write(c)).Query is { } query ? Schema.Write(query) : null)); // selecting one asks it
    }

    [Fact]
    public void Questions_that_were_misread_and_cannot_be_read_safely_are_refused() => Assert.All((string[])
    [
        "Which regions have the most claims, lowest first?",
        "Top 3 regions by claims, lowest first",
        "Which policy types have the highest average premium, from lowest to highest?",
        "How many policies did we have at the end of 2024?",
        "How many policies in force at the end of 2024?",
        "Policies at the beginning of last year",
        "Claims of policies by the end of 2024",
        "Total premium by customer",
        "Claims by customer",
        "How many claims by policy?",
        "Customers by number of claims",
        "Customers by average premium",
        "What is the total amount of customers in the north?",
        "What is the total amount of policies?",
        "What is the average amount of a motor policy?",
        "How many customers are under 18 and over 65?",
        "How many customers are aged 30-39 and 50-59?",
        "How many claims before 2020 and after 2023?",
        "How much did we pay for rejected claims?",
        "Pending payouts",
        "Motor policies in 2024 that ended in 2025",
        "Compare women with a policy and men without a policy",
        "Are there more claims in the north in 2024 than in the south in 2025?",
        "Compare women over 60 and men under 30",
        "Is the average claim amount higher for women over 60 than for men?",
        "Are there more motor claims in 2024 than home claims?",
        "Compare claims for men and women in the north or over 60",
        "How many policies started in 2023 without claims in 2024?",
        "How many customers joined in 2023 and had no claims in 2024?",
        "How many claims excluding the north and women?",
        "How many claims except motor and pending?",
        "How many claims except rejected motor claims?",
        "How many customers excluding women over 60?",
        "How many customers without a claim and a policy?",
        "How many customers do not have a motor policy and a home policy?",
        "What percentage of claims were paid vs rejected?",
        "How many claims in the south and customers?",
        "How many claims were rejected and customers over 60?",
        "How many claims were paid and how much?",
        "What is the number of claims and the number of rejected claims?",
        "How many customers do we have and how many are women?",
        "How many policies of women over 500?",
        "How many claims for customers over 60 over 5000?",
        "How many claims with amount over 1000 and 2000?",
        "How many claims were made by new customers in 2024?",
        "How many customers joined under 30?",
        "Average age of customers at joining",
        "Top 5 women by region",
        "Top 3 claims by region",
        "Top 5 largest claims by region",
        "How many claims in the last year?",
        "How many claims in the last month?",
        "Which region has the most and the fewest claims?",
        "Do women in the north have more claims than men?",
        "How many claims over 2000?",
        "Total claim amount and paid claim amount by region",
        "How many policies and active policies do we have?",
        "Average premium and motor premium by region",
        "Number of customers and women by region",
        "How many motor claims and pending claims by region?",
        "How many women and customers under 30?",
        "How many claims are rejected, and what is the total?",
        "How many customers made a claim last year?",
        "Active policies in 2025 vs 2024",
        "Which month had the most active policies in 2025?",
        "Claims in 2022, 2023, 2025",
        "How many claims in 2025? And in 2024?",
        "How many claims in the north? And the south?",
        "How many customers have an active policy?",
        "How many customers have an expired policy?",
        "How many customers with motor and home policies?",
        "What share of women have motor policies and claims?",
        "Claims by region; claims by type",
        "How many customers have both a car and a motor policy?",
        "How many customers do not have both a motor and a home policy?",
    ], question =>
    {
        var reading = Read(question);
        Assert.Null(reading.Query);
        Assert.False(reading.Unclear);
        Assert.NotEmpty(reading.Message);
    });

    // ---------- Forecasts. Today is 24 December 2026 ----------
    [Theory]
    [InlineData("What will our claims be in 2027?")] // once read as "claims in 2027", and answered with 0
    [InlineData("What will our claims be next year?")]
    [InlineData("What'll our claims be in 2031?")]
    [InlineData("How many claims will we have by 2028?")]
    [InlineData("How many claims are we going to get in Q1 2027?")]
    [InlineData("What will our claims be this year?")]
    [InlineData("Will claims be higher in 2027 than in 2026?")]
    [InlineData("Which region will have the most claims next quarter?")]
    [InlineData("How much will we pay out in 2027?")]
    [InlineData("What will the average premium be in 2027?")]
    [InlineData("How many customers will join in 2027?")]
    [InlineData("How many policies will we have in 2027?")]
    [InlineData("How many claims will there be in 2027 for policies ending in 2027?")]
    [InlineData("Predict our claims for next year.")]
    [InlineData("Can you predict the total premium?")]
    [InlineData("How many claims should we expect next quarter?")]
    [InlineData("Expected number of new customers next month")]
    [InlineData("Forecast the total claims for the next financial year.")]
    [InlineData("Forecasted premium by region")]
    [InlineData("Project future claim volumes.")]
    [InlineData("What is the projected claim amount for 2027?")]
    [InlineData("What are our future claims?")]
    [InlineData("Estimate claims for the coming year")]
    [InlineData("Claims in the coming quarter")]
    public void A_forecast_is_refused_with_questions_that_work(string question)
    {
        var reading = Read(question);
        Assert.True(reading is { Query: null, Unclear: false, Why: Why.Missing }, reading.Message);
        Assert.Contains("doesn’t predict, forecast or estimate", reading.Message);
        Assert.Equal(["Number of claims by claim year", "Average claim amount by claim year", "Number of policies with end date in 2027"], reading.Choices.Select(Schema.Write));
    }

    [Theory]
    [InlineData("How many policies will expire in 2027?", "Number of policies with end date in 2027")]
    [InlineData("How many policies will expire next year?", "Number of policies with end date in 2027")]
    [InlineData("How many policies end next quarter?", "Number of policies with end date in Q1 2027")]
    [InlineData("Policies expiring next month by region", "Number of policies with end date in January 2027 by region")]
    [InlineData("How many policies start in 2027?", "Number of policies with start date in 2027")]
    [InlineData("How many policies are active in 2027?", "Number of policies with cover active in 2027")]
    [InlineData("How many claims have a claim date in 2027?", "Number of claims with claim date in 2027")]
    [InlineData("Number of claims with claim date in 2027", "Number of claims with claim date in 2027")]
    [InlineData("How many claims are already recorded in 2027?", "Number of claims with claim date in 2027")]
    [InlineData("How many claims were there in 2025?", "Number of claims with claim date in 2025")]
    [InlineData("How many claims this year?", "Number of claims with claim date in 2026")]
    [InlineData("Compare claims in 2024 and 2025", "Number of claims with claim date from 2024 to 2025 by claim year")]
    [InlineData("Number of claims by year", "Number of claims by claim year")]
    [InlineData("Will you show me claims by region?", "Number of claims by region")]
    public void What_is_recorded_is_no_forecast(string question, string expected) =>
        Assert.Equal(expected, Read(question) is var reading && reading.Query is { } query ? Schema.Write(query) : reading.Message);

    [Theory]
    [InlineData("How many claims in 2027?", "Number of claims with claim date in 2027")]
    [InlineData("Claims next year", "Number of claims with claim date in 2027")]
    [InlineData("Average claim amount by region after 2026", "Average claim amount with claim date since 2027 by region")]
    [InlineData("How many customers are joining in 2027?", "Number of customers with join date in 2027")]
    [InlineData("How many new policies in 2027?", "Number of policies with start date in 2027")]
    [InlineData("What will our claims be?", "Number of claims")]
    [InlineData("Which region will have the most claims?", "Number of claims by region, highest first")]
    [InlineData("How many policies will start in 2027?", "Number of policies with start date in 2027")]
    [InlineData("How many policies will be active in 2027?", "Number of policies with cover active in 2027")]
    public void What_could_be_a_forecast_is_asked_about(string question, string choice)
    {
        var reading = Read(question);
        Assert.True(reading is { Query: null, Unclear: true }, reading.Message);
        Assert.StartsWith("Verity doesn’t forecast.", reading.Message);
        Assert.Equal([choice], reading.Choices.Select(Schema.Write));
        Assert.Equal(choice, Schema.Write(Read(choice).Query!)); // choosing it answers it, and doesn't ask again
    }

    [Fact]
    public void The_next_year_could_be_two_things() =>
        Assert.True(Read("Policies expiring in the next year") is { Query: null, Why: Why.Unclear } reading && reading.Message.Contains("from today"));

    /// <summary>The same question on two days: what has begun is counted, what hasn't is asked about.</summary>
    [Fact]
    public void Whether_a_time_is_still_to_come_depends_on_the_day()
    {
        Assert.True(AskReader.Read("How many claims in 2027?", new(2026, 12, 31)).Unclear);
        Assert.NotNull(AskReader.Read("How many claims in 2027?", new(2027, 1, 1)).Query);
        Assert.Null(AskReader.Read("What will our claims be in 2030?", new(2029, 6, 1)).Query);
    }
}
