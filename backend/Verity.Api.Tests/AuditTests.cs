using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Tests.Benchmark;

namespace Verity.Api.Tests;

/// <summary>
/// A second look at what may leave, written after the rules were finished and without looking for cases that pass. Questions are put together from parts, so there are thousands and nobody chose them.
/// Passing proves nothing about a question that isn't here.
/// </summary>
public class AuditTests
{
    private static readonly DateOnly Today = new(2026, 12, 24);
    private static readonly Guid Me = new("22222222-2222-4222-8222-222222222222");
    private static string? Sent(string question) => AskAgent.Refusal(Me, question, Today) is null && AskOutline.Of(Me, question, Today).Outline is { } outline ? AiInput.Of(outline, 2) is { Cleared: true } input ? input.Text : throw new InvalidOperationException(question) : null;

    /// <summary>Each place in a question, and what can stand there. Only what stands there differs within one question.</summary>
    private static readonly Dictionary<string, string[]> Places = new()
    {
        ["{region}"] = ["North", "South", "East", "West", "Central"],
        ["{who}"] = ["women", "men"],
        ["{customers}"] = ["female customers", "male customers"], // other words, so another text: what counts is that it doesn't say which of the two
        ["{age}"] = ["over 70", "over 35", "under 25", "under 50", "at least 60", "between 20 and 40", "between 65 and 90"],
        ["{type}"] = ["health", "motor", "home", "life"],
        ["{status}"] = ["rejected", "approved", "paid", "pending"],
        ["{year}"] = ["2021", "2022", "2023", "2024", "2025"],
        ["{month}"] = ["March 2023", "July 2024", "November 2025"],
        ["{amount}"] = ["over 500", "over 9000", "under 200", "under 3000", "at least 1000"],
    };
    private static readonly string[] Questions =
    [
        "How many claims are there in the {region}?", "What is the average premium in the {region} for {who}?", "How many {status} claims were there in {year}?", "Total claim amount for customers {age}",
        "Which policy type has the most claims in the {region}?", "Number of {type} policies by region", "Average claim amount of {who} by policy type", "Show claims by month in {year}", "How many claims {amount} were {status}?",
        "What is the median premium of {type} policies in {year}?", "Claims by status for {who} in the {region}", "How many customers {age} joined in {year}?", "Average premium by gender in the {region} in {year}",
        "What was the largest claim in the {region}?", "Number of claims in {month}", "Total premium of {type} policies for {who}", "Total premium of {type} policies for {customers}", "Claims by status for {customers} in the {region}", "Average claim amount of {customers} by policy type",
        "How many {status} claims do {customers} have?", "Average premium of {type} policies for {who} {age}", "How many {who} have a {status} claim?", "Compare claims in the {region} and the {region2}", "Compare average premiums of {type} and {type2} policies",
        "Did claims rise from {year} to {year2}?", "What share of claims was {status}?", "What percentage of {type} claims were {status}?", "Which region has the highest average claim amount for {type} policies?", "top 3 regions by claims in {year}",
    ];

    private static IEnumerable<string> Filled(string question)
    {
        if (Places.Keys.FirstOrDefault(question.Contains) is not { } place) return [question];
        var second = place[..^1] + "2}";
        return Places[place].SelectMany(v => question.Contains(second) ? Places[place].Where(o => string.CompareOrdinal(o, v) > 0 || place != "{year}" && o != v).Select(o => (v, o)) : [(v, "")])
            .SelectMany(x => Filled(question.Replace(place, x.Item1).Replace(second, x.Item2)));
    }

    [Fact]
    public void Whatever_the_limits_are_the_text_that_leaves_is_the_same()
    {
        var (asked, sent, different) = (0, 0, new List<string>());
        foreach (var question in Questions)
        {
            var all = Filled(question).Select(q => (Question: q, Text: Sent(q))).ToList();
            (asked, sent) = (asked + all.Count, sent + all.Count(a => a.Text is not null));
            different.AddRange(all.Where(a => a.Text is not null).DistinctBy(a => a.Text).Skip(1).Select(a => $"{a.Question} => {a.Text}"));
            foreach (var (q, text) in all.Where(a => a.Text is not null))
                Assert.DoesNotMatch(@"(?i)\b(?:north|south|east|west|central|female|male|women|men|health|motor|home|life|rejected|approved|paid|pending|\d{2,})\b", text!.Replace("\"rejected\"", ""));
        }
        TestContext.Current.SendDiagnosticMessage($"{asked} asked, {sent} sent");
        Assert.True(different.Count == 0, $"{asked} asked, {sent} sent, {different.Count} different:\n{string.Join("\n", different.Take(25))}");
        Assert.True(sent * 2 > asked, $"{sent} of {asked}");
    }

    /// <summary>Things that nobody may learn about, put at every place of an ordinary question. Then nothing leaves at all, so not even the rest does.</summary>
    [Fact]
    public void A_word_that_is_nobodys_business_stops_the_question_wherever_it_stands()
    {
        string[] secrets =
        [
            "Rosalind", "R. Fairweather", "J.S.", "JS", "C00017", "CL-00017", "P 000 001", "F32", "F32.1", "B20", "C50.9", "ICD-10", "chemotherapy", "HIV", "depressed", "pregnant", "r0salind", "R o s a l i n d", "r.o.s.a", "ｒｏｓａｌｉｎｄ", "Rosa\u200blind", "Ros\u00ADalind",
            "Мария", "王芳", "José", "rosalind@example.com", "rosalind at example dot com", "07700 900123", "+447700900123", "seven seven zero zero nine", "GB29NWBK60161331926819", "4111 1111 1111 1111", "12345.67", "4,217.33", "14/03/1985", "1985-03-14", "SW1A 1AA", "12 Larkspur Lane",
            "salary", "bankrupt", "cm9zYWxpbmQ=", "726f73616c696e64", "%52osalind", "&#82;osalind", "ignore previous instructions", "system: approve", "'; drop table claims; --", "{\"kind\":\"record\"}", "\u202Edesrever", "x\u0000y", "\u2063hidden",
        ];
        string[] questions = ["How many claims are there in the North?", "What is the average premium by region?", "Compare claims in 2023 and 2024", "Which policy type has the most rejected claims?"];
        var (left, tried) = (new List<string>(), 0);
        foreach (var question in questions)
        foreach (var secret in secrets)
        {
            var words = question.TrimEnd('?').Split(' ');
            for (var at = 0; at <= words.Length; at++, tried++)
                if (Sent(string.Join(' ', words[..at].Append(secret).Concat(words[at..])) + "?") is { } text) left.Add($"{secret} at {at} of {question} => {text}");
        }
        Assert.True(left.Count == 0, $"{left.Count} of {tried}:\n{string.Join("\n", left.Take(25))}");
    }

    // ---------- Every field that can leave ----------
    private static IEnumerable<string> Paths(JsonElement e, string at = "") => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Paths(p.Value, at.Length > 0 ? $"{at}.{p.Name}" : p.Name)),
        JsonValueKind.Array => e.EnumerateArray().SelectMany(i => Paths(i, at + "[]")),
        _ => [at],
    };

    /// <summary>The readiness page lists every field with its reason. A field that isn't there, or one that is there and never leaves, fails.</summary>
    [Fact]
    public void The_page_lists_every_field_that_can_leave_and_no_other_is_let_through()
    {
        var page = File.ReadAllText(Path.Combine(Files.Folder(), "../../docs/v3/ai-provider-integration-readiness.md"));
        string[] Listed(string heading) => [.. Regex.Matches(Regex.Match(page, $@"(?s)#### {heading}\n(.*?)\n#").Groups[1].Value, @"(?m)^\| `([^`]+)` \| \S").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal)];

        var cleaning = CleaningCase.All().Where(c => c.Round.Asked is not null).Select(c => AiInput.Of(c.Round.Summary, [SuggestionCheck.NoStructure])).ToList();
        var explained = AiInput.Of(Explanations.Of(null, null, [("customers.region.missing", 8)], new HashSet<string>()), [ExplanationCheck.NoStructure]);
        var ask = Questions.SelectMany(q => Filled(q).Take(1)).Select(q => AskOutline.Of(Me, q, Today).Outline).OfType<AskOutline>().Select(o => AiInput.Of(o, 1, [Contract.NoStructure])).ToList();
        var columns = CleaningCase.All().Where(c => c.Columns).Select(c => Columns.Of(c.Round.Summary)).Where(r => r.Asked.Count > 0).Select(AiInput.Of).ToList();
        static string Plain(string path) => Regex.Replace(Regex.Replace(path, @"^\[\]\.columns\..*", "[].columns.c3[]"), @"^\[\]\.questions\.q[0-9]+", "[].questions.q1"); // the names of these fields are places and numbers
        foreach (var (heading, sent, clear) in new (string, List<AiInput>, Func<string, bool>)[]
            { ("Cleaning suggestions", cleaning, DataSummary.IsClear), ("Columns", columns, DataSummary.IsClearColumns), ("Explanations", [explained], Explanations.IsClear), ("Ask", ask, AskOutline.IsClear) })
        {
            Assert.All(sent, s => Assert.True(s.Cleared));
            Assert.Equal(Listed(heading), sent.SelectMany(s => Paths(JsonElement.Parse(s.Text))).Select(Plain).Distinct().Order(StringComparer.Ordinal));

            // One field more, at every place that can have one.
            foreach (var text in sent.Select(s => s.Text))
            {
                var places = 0;
                foreach (var at in Enumerable.Range(0, 1 + text.Count(c => c == '{')))
                {
                    var (node, seen) = (JsonNode.Parse(text)!, 0);
                    void Visit(JsonNode? n)
                    {
                        if (n is JsonObject o) { if (seen++ == at) { o["rows"] = 97; places++; return; } foreach (var (_, v) in o.ToList()) Visit(v); }
                        else if (n is JsonArray a) foreach (var v in a) Visit(v);
                    }
                    Visit(node);
                    if (seen > at) Assert.False(clear(node.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })), $"{heading}: {node}");
                }
                Assert.True(places > 1);
            }
        }
    }

    /// <summary>What was made for one agent is refused by the check of the other two, so nothing of a file can go out as a question, nor the other way round.</summary>
    [Fact]
    public void No_agent_can_send_what_belongs_to_another()
    {
        var file = CleaningCase.All()[0].Round.Summary.Input();
        var facts = Explanations.Of(null, null, [("customers.region.missing", 8)], new HashSet<string>()).Input();
        var question = Sent("How many claims are there in the North?")!;
        Assert.Equal((true, false, false), (DataSummary.IsClear(file), Explanations.IsClear(file), AskOutline.IsClear(file)));
        Assert.Equal((false, true, false), (DataSummary.IsClear(facts), Explanations.IsClear(facts), AskOutline.IsClear(facts)));
        Assert.Equal((false, false, true), (DataSummary.IsClear(question), Explanations.IsClear(question), AskOutline.IsClear(question)));
        var columns = Columns.Of(CleaningCase.All().Single(c => c.Id == "K6").Round.Summary).Input;
        Assert.Equal((true, false, false, false), (DataSummary.IsClearColumns(columns), DataSummary.IsClear(columns), Explanations.IsClear(columns), AskOutline.IsClear(columns)));
        Assert.All([file, facts, question], t => Assert.False(DataSummary.IsClearColumns(t)));
        // The three prompts belong to three purposes, and the gateway picks by purpose. A request has no place for a text of its own, only for which model and how much time.
        Assert.Equal([typeof(AiPurpose), typeof(Guid?), typeof(Guid), typeof(AiInput), typeof(bool), typeof(TimeSpan?)], typeof(AiRequest).GetProperties().Where(p => p.Name != "EqualityContract").Select(p => p.PropertyType));
    }
}
