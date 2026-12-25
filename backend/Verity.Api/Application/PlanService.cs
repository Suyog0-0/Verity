using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary>
/// Questions, answers and the two approvals: of a cleaning plan, and of the result it gave. The rules live in the database (app.answer_question,
/// app.submit_answers, app.decide_plan and app.decide_output), so they hold whatever this class or a client sends, and the worker's own functions check the approval once more.
/// </summary>
public sealed class PlanService(TenantDb db)
{
    public Task<PlanView> GetAsync(Guid user, Guid batchId, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var json = (await c.QueryAsync(
            """
            select jsonb_build_object('runId', r.id, 'status', r.status, 'canDecide', exists (select 1 from app.approvers where user_id = $2),
              'canAnswer', coalesce(r.status in ('awaiting_answers', 'awaiting_approval', 'queued') and b.status = 'ready_for_processing', false),
              'questions', coalesce((select jsonb_agg(jsonb_build_object('id', q.id, 'key', q.key, 'required', q.required, 'body', q.body,
                  'answers', coalesce((select jsonb_agg(jsonb_build_object('version', a.version, 'decision', a.decision, 'typed', a.typed, 'answeredAt', a.answered_at) order by a.version desc)
                                         from app.answers a where a.question_id = q.id), '[]')) order by q.created_at, q.position) from app.questions q where q.run_id = r.id and q.retired_at is null), '[]'),
              'versions', coalesce((select jsonb_agg(jsonb_build_object('version', p.version, 'hash', p.hash, 'origin', p.origin, 'createdAt', p.created_at,
                  'plan', case when p.version = r.plan_version then p.plan end, 'facts', case when p.version = r.plan_version then p.facts end,
                  'decision', (select jsonb_build_object('id', v.id, 'decision', v.decision, 'comment', v.comment, 'decidedAt', v.decided_at, 'invalidatedAt', v.invalidated_at, 'invalidatedBy', v.invalidated_by)
                                 from app.approvals v where v.run_id = r.id and v.stage = 'plan' and v.plan_version = p.version)) order by p.version desc) from app.plans p where p.run_id = r.id), '[]'),
              'outputs', coalesce((select jsonb_agg(jsonb_build_object('planVersion', o.plan_version, 'hash', o.hash, 'createdAt', o.created_at,
                  'manifest', case when o.plan_version = r.plan_version then o.manifest end,
                  'decision', (select jsonb_build_object('id', v.id, 'decision', v.decision, 'comment', v.comment, 'decidedAt', v.decided_at, 'invalidatedAt', v.invalidated_at, 'invalidatedBy', v.invalidated_by)
                                 from app.approvals v where v.run_id = r.id and v.stage = 'output' and v.output_hash = o.hash)) order by o.plan_version desc) from app.outputs o where o.run_id = r.id), '[]'))::text
              from app.batches b left join app.runs r on r.batch_id = b.id and r.revision = b.revision where b.id = $1
            """, r => r.GetString(0), ct, batchId, user)).FirstOrDefault() ?? throw ApiException.NotFound();
        var view = JsonSerializer.Deserialize<PlanView>(json, JsonSerializerOptions.Web)!;
        return view with
        {
            Plan = view.Versions.FirstOrDefault(v => v.Plan is not null),
            Versions = [.. view.Versions.Select(v => v with { Plan = null, Facts = null })],
            Questions = [.. view.Questions.Select(q => q with { Answers = [.. q.Answers.Select(a => a with { Says = AnswerReader.Describe(q.Body, a.Decision) })] })],
        };
    }, ct);

    /// <summary>What a typed answer would do. Nothing is saved, so the person can check it first.</summary>
    public async Task<AnswerReading> ReadAsync(Guid user, Guid batchId, Guid questionId, string? text, CancellationToken ct) =>
        AnswerReader.Read(await QuestionAsync(user, batchId, questionId, ct), text);

    /// <param name="typed">When given, it is read again here and has to mean exactly the decision that was confirmed.</param>
    public async Task<PlanView> AnswerAsync(Guid user, Guid batchId, Guid questionId, JsonNode? decision, string? typed, CancellationToken ct)
    {
        if (decision is null || decision.ToJsonString().Length > 10_000) throw ApiException.Invalid("invalid_answer", "Choose one of the answers.");
        if (string.IsNullOrWhiteSpace(typed)) typed = null;
        if (typed is not null)
        {
            var reading = await ReadAsync(user, batchId, questionId, typed, ct);
            if (!JsonNode.DeepEquals(reading.Decision, decision)) throw ApiException.Invalid("unclear_answer", reading.Decision is null ? reading.Says : "That isn't what your answer says. Check it again.");
        }
        await RunAsync(user, "select app.answer_question($1, $2, $3, $4)", ct, batchId, questionId,
            new NpgsqlParameter { Value = decision.ToJsonString(), NpgsqlDbType = NpgsqlDbType.Jsonb }, new NpgsqlParameter { Value = (object?)typed ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        return await GetAsync(user, batchId, ct);
    }

    public async Task<PlanView> SubmitAsync(Guid user, Guid batchId, Guid runId, CancellationToken ct)
    {
        await RunAsync(user, "select app.submit_answers($1, $2)", ct, batchId, runId);
        return await GetAsync(user, batchId, ct);
    }

    public Task<PlanView> DecideAsync(Guid user, Guid batchId, Guid runId, int version, string? hash, string? decision, string? comment, CancellationToken ct) =>
        DecideAsync(user, batchId, "plan", decision, comment, note => RunAsync(user, "select app.decide_plan($1, $2, $3, $4, $5, $6)", ct, batchId, runId, version, hash ?? "", decision, note), ct);

    public Task<PlanView> DecideOutputAsync(Guid user, Guid batchId, Guid runId, string? hash, string? decision, string? comment, CancellationToken ct) =>
        DecideAsync(user, batchId, "result", decision, comment, note => RunAsync(user, "select app.decide_output($1, $2, $3, $4, $5)", ct, batchId, runId, hash ?? "", decision, note), ct);

    private async Task<PlanView> DecideAsync(Guid user, Guid batchId, string what, string? decision, string? comment, Func<string, Task> save, CancellationToken ct)
    {
        comment = comment?.Trim();
        if (decision is not ("approved" or "rejected" or "revision_requested")) throw ApiException.Invalid("invalid_decision", "Choose approved, rejected or revision_requested.");
        if (decision != "approved" && string.IsNullOrEmpty(comment)) throw ApiException.Invalid("comment_required", decision == "rejected" ? $"Say why you're rejecting this {what}." : "Say what should change.");
        if (comment?.Contains('\0') == true) throw ApiException.Invalid("invalid_comment", "The comment contains a character that can't be stored.");
        if (comment?.Length > ReviewService.CommentLimit) throw ApiException.Invalid("comment_too_long", $"Keep the comment under {ReviewService.CommentLimit} characters.");
        await save(comment ?? "");
        return await GetAsync(user, batchId, ct);
    }

    private Task<JsonElement> QuestionAsync(Guid user, Guid batchId, Guid questionId, CancellationToken ct) => db.RunAsync(user, async c => JsonElement.Parse((await c.QueryAsync(
        "select q.body::text from app.questions q join app.runs r on r.id = q.run_id where q.id = $1 and r.batch_id = $2", r => r.GetString(0), ct, questionId, batchId))
        .FirstOrDefault() ?? throw ApiException.NotFound()), ct);

    private async Task RunAsync(Guid user, string sql, CancellationToken ct, params object?[] args)
    {
        var answer = await db.RunAsync(user, async c => (await c.QueryAsync(sql, r => r.GetString(0), ct, args)).Single(), ct);
        if (answer != "ok") throw answer switch
        {
            "not_approver" => new ApiException(403, answer, "Your account isn't on the list of people who can approve or reject this."),
            "invalid_answer" => ApiException.Invalid(answer, "That isn't one of the answers this question offers."),
            "unanswered" => ApiException.Conflict(answer, "Answer every required question first."),
            "too_late" => ApiException.Conflict(answer, "Verity is already working with your answers. Wait for this step to end."),
            "already_decided" => ApiException.Conflict(answer, "This version already has a decision. Reload the page to see it."),
            "not_ready" => ApiException.Conflict(answer, "Nothing here is waiting for that decision."),
            "nothing_to_change" => ApiException.Conflict(answer, "No question was asked for this batch, so no answer can change it. Reject it, or revise the batch."),
            "stale" => ApiException.Conflict(answer, "The batch, its plan or its result has changed since you opened it. Reload the page to see the latest version."),
            _ => ApiException.NotFound(),
        };
    }
}
