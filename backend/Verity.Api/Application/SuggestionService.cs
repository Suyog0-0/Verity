using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary>
/// Suggestions for the questions a batch waits with. A person asks for them, the gateway makes the call, and only a checked reply is saved.
/// They change nothing: an answer is still given by a person, through the same door as in V2 (app.answer_question). Without a provider this does nothing at all.
/// </summary>
public sealed partial class SuggestionService(TenantDb db, IAiGateway ai, ILogger<SuggestionService> log)
{
    /// <summary>For dates, numbers, ids and codes. Questions about columns have their own: <see cref="Columns"/>.</summary>
    public const string PromptVersion = "cleaning-suggestions-4"; // the name of the file in Prompts. A changed prompt gets a new file and a new name
    public static readonly string Prompt = ReadPrompt(PromptVersion);

    /// <summary>Asks about columns as before <see cref="Columns"/> too. ONLY THE TESTS set it. It is still the baseline for GPT-OSS: docs/v3/prompt-comparison.md.</summary>
    internal bool OldForm { get; init; }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) } };
    private sealed record Saved(string? Status, string? Failure, string? Provider, string? Model, DateTimeOffset? CreatedAt, SuggestionReply? Body);
    private sealed record Open(Guid RunId, DataSummary? Summary, Columns.Round? Round, List<string> Withheld);

    public async Task<SuggestionsView> GetAsync(Guid user, Guid batchId, CancellationToken ct)
    {
        var open = await OpenAsync(user, batchId, ct); // first, so that someone else's batch is refused also while AI is off
        if (!ai.IsAvailable(AiPurpose.CleaningPlan) || open is null) return new(false, "none");
        if (open.Summary is not { } summary) return open.Withheld.Count > 0 ? new(true, "kept_back", Withheld: [.. open.Withheld]) : new(false, "none");
        var fingerprint = summary.Fingerprint;
        var (made, last) = await db.RunAsync(user, async c => (
            (await c.QueryAsync("select count(*)::int from app.suggestions where run_id = $1", r => r.GetInt32(0), ct, open.RunId))[0],
            (await c.QueryAsync(
                """
                select jsonb_build_object('status', s.status, 'failure', s.failure, 'createdAt', s.created_at, 'body', s.body, 'provider', a.provider, 'model', a.model)::text
                  from app.suggestions s left join lateral (select provider, model from app.ai_calls where correlation_id = s.id order by created_at desc limit 1) a on true
                 where s.run_id = $1 and s.summary_sha256 = $2 order by s.status = 'ready' desc, s.created_at desc limit 1
                """, r => JsonSerializer.Deserialize<Saved>(r.GetString(0), Json)!, ct, open.RunId, fingerprint)).FirstOrDefault()), ct);
        var left = Math.Max(0, PerRun - made);
        if (last is null) return new(true, "none", Left: left, Withheld: [.. summary.Withheld]);
        // Checked again: the code that checks may have become stricter since it was saved.
        var body = last.Body is { } b && SuggestionCheck.Problems(b, summary).Count == 0 ? b : null;
        return new(true, last.Status == "ready" && body is null ? "failed" : last.Status!, last.Failure, last.Provider, last.Model, last.CreatedAt, left, [.. summary.Withheld], body is null ? [] : [.. Items(body, summary)]);
    }

    private const int PerRun = 4; // shown only: app.start_suggestion decides

    public async Task<SuggestionsView> AskAsync(Guid user, Guid batchId, Guid runId, CancellationToken ct)
    {
        var open = await OpenAsync(user, batchId, ct);
        if (!ai.IsAvailable(AiPurpose.CleaningPlan)) throw ApiException.Conflict("ai_unavailable", "Suggestions from AI aren’t available. You can answer the questions yourself.");
        if (open is null || open.RunId != runId) throw ApiException.Conflict("stale", "The batch has changed since you opened it. Reload the page to see the latest version.");
        if (open.Summary is not { } summary) throw ApiException.Conflict("nothing_to_suggest", "There is nothing here that AI could help with.");
        if (!await ai.IsAllowedAsync(user, AiPurpose.CleaningPlan, ct)) throw AiPermissions.Missing(); // before app.start_suggestion, which counts the tries

        var id = Guid.NewGuid();
        var started = await db.RunAsync(user, async c => (await c.QueryAsync("select app.start_suggestion($1, $2, $3, $4, $5)", r => r.GetString(0), ct,
            id, runId, open.Round is null ? PromptVersion : Columns.PromptVersion, SuggestionCheck.Version, summary.Fingerprint))[0], ct);
        if (started is "ready" or "working") return await GetAsync(user, batchId, ct); // pressed twice, or two tabs: one call is enough
        if (started != "ok") throw started switch
        {
            "limit_reached" => new ApiException(429, started, "Suggestions were already made as often as possible for this preparation. You can answer the questions yourself."),
            "stale" => ApiException.Conflict(started, "The batch has changed since you opened it. Reload the page to see the latest version."),
            _ => ApiException.NotFound(),
        };

        SuggestionReply? reply = null;
        var failure = "internal"; // unless something below says otherwise, also when it throws
        try
        {
            (reply, failure) = await CallAsync(user, batchId, id, summary, open.Round, ct);
        }
        finally
        {
            // Not the caller's token: a person who leaves doesn't leave it open.
            await db.RunAsync(user, c => c.ExecuteAsync("select app.finish_suggestion($1, $2, $3, $4)", CancellationToken.None, id,
                new NpgsqlParameter { Value = reply is null ? failure : DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text },
                new NpgsqlParameter { Value = reply is null ? DBNull.Value : JsonSerializer.Serialize(reply, Json), NpgsqlDbType = NpgsqlDbType.Jsonb },
                new NpgsqlParameter { Value = reply is null ? DBNull.Value : JsonSerializer.Serialize(Proposal(reply, summary), Json), NpgsqlDbType = NpgsqlDbType.Jsonb }), CancellationToken.None);
        }
        return await GetAsync(user, batchId, ct);
    }

    /// <summary>The gateway counts every call, and all of them carry the same id.</summary>
    private async Task<(SuggestionReply? Reply, string Failure)> CallAsync(Guid user, Guid batchId, Guid id, DataSummary summary, Columns.Round? round, CancellationToken ct)
    {
        if (round is not null)
        {
            SuggestionReply? Made(Dictionary<string, string> said) => Columns.Read(JsonSerializer.Serialize(said), round) is { } picks ? Columns.Reply(round, picks) : null;
            var chosen = await ai.TalkAsync<Dictionary<string, string>>(user, _ => new(AiPurpose.CleaningPlan, batchId, id, AiInput.Of(round)), AiTalk.Batch, SuggestionCheck.NoStructure,
                said => Made(said) is { } made ? SuggestionCheck.Problems(made, summary) : [SuggestionCheck.NoStructure], log, ct, correct: false); // one reply, as it was tried
            return (chosen.Value is { } value ? Made(value) : null, chosen.Failure is { } why ? DataSummary.Named(why) : "");
        }
        var talked = await ai.TalkAsync<SuggestionReply>(user, problems => new(AiPurpose.CleaningPlan, batchId, id, AiInput.Of(summary, problems)), AiTalk.Batch, SuggestionCheck.NoStructure,
            reply => SuggestionCheck.Problems(reply, summary), log, ct);
        return (talked.Value, talked.Failure is { } f ? DataSummary.Named(f) : "");
    }

    /// <summary>The questions this batch waits with right now. Null: it doesn't wait for answers.</summary>
    private Task<Open?> OpenAsync(Guid user, Guid batchId, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var json = JsonElement.Parse((await c.QueryAsync(
            """
            select jsonb_build_object('run', case when r.status = 'awaiting_answers' and b.status = 'ready_for_processing' then r.id end,
                'questions', coalesce((select jsonb_agg(jsonb_build_object('id', q.id, 'body', q.body) order by q.created_at, q.position) from app.questions q where q.run_id = r.id and q.retired_at is null), '[]'),
                'profile', (select s.detail from app.run_steps s where s.run_id = r.id and s.status = 'profiling' and s.detail ? 'datasets' order by s.id desc limit 1))::text
              from app.batches b left join app.runs r on r.batch_id = b.id and r.revision = b.revision where b.id = $1
            """, r => r.GetString(0), ct, batchId)).FirstOrDefault() ?? throw ApiException.NotFound());
        if (json.GetProperty("run").ValueKind == JsonValueKind.Null) return null;
        var questions = json.GetProperty("questions").EnumerateArray().Select(q => new OpenQuestion(q.GetProperty("id").GetGuid(), q.GetProperty("body"))).ToList();
        var summary = DataSummary.Of(questions, json.GetProperty("profile") is { ValueKind: JsonValueKind.Object } p ? p : null, out var withheld);
        var round = summary is null || OldForm ? null : Columns.For(summary);
        if (round is not null) withheld.AddRange(round.Notes);
        return new Open(json.GetProperty("run").GetGuid(), round is { Asked.Count: 0 } ? null : summary, round, withheld);
    }, ct);

    // ---------- For the person ----------
    public static IEnumerable<SuggestionView> Items(SuggestionReply reply, DataSummary summary)
    {
        var (questions, facts) = (summary.Questions.ToDictionary(q => q.Id), summary.Facts.ToDictionary(f => f.Id));
        // One right fact is enough to pass the check. The person sees only the right ones, so a fact about another column never looks like a reason.
        string[] Shown(string[] evidence, string[]? about = null) => [.. evidence.Distinct().Select(e => facts[e]).Where(f => about is null || f.About.Any(about.Contains)).Select(f => f.Shown)];
        // The model knows a column only as c2. The person knows it by its name in the file.
        var columns = summary.Questions.Where(q => q.Kind == "column").SelectMany(q => DataSummary.Choices(q.Behind[0]).Select(c => (Key: (q.Dataset, c.Value), c.Label))).DistinctBy(c => c.Key).ToDictionary(c => c.Key, c => c.Label);
        // shortcut: with very long names the text stays as it was, because the worker refuses a longer one. Shorten the names if that happens.
        string Named(string dataset, string text) =>
            ColumnId.Replace(text, m => columns.TryGetValue((dataset, m.Value), out var name) ? $"“{name}”" : m.Value) is { Length: <= SuggestionCheck.MostText } named ? named : text;
        foreach (var a in reply.Answers)
        {
            var q = questions[a.Question];
            var labels = DataSummary.Choices(q.Behind[0]).ToDictionary(c => c.Value, c => c.Label);
            JsonNode decision = q.Kind == "date" ? new JsonObject { ["formats"] = new JsonArray([.. a.Choices.Select(c => (JsonNode)c)]) } : new JsonObject { ["choice"] = a.Choices[0] };
            yield return new("answer", q.Dataset, q.Field, [.. a.Choices.Select(c => labels[c])], [], DataSummary.Named(a.Operation), null, Named(q.Dataset, a.Reason), a.Confidence > 0 ? a.Confidence : null, Shown(a.Evidence, SuggestionCheck.AboutChoice(q, a)), q.Whole ? [new(q.Behind[0].Id, decision)] : [], [],
                Alike: [.. summary.Alike(q, a.Choices[0]).Select(c => labels[c])], Check: q.Kind == "column" ? Columns.Doubt(summary, q, a.Choices[0]) : null);
        }
        foreach (var m in reply.Meanings)
        {
            var q = questions[m.Question];
            // The model knows only what Verity read. Here it becomes the values of the file again.
            var means = m.Values.SelectMany(v => q.Values[v.Value].Select(own => (own, v.Means))).ToDictionary(v => v.own, v => v.Means);
            var (uses, used) = (new List<SuggestionUse>(), new HashSet<string>());
            foreach (var behind in q.Behind)
            {
                var found = behind.Body.GetProperty("found").EnumerateArray().Select(f => f.GetProperty("value").GetString()!).ToList();
                if (!found.All(means.ContainsKey)) continue; // it would also decide about a value the model never saw or explained
                uses.Add(new(behind.Id, new JsonObject { ["map"] = new JsonObject(found.Select(v => KeyValuePair.Create(v, (JsonNode?)means[v]))) }));
                used.UnionWith(found);
            }
            yield return new("meaning", q.Dataset, q.Field, [], [.. means.Select(v => new ValueMeaning(v.Key, v.Value))], DataSummary.Named(m.Operation), Named(q.Dataset, m.Ask), Named(q.Dataset, m.Reason), m.Confidence, Shown(m.Evidence, [$"{q.Dataset}.{q.Field}"]), [.. uses], [.. means.Keys.Where(v => !used.Contains(v))]);
        }
        foreach (var u in reply.Unclear)
        {
            var q = questions[u.Question];
            yield return new("unclear", q.Dataset, q.Field, [], [], null, Named(q.Dataset, u.Ask), Named(q.Dataset, u.Reason), null, [], [], []);
        }
        foreach (var w in reply.Warnings)
        {
            var about = facts[w.Evidence[0]].About[0].Split('.');
            yield return new("warning", about[0], Datasets.Find(about[0])!.Columns.Contains(about[1]) ? about[1] : "", [], [], null, null, Named(about[0], w.Reason), null, Shown(w.Evidence), [], [], DataSummary.Named(w.Kind));
        }
    }

    // ---------- For the plan ----------
    /// <summary>
    /// The same as the worker needs it: a real question and measurements in words, in place of numbers that only this summary explains. The worker checks each entry again, and
    /// writes it into the plan beside what the person answered (questions.suggested in the worker). Both sides are tested against worker/tests/proposal.json.
    /// </summary>
    public static PlanProposal Proposal(SuggestionReply reply, DataSummary summary)
    {
        var bodies = summary.Questions.SelectMany(q => q.Behind).DistinctBy(b => b.Id).ToDictionary(b => b.Id, b => b.Body);
        var items = Items(reply, summary).ToList();
        return new([.. bodies.Keys],
            [.. items.SelectMany(i => i.Uses.Select(u => new ProposedAnswer(u.Question, i.Operation!, u.Decision, AnswerReader.Describe(bodies[u.Question], JsonSerializer.SerializeToElement(u.Decision)), i.Check ?? i.Reason, i.Confidence ?? 0, i.Evidence, i.Alike ?? [])))],
            [.. items.Where(i => i.Kind is "unclear" or "warning").Select(i => new ProposedNote(i.Kind, i.Dataset, i.Field, i.Ask ?? i.Warning!, i.Reason, i.Evidence))]);
    }

    [GeneratedRegex(@"\bc[0-9]+\b")] private static partial Regex ColumnId { get; }

    internal static string ReadPrompt(string version)
    {
        using var file = typeof(SuggestionService).Assembly.GetManifestResourceStream($"{version}.md")!;
        return new StreamReader(file).ReadToEnd();
    }
}
