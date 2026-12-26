using System.Globalization;
using System.Text.Json;
using Npgsql;
using Verity.Api.Domain;
using Verity.Api.Infrastructure;

namespace Verity.Api.Application;

/// <summary>
/// What the workers, the website and people did, and where everything is now. Read only. There is no separate activity log:
/// every entry comes from the row the work itself wrote in the same transaction, so the two can't disagree and nothing is lost
/// when a program restarts or a wake-up call is missed.
/// </summary>
public sealed class ActivityService(TenantDb db)
{
    public const int PageSize = 25;
    /// <summary>Workers report every minute while they wait, so three missed reports mean that this one is not connected now.</summary>
    private const string Recently = "interval '3 minutes'";
    /// <summary>The owner's retained test batch, which app.claim_run() skips for good.</summary>
    private static readonly Guid KeptTestBatch = Guid.Parse("7e57e3a1-0000-4000-8000-000000000003");

    public sealed record Filter(Guid? Batch = null, string? Worker = null, string? Type = null, string? Status = null, DateTimeOffset? From = null, DateTimeOffset? To = null, string? Before = null);

    // ---------- The record ----------

    /// <summary>
    /// Every entry of the signed-in user (row-level security limits each part). The start of the key says which table it came from,
    /// and its letter puts entries of the same moment in the order they caused each other: an approval, then the load it asked for, then its email.
    /// A new kind of event, such as a model call, only needs another part here: the website shows a type it doesn't know by its name.
    /// </summary>
    private const string Entries =
        """
        select created_at as at, 'a-batch:' || id as key, id as batch_id, null::uuid as email_id, null::text as worker, 'batch_created' as type, 'completed' as status,
               null::timestamptz as started_at, null::int as attempt, null::text as message, null::jsonb as detail
          from app.batches
        union all
        select created_at, 'b-event:' || lpad(id::text, 19, '0'), batch_id, case when type = 'notification_requeued' then (payload ->> 'notificationId')::uuid end, null,
               case type when 'batch_ready' then 'batch_finished' when 'batch_revised' then 'batch_reopened' when 'notification_requeued' then 'email_requeued' else type end,
               'completed', null, null, case when type in ('batch_held', 'batch_released') then payload ->> 'reason' end, jsonb_build_object('revision', revision, 'dataset', payload ->> 'dataset')
          from app.events
        union all
        select coalesce(validated_at, created_at), 'c-upload:' || id, batch_id, null, null, 'upload_rejected', 'failed', null, null, reject_reason,
               jsonb_build_object('revision', revision, 'dataset', dataset)
          from app.uploads where status = 'invalid'
        union all
        select s.started_at, 'd-start:' || lpad(s.id::text, 19, '0'), r.batch_id, null, 'prepare', 'prepare_started', 'completed', null, s.attempt, null, jsonb_build_object('revision', r.revision)
          from app.runs r join app.run_steps s on s.run_id = r.id where s.status = 'verifying_inputs'
        union all
        select coalesce(s.finished_at, s.started_at), 'e-step:' || lpad(s.id::text, 19, '0'), r.batch_id, null, 'prepare', 'prepare_stage',
               case when s.finished_at is null then case when r.lease_until > now() then 'running' else 'interrupted' end
                    when r.finished_at = s.finished_at and r.status in ('failed', 'blocked') then r.status
                    when r.finished_at = s.finished_at and r.status = 'superseded' then 'cancelled'
                    when s.detail ? 'stopped' then 'interrupted' else 'completed' end,
               s.started_at, s.attempt, null, jsonb_build_object('revision', r.revision, 'stage', s.status)
          from app.runs r join app.run_steps s on s.run_id = r.id
        union all
        select min(q.created_at), 'f-ask:' || q.run_id, r.batch_id, null, 'prepare', 'questions_asked', 'completed', null, null, null,
               jsonb_build_object('revision', r.revision, 'count', count(*)) from app.questions q join app.runs r on r.id = q.run_id group by q.run_id, r.batch_id, r.revision
        union all  -- which column, never which value or answer
        select a.answered_at, 'e-answer:' || lpad(a.id::text, 19, '0'), r.batch_id, null, null, case when a.version = 1 then 'question_answered' else 'answer_changed' end, 'completed', null, null, null,
               jsonb_build_object('revision', r.revision, 'dataset', q.body ->> 'dataset', 'column', q.body ->> 'column')
          from app.answers a join app.questions q on q.id = a.question_id join app.runs r on r.id = q.run_id
        union all
        select p.created_at, 'f-plan:' || p.id, r.batch_id, null, 'prepare', case when p.version = 1 then 'plan_proposed' else 'plan_revised' end, 'completed', null, null, null,
               jsonb_build_object('revision', r.revision, 'version', p.version, 'origin', p.origin) from app.plans p join app.runs r on r.id = p.run_id
        union all
        select o.created_at, 'f-output:' || o.id, r.batch_id, null, 'prepare', 'output_ready', 'completed', null, null, null, jsonb_build_object('revision', r.revision, 'version', o.plan_version)
          from app.outputs o join app.runs r on r.id = o.run_id
        union all
        select decided_at, 'g-approval:' || id, batch_id, null, null, stage || '_' || decision, 'completed', null, null, null, jsonb_build_object('revision', revision, 'version', plan_version) from app.approvals
        union all
        select invalidated_at, 'e-withdrawn:' || id, batch_id, null, null, 'approval_withdrawn', 'cancelled', null, null, null,
               jsonb_build_object('revision', revision, 'version', plan_version, 'reason', invalidated_by, 'stage', stage) from app.approvals where invalidated_at is not null
        union all
        select finished_at, 'f-run:' || id, batch_id, null, 'prepare', 'prepare_finished',
               case status when 'ready_for_review' then 'completed' when 'superseded' then 'cancelled' else status end, started_at, attempt - tries_from, outcome_message,
               jsonb_build_object('revision', revision)
          from app.runs where finished_at is not null and status not in ('plan_rejected', 'output_rejected')  -- the decision itself says that
        union all
        select decided_at, 'g-review:' || id, batch_id, null, null, 'review_' || decision, 'completed', null, null, null, jsonb_build_object('revision', revision) from app.reviews
        union all
        select created_at, 'h-loadreq:' || id, batch_id, null, null, 'load_requested', 'completed', null, null, null, null from app.loads
        union all
        select started_at, 'i-loadstart:' || id, batch_id, null, 'load', 'load_started', 'completed', null, null, null, null from app.loads where started_at is not null
        union all
        select finished_at, 'j-load:' || id, batch_id, null, 'load', 'load_finished',
               case status when 'loaded' then 'completed' when 'superseded' then 'cancelled' else 'failed' end, started_at, attempt, outcome_message,
               jsonb_build_object('rows', (select sum((n.value ->> 'added')::int) from jsonb_each(counts) n))
          from app.loads where finished_at is not null
        union all
        select created_at, 'k-mail:' || id, batch_id, id, 'email', 'email_queued', 'completed', null, null, null, jsonb_build_object('subject', app.email_subject(event_type, payload))
          from app.email_outbox
        union all
        select coalesce(a.finished_at, a.started_at), 'l-try:' || lpad(a.id::text, 19, '0'), o.batch_id, o.id, 'email', 'email_attempt',
               case when a.finished_at is null then case when o.lock_until > now() then 'running' else 'interrupted' end when a.result = 'accepted' then 'completed' else a.result end,
               a.started_at, a.attempt, a.error, jsonb_build_object('subject', app.email_subject(o.event_type, o.payload))
          from app.email_attempts a join app.email_outbox o on o.id = a.email_id
        union all  -- sent before tries were recorded one by one
        select o.sent_at, 'm-sent:' || o.id, o.batch_id, o.id, 'email', 'email_sent', 'completed', null, o.attempts, null, jsonb_build_object('subject', app.email_subject(o.event_type, o.payload))
          from app.email_outbox o where o.sent_at is not null and not exists (select 1 from app.email_attempts a where a.email_id = o.id and a.result = 'accepted')
        union all
        select dead_at, 'n-dead:' || id, batch_id, id, 'email', 'email_gave_up', 'failed', null, attempts, last_error, jsonb_build_object('subject', app.email_subject(event_type, payload))
          from app.email_outbox where status = 'dead' and dead_at is not null
        """;

    public Task<ActivityPage> ListAsync(Guid user, Filter filter, CancellationToken ct)
    {
        var before = ReadCursor(filter.Before); // before a connection is taken
        return db.RunAsync(user, c => PageAsync(c, filter, before, null, PageSize, ct), ct);
    }

    /// <summary>The stages of a preparation and single answers are left out unless a batch or that type was asked for: there are so many per batch that they would hide the rest.</summary>
    private static async Task<ActivityPage> PageAsync(NpgsqlConnection c, Filter f, (DateTime At, string Key)? before, Guid? email, int size, CancellationToken ct)
    {
        var rows = await c.QueryAsync(
            $"""
            select key, at, started_at, batch_id, email_id, worker, type, status, attempt, message, jsonb_strip_nulls(detail) from ({Entries}) e
             where ($1::uuid is null or batch_id = $1) and ($2::uuid is null or email_id = $2) and ($3::text is null or worker = $3)
               and case when $4::text is null then $1::uuid is not null or type not in ('prepare_stage', 'question_answered', 'answer_changed') else type = $4 end
               and ($5::text is null or status = $5) and ($6::timestamptz is null or at >= $6) and ($7::timestamptz is null or at < $7)
               and ($8::timestamptz is null or (at, key collate "C") < ($8, $9::text collate "C"))
             order by at desc, key collate "C" desc limit $10
            """,
            r =>
            {
                var (type, message) = (r.GetString(6), Text(r, 9));
                return new ActivityEntry(r.GetString(0), r.GetDateTime(1), Date(r, 2), r.GetGuid(3), r.IsDBNull(4) ? null : r.GetGuid(4), Text(r, 5), type, r.GetString(7),
                    r.IsDBNull(8) ? null : r.GetInt32(8), message is not null && type.StartsWith("email_", StringComparison.Ordinal) ? EmailFailure.Explain(message).Reason : message,
                    r.IsDBNull(10) ? null : JsonElement.Parse(r.GetString(10)));
            },
            ct, f.Batch, email, f.Worker, f.Type, f.Status, f.From?.UtcDateTime, f.To?.UtcDateTime, before?.At, before?.Key, size + 1);
        var more = rows.Count > size;
        if (more) rows.RemoveAt(size);
        return new ActivityPage(rows, more ? $"{rows[^1].At:O}~{rows[^1].Key}" : null);
    }

    private static (DateTime, string)? ReadCursor(string? before)
    {
        if (string.IsNullOrEmpty(before)) return null;
        var parts = before.Split('~', 2);
        return parts.Length == 2 && DateTime.TryParseExact(parts[0], "O", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)
            ? (at, parts[1]) : throw ApiException.Invalid("bad_cursor", "That place in the list isn't valid. Start again from the newest entries.");
    }

    // ---------- Now ----------

    private sealed record Run(Guid Id, string Status, int Attempt, DateTime CreatedAt, DateTime? StartedAt, DateTime? FinishedAt, DateTime? Lease, bool Held, string? Message);
    private sealed record Load(string Status, int Attempt, DateTime CreatedAt, DateTime? StartedAt, DateTime? FinishedAt, DateTime? Lease, bool Held, string? Message);
    private sealed record Job(Guid Batch, string Status, int Revision, DateTime CreatedAt, DateTime? SealedAt, Run? Run, string? Decision, DateTime? DecidedAt, Load? Load, DateTime? StepAt, DateTime? HeldAt, string? HeldReason);

    /// <summary>A batch with the run, decision and newest load of its current revision.</summary>
    private static Task<List<Job>> JobsAsync(NpgsqlConnection c, string where, CancellationToken ct, params object?[] args) => c.QueryAsync(
        $"""
        select b.id, b.status, b.revision, b.created_at, b.sealed_at, v.decision, v.decided_at,
               r.id, r.status, r.attempt - r.tries_from, r.created_at, r.started_at, r.finished_at, r.lease_until, coalesce(r.lease_until > now(), false), r.outcome_message,
               l.status, l.attempt, l.created_at, l.started_at, l.finished_at, l.lease_until, coalesce(l.lease_until > now(), false), l.outcome_message,
               greatest((select max(coalesce(s.finished_at, s.started_at)) from app.run_steps s where s.run_id = r.id),
                        (select max(a.decided_at) from app.approvals a where a.run_id = r.id),
                        (select max(a.answered_at) from app.answers a join app.questions q on q.id = a.question_id where q.run_id = r.id)),
               b.held_at, b.held_reason
          from app.batches b
          left join app.runs r on r.batch_id = b.id and r.revision = b.revision
          left join app.reviews v on v.run_id = r.id
          left join lateral (select x.status, x.attempt, x.created_at, x.started_at, x.finished_at, x.lease_until, x.outcome_message
                               from app.loads x where x.owner_id = b.owner_id and x.batch_id = b.id and x.review_id = v.id order by x.created_at desc limit 1) l on true
         where {where}
        """,
        r => new Job(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetDateTime(3), Date(r, 4),
            r.IsDBNull(7) ? null : new Run(r.GetGuid(7), r.GetString(8), r.GetInt32(9), r.GetDateTime(10), Date(r, 11), Date(r, 12), Date(r, 13), r.GetBoolean(14), Text(r, 15)),
            Text(r, 5), Date(r, 6),
            r.IsDBNull(16) ? null : new Load(r.GetString(16), r.GetInt32(17), r.GetDateTime(18), Date(r, 19), Date(r, 20), Date(r, 21), r.GetBoolean(22), Text(r, 23)),
            Date(r, 24), Date(r, 25), Text(r, 26)), ct, args);

    /// <summary>Everything that isn't finished, the batches a worker is on or could take first. Batches still collecting files are on the Batches page.</summary>
    public Task<ActivityOverview> OverviewAsync(Guid user, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var workers = await c.QueryAsync(
            $"""
            select name, case when busy then 'running' when seen_at > now() - {Recently} then 'idle' when seen_at is not null then 'offline' else 'unknown' end, started_at, seen_at
              from app.worker_status()
            """,
            r => new WorkerView(r.GetString(0), r.GetString(1), Date(r, 2), Date(r, 3)), ct);
        var jobs = await JobsAsync(c, "b.status = 'ready_for_processing' and v.decision is distinct from 'rejected' and b.id <> $1 order by b.updated_at desc limit 50", ct, KeptTestBatch);
        string[] order = ["running", "retry_scheduled", "failed", "blocked", "waiting_person", "waiting_worker"];
        var tasks = jobs.Select(Now).Where(t => order.Contains(t.State)).OrderBy(t => Array.IndexOf(order, t.State)).ToArray();
        return new ActivityOverview(workers, tasks, await EmailCountsAsync(c, null, ct));
    }, ct);

    public Task<BatchActivity> BatchAsync(Guid user, Guid batch, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var job = (await JobsAsync(c, "b.id = $1", ct, batch)).FirstOrDefault() ?? throw ApiException.NotFound();
        // Without the tries that were cut off, except the newest. Those are in the history.
        var steps = job.Run is null ? [] : await c.QueryAsync(
            """
            select status, started_at, finished_at, extract(epoch from coalesce(finished_at, now()) - started_at)::float8 from app.run_steps s
             where run_id = $1 and (not coalesce(detail ? 'stopped', false) or id = (select max(id) from app.run_steps where run_id = $1)) order by id
            """,
            r => new Step(r.GetString(0), r.GetDateTime(1), Date(r, 2), r.GetDouble(3)), ct, job.Run.Id);
        var person = job.Run is null ? new Person(false, null, null, null, null, null, null) : (await c.QueryAsync(
            """
            select exists (select 1 from app.questions where run_id = $1), (select min(created_at) from app.questions where run_id = $1),
                   (select max(a.answered_at) from app.answers a join app.questions q on q.id = a.question_id where q.run_id = $1),
                   (select max(created_at) from app.plans where run_id = $1),
                   (select max(decided_at) from app.approvals where run_id = $1 and stage = 'plan' and decision = 'approved' and invalidated_at is null),
                   (select max(created_at) from app.outputs where run_id = $1),
                   (select max(decided_at) from app.approvals where run_id = $1 and stage = 'output' and decision = 'approved' and invalidated_at is null)
            """,
            r => new Person(r.GetBoolean(0), Date(r, 1), Date(r, 2), Date(r, 3), Date(r, 4), Date(r, 5), Date(r, 6)), ct, job.Run.Id)).Single();
        return new BatchActivity(Now(job), Stages(job, steps, person), await EmailCountsAsync(c, batch, ct), await PageAsync(c, new Filter(batch), null, null, PageSize, ct));
    }, ct);

    private static TaskView Now(Job j)
    {
        TaskView View(string? worker, string stage, string state, DateTime? since, int attempt = 0, DateTime? retryAt = null, DateTime? last = null, string? message = null) =>
            new(j.Batch, j.Revision, worker, stage, state, since, attempt, retryAt, last, message);

        if (j.Batch == KeptTestBatch) return View(null, "prepare", "cancelled", j.SealedAt, message: "This test batch is kept as it is and is never prepared.");
        if (j.HeldAt is not null) return View(null, "files", "on_hold", j.HeldAt, message: j.HeldReason);
        if (j.Status == "collecting") return View(null, "files", "waiting_person", j.CreatedAt);
        if (j.Run is not { } run) return View("prepare", "prepare", "waiting_worker", j.SealedAt);
        if (run.Status == "queued") return run is { Attempt: > 0, Held: true } // while queued, the lease is when the next try may start
            ? View("prepare", "prepare", "retry_scheduled", run.CreatedAt, run.Attempt, run.Lease, message: run.Message)
            : View("prepare", "prepare", "waiting_worker", j.StepAt ?? run.CreatedAt, run.Attempt, message: run.Message);
        if (PersonStage(run.Status) is { } turn) return run.FinishedAt is null ? View(null, turn, "waiting_person", j.StepAt) : View(null, turn, "cancelled", run.FinishedAt, message: run.Message);
        if (run.FinishedAt is null) return run.Held
            ? View("prepare", run.Status, "running", j.StepAt, run.Attempt, last: run.Lease - TimeSpan.FromMinutes(20)) // each renewal of the claim is a sign of life
            : View("prepare", run.Status, "waiting_worker", j.StepAt, run.Attempt, message: "The worker stopped during this stage. The next one starts it again.");
        if (run.Status != "ready_for_review") return View(null, "prepare", run.Status == "superseded" ? "cancelled" : run.Status, run.FinishedAt, run.Attempt, message: run.Message);

        if (j.Decision is null) return View(null, "review", "waiting_person", run.FinishedAt);
        if (j.Decision == "rejected") return View(null, "review", "cancelled", j.DecidedAt);
        if (j.Load is not { } load) return View("load", "load", "waiting_worker", j.DecidedAt);
        return load.Status switch
        {
            "loaded" => View(null, "load", "completed", load.FinishedAt, load.Attempt),
            "failed" => View(null, "load", "failed", load.FinishedAt, load.Attempt, message: load.Message),
            "superseded" => View(null, "load", "cancelled", load.FinishedAt, load.Attempt, message: load.Message),
            "loading" when load.Held => View("load", "load", "running", load.StartedAt, load.Attempt, last: load.Lease - TimeSpan.FromMinutes(20)),
            "queued" when load is { Attempt: > 0, Held: true } => View("load", "load", "retry_scheduled", load.CreatedAt, load.Attempt, load.Lease, message: load.Message),
            _ => View("load", "load", "waiting_worker", load.CreatedAt, load.Attempt,
                message: load.Status == "loading" ? "The worker stopped while loading. Nothing was loaded, and the next one starts again." : load.Message),
        };
    }

    /// <summary>The stage at which a person is asked, or said no.</summary>
    private static string? PersonStage(string? status) => status switch
    {
        "awaiting_answers" => "questions",
        "awaiting_approval" or "plan_rejected" => "approve",
        "awaiting_output_review" or "output_rejected" => "approve_output",
        _ => null,
    };

    private sealed record Step(string Status, DateTime StartedAt, DateTime? FinishedAt, double Seconds);
    /// <summary>What a person was asked during the preparation, and when they answered. An approval that was withdrawn doesn't count.</summary>
    private sealed record Person(bool Asked, DateTime? AskedAt, DateTime? AnsweredAt, DateTime? PlannedAt, DateTime? ApprovedAt, DateTime? CleanedAt, DateTime? OutputApprovedAt)
    {
        public (bool Done, DateTime? From, DateTime? To) At(string stage) => stage switch
        {
            "questions" => (Asked, AskedAt, AnsweredAt),
            "approve" => (ApprovedAt is not null, PlannedAt, ApprovedAt),
            _ => (OutputApprovedAt is not null, CleanedAt, OutputApprovedAt),
        };
    }

    /// <summary>The preparation stages in the order of the run's own state machine. Those without a worker's step are a person's.</summary>
    private static readonly (string Key, string[] Statuses)[] Preparation =
    [
        ("verify", ["verifying_inputs"]), ("profile", ["profiling"]), ("questions", []), ("plan", ["generating_rules", "plan_frozen"]), ("approve", []),
        ("clean", ["checking_approval", "executing"]),
        ("approve_output", []), ("check", ["checking_output", "validating_outputs"]), ("repair", ["repairing"]), ("save", ["storing"]),
    ];

    private static StageView[] Stages(Job j, List<Step> steps, Person person)
    {
        var now = Now(j);
        var stopped = now.State is "failed" or "blocked" or "cancelled";
        var here = PersonStage(j.Run?.Status) ?? j.Run?.Status switch
        {
            "queued" when person.OutputApprovedAt is not null => "check",
            "queued" when person.ApprovedAt is not null => "clean",
            "queued" when person.Asked => "plan",
            _ => steps.Count == 0 ? null : Preparation.First(p => p.Statuses.Contains(steps[^1].Status)).Key,
        };
        var current = Array.FindIndex(Preparation, p => p.Key == here);
        var prepared = j.Run?.Status == "ready_for_review";
        var ahead = stopped ? "not_reached" : "pending";

        var stages = new List<StageView> { new("files", null, now.Stage == "files" ? now.State : "completed", j.CreatedAt, j.SealedAt, null) };
        foreach (var (index, (key, statuses)) in Preparation.Index())
        {
            var mine = steps.Where(s => statuses.Contains(s.Status)).ToArray();
            var done = mine.Length > 0 || statuses.Length == 0 && person.At(key).Done;
            var state = prepared ? done ? "completed" : "not_needed"
                : j.Run is null ? index == 0 && now.State == "waiting_worker" ? now.State : ahead
                : index == current ? now.State // running, or whatever stopped it here
                : index < current ? done ? "completed" : "not_needed"
                : key == "repair" && done ? "completed" // a repair goes back to an earlier stage
                : current < 0 && index == 0 ? now.State
                : ahead;
            if (statuses.Length == 0) stages.Add(new(key, null, state, state is "pending" or "not_reached" ? null : person.At(key).From, state == "completed" ? person.At(key).To : null, null));
            else stages.Add(new(key, "prepare", state, mine.FirstOrDefault()?.StartedAt, mine.LastOrDefault()?.FinishedAt, mine.Length == 0 ? null : mine.Sum(s => s.Seconds)));
        }
        stages.Add(new("review", null, !prepared ? ahead : j.Decision is null ? "waiting_person" : j.Decision == "approved" ? "completed" : "cancelled", prepared ? j.Run!.FinishedAt : null, j.DecidedAt, null));
        stages.Add(new("load", "load", now.Stage == "load" ? now.State : j.Decision == "rejected" ? "not_needed" : ahead, j.Load?.StartedAt, j.Load?.FinishedAt,
            (j.Load?.FinishedAt - j.Load?.StartedAt)?.TotalSeconds));
        return [.. stages];
    }

    // ---------- Emails ----------

    /// <summary>A sending email whose worker stopped waits for the next one, so it counts as a retry.</summary>
    private const string EmailStatus = "case when status = 'sent' then 'sent' when status = 'dead' then 'failed' when status = 'sending' and lock_until > now() then 'sending' when status = 'pending' and attempts = 0 then 'queued' else 'retry' end";

    private const string EmailColumns =
        $"""
        id, app.email_subject(event_type, payload), recipient, batch_id, event_type, {EmailStatus}, attempts, created_at,
        coalesce((select max(a.started_at) from app.email_attempts a where a.email_id = o.id), sent_at, dead_at) as last_attempt,
        case when status = 'pending' then next_attempt_at end, sent_at, case when status <> 'sent' then last_error end
        """;

    public Task<EmailPage> EmailsAsync(Guid user, string? own, string? search, string? status, string? type, Guid? batch, string? sort, int page, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        page = Math.Clamp(page, 1, 100_000);
        var order = sort switch { "oldest" => "created_at, id", "last_attempt" => "last_attempt desc nulls last, id", "attempts" => "attempts desc, created_at desc, id", _ => "created_at desc, id" };
        var wanted = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        const string where =
            $"""
            ($1::text is null or strpos(lower(app.email_subject(event_type, payload)), lower($1)) > 0 or starts_with(batch_id::text, lower($1)))
            and ($2::text is null or {EmailStatus} = $2) and ($3::text is null or event_type = $3) and ($4::uuid is null or batch_id = $4)
            """;
        var total = (await c.QueryAsync($"select count(*)::int from app.email_outbox o where {where}", r => r.GetInt32(0), ct, wanted, status, type, batch))[0];
        // shortcut: pages by offset, move to a cursor like the activity list once one person has many thousands of emails
        var rows = await c.QueryAsync($"select {EmailColumns} from app.email_outbox o where {where} order by {order} limit $5 offset $6", r => Email(r, own), ct,
            wanted, status, type, batch, PageSize, (page - 1) * PageSize);
        return new EmailPage(rows, total, page, PageSize, await EmailCountsAsync(c, batch, ct));
    }, ct);

    public Task<EmailDetail> EmailAsync(Guid user, string? own, Guid id, CancellationToken ct) => db.RunAsync(user, async c =>
    {
        var (row, error) = (await c.QueryAsync($"select {EmailColumns} from app.email_outbox o where id = $1", r => (Email(r, own), Text(r, 11)), ct, id))
            .FirstOrDefault();
        if (row is null) throw new ApiException(404, "not_found", "That email doesn't exist.");
        var refusal = Refusal(row.Status == "failed" ? "dead" : row.Status, error);
        var history = await PageAsync(c, new Filter(), null, id, 100, ct); // five tries at a time, so this is all of it unless it was sent again many times
        return new EmailDetail(row, error, error is null ? null : EmailFailure.Explain(error).Kind, refusal is null,
            refusal?.Message ?? "Verity stopped trying after five attempts. Sending it again gives it five more.", history.Entries);
    }, ct);

    /// <summary>Why an email can't be sent again, or null when it can. The API asks this again, with the row locked, before it does anything.</summary>
    internal static (string Code, string Message)? Refusal(string status, string? lastError) =>
        status == "sent" ? ("already_sent", "The mail server already accepted this email, so it can't be sent again.")
        : status != "dead" ? ("not_dead", "Verity is still trying by itself. Only an email that has used all its attempts can be sent again.")
        : lastError is not null && EmailFailure.Explain(lastError).Kind == "permanent" ? ("refused_for_good", "The mail server refused this email for good, so sending the same one again can't work.")
        : null;

    private static async Task<Dictionary<string, int>> EmailCountsAsync(NpgsqlConnection c, Guid? batch, CancellationToken ct) => (await c.QueryAsync(
        $"select {EmailStatus}, count(*)::int from app.email_outbox where $1::uuid is null or batch_id = $1 group by 1", r => (r.GetString(0), r.GetInt32(1)), ct, batch))
        .ToDictionary(x => x.Item1, x => x.Item2);

    private static EmailRow Email(NpgsqlDataReader r, string? own) => new(r.GetGuid(0), r.GetString(1), Mask(r.GetString(2), own), r.GetGuid(3), r.GetString(4), r.GetString(5), r.GetInt32(6),
        r.GetDateTime(7), Date(r, 8), Date(r, 9), Date(r, 10), Text(r, 11) is { } error ? EmailFailure.Explain(error).Reason : null);

    /// <summary>Every email goes to the address in NOTIFY_EMAIL_TO, which isn't always the reader's own.</summary>
    private static string Mask(string address, string? own) =>
        string.Equals(address, own, StringComparison.OrdinalIgnoreCase) ? address : $"{address[0]}•••{address[address.LastIndexOf('@')..]}";

    private static string? Text(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static DateTime? Date(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDateTime(i);
}
