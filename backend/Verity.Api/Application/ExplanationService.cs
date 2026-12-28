using System.Text.Json;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary>
/// Why rows were set aside, what was changed and what can be done, from what the worker saved. It needs no AI and changes nothing.
/// If AI is on, a person may ask for the same facts in plainer words. Those are checked, shown beside the facts, and kept nowhere.
/// </summary>
public sealed class ExplanationService(TenantDb db, IAiGateway ai, ILogger<ExplanationService> log)
{
    public const string PromptVersion = "explanations-2"; // the name of the file in Prompts. A changed prompt gets a new file and a new name
    public static readonly string Prompt = SuggestionService.ReadPrompt(PromptVersion);

    public async Task<ExplanationsView> GetAsync(Guid user, Guid batchId, CancellationToken ct)
    {
        var (run, about) = await ReadAsync(user, batchId, ct);
        return new(run, ai.IsAvailable, Shown(about));
    }

    /// <summary>One call, and one more only if the reply broke a rule. Whatever goes wrong, Verity's own explanations are in the answer.</summary>
    public async Task<ExplanationsView> AskAsync(Guid user, Guid batchId, Guid runId, CancellationToken ct)
    {
        var (run, about) = await ReadAsync(user, batchId, ct);
        if (!ai.IsAvailable) throw ApiException.Conflict("ai_unavailable", "Explanations by AI aren’t available. Verity’s own are complete.");
        if (run != runId) throw ApiException.Conflict("stale", "The batch has changed since you opened it. Reload the page to see the latest version.");
        if (about.Facts.Count == 0) throw ApiException.Conflict("nothing_to_explain", "There is no result to explain yet.");
        if (about.Sent.Count == 0) throw ApiException.Conflict("nothing_to_explain", "Everything here is about a few rows only, so it isn’t sent to an AI model. Verity’s own explanations are complete.");

        var id = Guid.NewGuid();
        IReadOnlyList<string>? problems = null;
        ExplanationsView view = new(run, true, Shown(about), Failure: "invalid_response");
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var result = await ai.AskAsync<ExplanationReply>(user, new(AiPurpose.Explanation, batchId, id, PromptVersion, Prompt, AiInput.Of(about, problems)), ct);
            if (result.Failure is { } f and not AiFailure.InvalidResponse) return view with { Failure = DataSummary.Named(f) };
            problems = result.Value is { } value ? ExplanationCheck.Problems(value, about) : [ExplanationCheck.NoStructure];
            if (problems.Count == 0)
            {
                var (provider, model) = await db.RunAsync(user, async c => (await c.QueryAsync("select provider, model from app.ai_calls where id = $1", r => (r.GetString(0), r.GetString(1)), ct, result.CallId!.Value))[0], ct);
                return view with { Failure = null, Words = [.. result.Value!.Parts.Select(p => new ExplainedWords(p.Text, p.Facts))], Provider = provider, Model = model };
            }
            log.LogWarning("Explanation {Id}, attempt {Attempt}, was refused: {Problems}", id, attempt, string.Join(" ", problems)); // Verity's own words
        }
        return view;
    }

    private static ExplainedView[] Shown(Explanations about) => [.. about.Facts.Select(f => new ExplainedView(f.Id, DataSummary.Named(f.Kind), f.Says, f.Help, DataSummary.Named(f.Need), f.Source))];

    private Task<(Guid? Run, Explanations About)> ReadAsync(Guid user, Guid batchId, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var json = JsonElement.Parse((await c.QueryAsync(
            """
            select jsonb_build_object('run', r.id, 'plan', (select p.plan || jsonb_build_object('warnings', p.facts -> 'warnings') from app.plans p where p.run_id = r.id and p.version = r.plan_version),
                'manifest', (select o.manifest from app.outputs o where o.run_id = r.id and o.plan_version = r.plan_version order by o.created_at desc limit 1),
                'failed', coalesce((select s.detail -> 'checks' from app.run_steps s where s.run_id = r.id and s.detail ->> 'passed' = 'false' and jsonb_typeof(s.detail -> 'checks') = 'array' order by s.id desc limit 1), '[]'),
                'asked', coalesce((select jsonb_agg(distinct (q.body ->> 'dataset') || '.' || (q.body ->> 'column')) from app.questions q where q.run_id = r.id and q.retired_at is null), '[]'))::text
              from app.batches b left join app.runs r on r.batch_id = b.id and r.revision = b.revision where b.id = $1
            """, r => r.GetString(0), ct, batchId)).FirstOrDefault() ?? throw ApiException.NotFound());
        JsonElement? Object(string name) => json.GetProperty(name) is { ValueKind: JsonValueKind.Object } o ? o : null;
        var failed = json.GetProperty("failed").EnumerateArray().Where(f => !f.GetProperty("passed").GetBoolean()).Select(f => (f.GetProperty("check").GetString()!, f.TryGetProperty("unexpected", out var n) ? n.GetInt64() : 0));
        return (json.GetProperty("run") is { ValueKind: JsonValueKind.String } run ? run.GetGuid() : (Guid?)null,
            Explanations.Of(Object("plan"), Object("manifest"), failed, json.GetProperty("asked").EnumerateArray().Select(a => a.GetString()!).ToHashSet()));
    }, ct);
}
