using System.Diagnostics;
using Verity.Api.Application;

namespace Verity.Api.Tests;

public class AskCorpusTests
{
    private static readonly DateOnly Today = new(2026, 12, 24);
    private static Reading Read(string question) => AskReader.Read(question, Today);

    /// <summary>"answer sentence", "? choice | choice" or "! kind", as in AskCorpus.</summary>
    private static string Outcome(string question) =>
        AskGate.Sensitive(question) is not null ? "! gate"
        : Read(question) is var reading && reading.Query is { } query ? Schema.Write(query)
        : reading.Unclear ? $"? {string.Join(" | ", reading.Choices.Select(Schema.Write))}"
        : $"! {reading.Why.ToString().ToLowerInvariant()}";

    [Fact]
    public void Every_question_gets_the_reading_written_down_for_it()
    {
        var all = AskCorpus.All.ToList();
        Assert.True(all.Count + AskGateTests.Ordinary.Count >= 300);
        Assert.Equal(all.Count, all.DistinctBy(q => q.Question).Count());
        Assert.Empty(all.Where(q => Outcome(q.Question) is var got && q.Expected switch
        {
            "? *" => got[0] != '?',
            "! *" => got[0] is not ('!' or '?'),
            _ => got != q.Expected,
        }).Select(q => $"{q.Question}: {Outcome(q.Question)}"));
    }

    /// <summary>What V2 does with the written-down questions, for V3 to be compared with: docs/v3/evaluation-baseline.md. Change the two together.</summary>
    [Fact]
    public void The_baseline_of_V2_is_the_one_written_down()
    {
        var all = AskCorpus.All.Select(q => q.Question).Concat(AskGateTests.Ordinary.Select(q => q.Data)).Select(q => (Question: q, Outcome: Outcome(q))).ToList();
        int Count(string start) => all.Count(q => q.Outcome.StartsWith(start));
        Assert.Equal((515, 352, 39, 124), (all.Count, all.Count - Count("?") - Count("!"), Count("?"), Count("!")));
        Assert.Equal("calculation 9, conflict 3, gate 1, missing 27, records 4, several 5, unclear 30, word 45", string.Join(", ", all.Where(q => q.Outcome[0] == '!').CountBy(q => q.Outcome).OrderBy(q => q.Key, StringComparer.Ordinal).Select(q => $"{q.Key[2..]} {q.Value}")));
        Assert.Equal("3fc1f195a25747ebdd3e8185c8a64e1387943f8b3efc9de2f07d459fa2f140a7", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', all.Select(q => $"{q.Question} => {q.Outcome}"))))));
    }

    /// <summary>"among" was once refused as an unknown word. It is read by its place, so where it does nothing it still is.</summary>
    [Theory]
    [InlineData("How are claims spread {0} the regions?", "Number of claims by region")]
    [InlineData("How many claims are there {0} the different policy types?", "Number of claims by policy type")]
    [InlineData("What is the total premium {0} home policies?", "Total premium with policy type home")]
    [InlineData("What is the average claim amount {0} women in the East?", "Average claim amount with region East and gender female")]
    [InlineData("What is the average premium {0}?", "! word")]
    [InlineData("How many claims {0} are there?", "! word")]
    [InlineData("How many claims are {0} Miller?", "! word")]
    public void Connecting_words_are_read_by_their_place(string question, string expected) =>
        Assert.All(["among", "amongst", "across", "within"], word => Assert.Equal(expected, Outcome(string.Format(question, word))));

    [Theory]
    [InlineData("How are claims distributed among Miller?")]
    [InlineData("Among Rose, how many claims are there?")]
    [InlineData("How many claims did Janice make in the northern region?")]
    public void A_word_that_could_be_a_name_is_never_repeated(string question) => Assert.DoesNotMatch("(?i)miller|rose|janice", Read(question).Message);

    [Fact]
    public void A_message_only_quotes_words_the_person_wrote()
    {
        foreach (var (question, _) in AskCorpus.All)
            foreach (System.Text.RegularExpressions.Match quoted in System.Text.RegularExpressions.Regex.Matches(Read(question).Message, @"word (\d+) of that question \(“(\w+)”\)"))
                Assert.Equal(quoted.Groups[2].Value, question.Split(' ')[int.Parse(quoted.Groups[1].Value) - 1].Trim('?', ',', '.', ';', ')', '(').ToLowerInvariant());
    }

    [Fact]
    public void A_slip_is_offered_and_never_assumed()
    {
        var reading = Read("How many cliams are there?");
        Assert.True(reading is { Query: null, Unclear: true, Choices.Count: 1 });
        Assert.Contains("“claims”", reading.Message);
        Assert.Equal("! word", Outcome("How many clans are there?"));
    }

    [Fact]
    public void What_is_offered_next_is_read_as_the_query_it_stands_for()
    {
        var queries = AskCorpus.All.Select(q => q.Question).Concat(AskGateTests.Ordinary.Select(q => q.Data)).Where(q => AskGate.Sensitive(q) is null).Select(Read).SelectMany(r => r.Choices.Append(r.Query)).OfType<AskQuery>().ToList();
        Assert.All(queries, query =>
        {
            Assert.Equal(Schema.Write(query), Schema.Write(Read(AskExplain.Ask(query)).Query!));
            var next = AskExplain.Next(query);
            Assert.InRange(next.Count, 0, 3);
            Assert.All(next, text => Assert.True(Read(text).Query is { } other && Schema.Write(other) != Schema.Write(query), text));
        });
        Assert.Equal(["Which region has the highest average annual premium?", "What is the average annual premium by policy type?", "What is the total annual premium by region?"],
            AskExplain.Next(Read("What is the average annual premium by region?").Query!));
    }

    [Fact]
    public void An_answer_is_explained_in_parts()
    {
        var detail = AskExplain.Detail(Read("Which region has the lowest average claim amount for motor policies?").Query!);
        Assert.Equal("Average claim amount with policy type motor by region, lowest first", detail.Read);
        Assert.Equal(["Data: Claims", "Measure: Average claim amount", "Grouped by: Region", "Limited to: Policy type motor", "Order: Lowest first"], detail.Calculation.Select(p => $"{p.Label}: {p.Text}"));
        Assert.Equal("Verity added up the claim amount of every matching claim and divided by the number of claims, separately for each region. The region is that of the customer the claim belongs to.", detail.How);

        var premium = AskExplain.Detail(Read("What is the total annual premium?").Query!);
        Assert.Contains("Premium means the agreed price for one year of an insurance policy, not proof of payment. The data doesn’t say what was collected or is still owed.", premium.Limits);
        Assert.Contains(premium.Limits, l => l.Contains("already ended"));
        Assert.DoesNotContain(AskExplain.Detail(Read("Total premium of policies active today").Query!).Limits, l => l.Contains("already ended"));
        Assert.Contains("none of your loaded claims meet all of these limits: region West", AskExplain.Detail(Read("claims in the West").Query!, true).How);
    }

    /// <summary>Repeated words may not make the rules slow: a question can have 500 characters, and anyone who is signed in can send it.</summary>
    [Fact]
    public void No_question_takes_long_to_read()
    {
        Read("claims by region");
        foreach (var part in (string[])["all of ", "the ", "among the ", "claims ", "north and ", "motor or ", "each region ", "by region ", "between ", "which ", "average ", "share ", "how many ", "1 ", "2024 and ", "with ", "customers with a ", "not ", "compare ", "costs more ", "split ", "premium "])
            foreach (var end in (string[])["", "x", "claims by region", "which region"])
            {
                var text = string.Concat(Enumerable.Repeat(part, 500 / part.Length + 1))[..(500 - end.Length)] + end;
                var watch = Stopwatch.StartNew();
                Read(text);
                Assert.True(watch.ElapsedMilliseconds < 500, $"{part}: {watch.ElapsedMilliseconds} ms");
            }
    }
}
