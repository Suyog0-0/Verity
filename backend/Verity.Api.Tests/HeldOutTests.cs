using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Verity.Api.Application;

namespace Verity.Api.Tests;

/// <summary>
/// What a model would be told about four batches that nobody used while the rules and the word list were written (worker/tests/test_held_out.py).
/// The perfect reply is written by the test, from the known truth. So these numbers say what suggestions could at most carry, and nothing about any model.
/// Explained in docs/v3/evaluation-m2.md.
/// </summary>
public class HeldOutTests
{
    internal sealed record Batch(Round[] Rounds, Dictionary<string, Dictionary<string, string>> Means, string[] Secrets);
    internal sealed record Round(JsonElement[] Questions, JsonElement? Profile)
    {
        public List<OpenQuestion> Open { get; } = [.. Questions.Select((q, i) => new OpenQuestion(new Guid(i + 1, 0, 0, new byte[8]), q.GetProperty("body")))];
        /// <summary>Null: nothing here may be asked. In this set those are the regions written 1 to 5.</summary>
        public DataSummary? Asked => DataSummary.Of(Open, Profile is { ValueKind: JsonValueKind.Object } p ? p : null);
        public DataSummary Summary => Asked!;
        public JsonElement Truth(Guid question) => Questions[Open.FindIndex(o => o.Id == question)].GetProperty("answer");
    }

    internal static Dictionary<string, Batch> All([CallerFilePath] string here = "") =>
        JsonSerializer.Deserialize<Dictionary<string, Batch>>(File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "../../worker/tests/held_out.json")), JsonSerializerOptions.Web)!;

    /// <summary>What somebody who knows the file would reply, as far as the summary lets them say it.</summary>
    internal static SuggestionReply Perfect(DataSummary summary, Round round, Dictionary<string, Dictionary<string, string>> means)
    {
        string[] Evidence(params string[] about) => [.. summary.Facts.Where(f => f.About.Intersect(about).Any()).Take(3).Select(f => f.Id)];
        var (answers, meanings, unclear) = (new List<SuggestedAnswer>(), new List<SuggestedMeaning>(), new List<UnclearQuestion>());
        foreach (var q in summary.Questions)
        {
            var field = $"{q.Dataset}.{q.Field}";
            if (q.Kind == "values")
            {
                var known = q.Values.Where(v => means[field].ContainsKey(v.Value[0])).Select(v => new ValueMeaning(v.Key, means[field][v.Value[0]])).ToArray();
                if (known.Length > 0) meanings.Add(new(q.Id, known, AiOperation.MapValues, "Do these mean what is shown?", Evidence(field), "They look like short forms.", 0.9));
                else unclear.Add(new(q.Id, "What do these stand for?", "Nothing says what they mean."));
                continue;
            }
            var truth = round.Truth(q.Behind[0].Id);
            string[] choices = q.Kind == "date" ? truth.GetProperty("formats").Deserialize<string[]>()! : [truth.GetProperty("choice").GetString()!];
            string[] about = q.Kind == "column" ? [.. System.Text.RegularExpressions.Regex.Matches(choices[0], "c[0-9]+").Select(c => $"{q.Dataset}.{c.Value}")] : [field];
            if (choices.All(q.Choices.ContainsKey) && Evidence(about).Length > 0) answers.Add(new(q.Id, choices, q.Choices[choices[0]], Evidence(about), "It fits what was measured.", 0.9));
            else unclear.Add(new(q.Id, "Which one is it?", "The facts don't settle it."));
        }
        return new(SuggestionCheck.Version, [.. answers], [.. meanings], [.. unclear], []);
    }

    internal static string[] Marked(JsonElement question) => [.. question.GetProperty("body").GetProperty("choices").EnumerateArray().Where(c => c.GetProperty("suggested").GetBoolean()).Select(c => c.GetProperty("value").GetString()!)];

    /// <summary>V2's own mark is right if ticking it, and nothing else, gives the true answer.</summary>
    internal static bool V2IsRight(JsonElement question)
    {
        var (body, truth, marked) = (question.GetProperty("body"), question.GetProperty("answer"), Marked(question));
        if (marked.Length == 0) return false;
        if (truth.TryGetProperty("choice", out var choice)) return marked is [var one] && one == choice.GetString();
        if (truth.TryGetProperty("formats", out var formats)) return marked.Order().SequenceEqual(formats.Deserialize<string[]>()!.Order());
        var map = truth.GetProperty("map").Deserialize<Dictionary<string, string?>>()!;
        return body.GetProperty("kind").GetString() == "multiple" ? map.All(m => m.Value == (marked.Contains(m.Key) ? body.GetProperty("becomes").GetString() : null)) : marked is [var only] && map.Values.Single() == only;
    }

    [Fact]
    public void What_suggestions_could_carry_at_most_is_the_number_written_down()
    {
        var found = new Dictionary<string, (int Asked, int V2Right, int V2Wrong, int Reachable, int Confirmations, int Named)>();
        foreach (var (name, batch) in All())
        foreach (var round in batch.Rounds)
        {
            var (summary, items, reply) = (round.Asked, new List<SuggestionView>(), (SuggestionReply?)null);
            if (summary is not null)
            {
                reply = Perfect(summary, round, batch.Means);
                Assert.Empty(SuggestionCheck.Problems(reply, summary));
                items = [.. SuggestionService.Items(reply, summary)];
            }
            var uses = items.SelectMany(i => i.Uses).ToList();
            Assert.All(uses, u => Assert.True(JsonNode.DeepEquals(u.Decision, JsonNode.Parse(round.Truth(u.Question).GetRawText())), u.Decision.ToJsonString())); // a perfect reply never becomes a wrong answer on its way
            found[$"{name}, {(round.Profile is { ValueKind: JsonValueKind.Object } ? "values" : "columns")}"] = (round.Questions.Length, round.Questions.Count(V2IsRight),
                round.Questions.Count(q => Marked(q).Length > 0 && !V2IsRight(q)), uses.Count, items.Count(i => i.Uses.Length > 0),
                // The right column's name says something to a model, in Verity's words. Without it only the shape of the values is left to go by.
                reply?.Answers.Count(a => a.Choices[0].StartsWith('c') && summary!.Facts.Any(f => f.About is [var one] && one.EndsWith('.' + a.Choices[0]) && f.Says.Contains(" is about "))) ?? 0);
        }
        // Asked, marked right by V2, marked wrong by V2, answerable with a suggestion, confirmations needed for those, right columns whose name got through.
        Assert.Equal(["codes, columns: (16, 0, 0, 16, 16, 15)", "codes, values: (16, 12, 0, 16, 4, 0)", "hostile, columns: (11, 2, 0, 11, 11, 11)", "hostile, values: (7, 5, 0, 7, 3, 0)",
            "mixed, values: (13, 3, 1, 11, 6, 0)", "unclear, columns: (5, 0, 0, 4, 4, 4)", "unclear, values: (2, 2, 0, 0, 0, 0)"], found.Select(f => $"{f.Key}: {f.Value}"));
    }
}
