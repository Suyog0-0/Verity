using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Verity.Api.Application;

namespace Verity.Api.Tests;

/// <summary>The activity record, the state of each batch, and the emails. The workers are played with their own database functions.</summary>
public class ActivityTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static Task<T> Sql<T>(string sql, params object[] args) => ApiFixture.ScalarAsync<T>(sql, args);

    private sealed record Someone(Guid User, HttpClient Http)
    {
        public async Task<T> Get<T>(string url)
        {
            var response = await Http.GetAsync(url, Ct);
            Assert.True(response.IsSuccessStatusCode, $"{url}: {await response.Content.ReadAsStringAsync(Ct)}");
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
        public Task<ActivityPage> Activity(string query = "") => Get<ActivityPage>($"/api/activity?{query}");
        public Task<EmailPage> Emails(string query = "") => Get<EmailPage>($"/api/emails?{query}");
        public Task<EmailDetail> Email(Guid id) => Get<EmailDetail>($"/api/emails/{id}");
        public Task<BatchActivity> Batch(Guid id) => Get<BatchActivity>($"/api/batches/{id}/activity");
        public Task<HttpResponseMessage> Retry(Guid id) => Http.PostAsync($"/api/notifications/{id}/requeue", null, Ct);
    }

    private Someone New() { var user = Guid.NewGuid(); return new(user, api.ClientFor(user)); }

    private static async Task Refused(HttpStatusCode status, string code, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    private static Task<Guid> Batch(Guid user, bool finished = false) => Sql<Guid>(
        "insert into app.batches (id, owner_id, expected_datasets, status, sealed_at) values (gen_random_uuid(), $1, array['customers'], case when $2 then 'ready_for_processing' else 'collecting' end, case when $2 then now() end) returning id", user, finished);

    private static Task<Guid> Mail(Guid user, Guid batch, string type = "upload_accepted", string payload = """{"dataset": "customers"}""", string to = "owner@example.com") => Sql<Guid>(
        "insert into app.email_outbox (owner_id, batch_id, event_type, dedupe_key, recipient, payload) values ($1, $2, $3, gen_random_uuid()::text, $5, $4::jsonb || jsonb_build_object('batchId', $2)) returning id", user, batch, type, payload, to);

    /// <summary>One try, the way claim_outbox starts it (for this email only) and with the real finish_outbox.</summary>
    private static async Task<string> Try(Guid mail, string? error)
    {
        var token = await Sql<Guid>("update app.email_outbox set status = 'sending', attempts = attempts + 1, claim_token = gen_random_uuid(), lock_until = now() + interval '10 minutes' where id = $1 returning claim_token", mail);
        return await Sql<string>("select worker_api.finish_outbox($1, $2, nullif($3, ''))", mail, token, error ?? "");
    }

    private static async Task<Guid> Dead(Guid user, Guid batch, string error)
    {
        var mail = await Mail(user, batch);
        for (var i = 0; i < 5; i++) await Try(mail, error);
        return mail;
    }

    // ---------- Emails ----------

    [Fact]
    public async Task Each_attempt_is_recorded_and_accepted_is_not_called_delivered()
    {
        var s = New();
        var batch = await Batch(s.User);
        var mail = await Mail(s.User, batch);
        Assert.Equal(("queued", 0, null), await State());

        Assert.Equal("pending", await Try(mail, "smtp_timeout"));
        Assert.Equal(("retry", 1, "The mail server took too long to answer."), await State());
        var waiting = await s.Email(mail);
        Assert.Equal(("temporary", false, "smtp_timeout"), (waiting.ProblemKind, waiting.CanRetry, waiting.Response));
        Assert.NotNull(waiting.Email.NextAttemptAt);

        Assert.Equal("sent", await Try(mail, null));
        Assert.Equal(("sent", 2, null), await State());
        var sent = await s.Email(mail);
        Assert.False(sent.CanRetry);
        Assert.Equal(["email_attempt:completed", "email_attempt:failed", "email_queued:completed"], sent.History.Select(e => $"{e.Type}:{e.Status}"));
        Assert.Equal([2, 1, null], sent.History.Select(e => e.Attempt));
        Assert.All(sent.History, e => Assert.Equal((batch, mail), (e.BatchId, e.EmailId!.Value)));
        await Refused(HttpStatusCode.Conflict, "already_sent", await s.Retry(mail));

        async Task<(string, int, string?)> State() { var e = (await s.Email(mail)).Email; return (e.Status, e.Attempts, e.Problem); }
    }

    [Fact]
    public async Task A_failed_email_can_be_sent_again_once_even_when_asked_many_times()
    {
        var s = New();
        var batch = await Batch(s.User);
        var mail = await Dead(s.User, batch, "smtp_unreachable");
        Assert.True((await s.Email(mail)).CanRetry);

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => s.Retry(mail)));
        Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.NoContent));
        Assert.Equal(5, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1L, await Sql<long>("select count(*) from app.events where type = 'notification_requeued' and batch_id = $1", batch));

        var after = await s.Email(mail);
        Assert.Equal(("queued", batch, false), (after.Email.Status, after.Email.BatchId, after.CanRetry));
        Assert.Equal(5, after.History.Count(e => e.Type == "email_attempt")); // the old attempts stay
        Assert.Single(after.History, e => e.Type == "email_requeued");
        Assert.Equal("sent", await Try(mail, null));
        Assert.Equal(6, (await s.Email(mail)).History.Count(e => e.Type == "email_attempt"));
    }

    [Theory]
    [InlineData("recipient_refused (550)", "permanent", false)]
    [InlineData("smtp_error (554)", "permanent", false)]
    [InlineData("recipient_refused (450)", "temporary", true)]
    [InlineData("recipient_refused", "temporary", true)]
    [InlineData("smtp_auth_failed (535)", "needs_fix", true)]
    [InlineData("unexpected_KeyError", "unknown", true)]
    [InlineData("smtp_timeout | lock expired after final attempt", "unknown", true)]
    public async Task Failures_for_good_are_told_apart_from_failures_for_now(string error, string kind, bool canRetry)
    {
        var s = New();
        var mail = await Dead(s.User, await Batch(s.User), error);
        var detail = await s.Email(mail);
        Assert.Equal(("failed", kind, canRetry), (detail.Email.Status, detail.ProblemKind, detail.CanRetry));
        Assert.NotEmpty(detail.RetryNote);
        if (canRetry) Assert.Equal(HttpStatusCode.NoContent, (await s.Retry(mail)).StatusCode);
        else await Refused(HttpStatusCode.Conflict, "refused_for_good", await s.Retry(mail));
    }

    [Fact]
    public async Task A_worker_that_stopped_while_sending_leaves_a_retry_and_not_an_email_in_progress()
    {
        var s = New();
        var mail = await Mail(s.User, await Batch(s.User));
        await Sql<Guid>("update app.email_outbox set status = 'sending', attempts = 1, lock_until = now() + interval '1 minute' where id = $1 returning id", mail);
        Assert.Equal(("sending", "running"), await State());
        await Sql<Guid>("update app.email_outbox set lock_until = now() - interval '1 minute' where id = $1 returning id", mail);
        Assert.Equal(("retry", "interrupted"), await State());
        async Task<(string, string)> State() { var e = await s.Email(mail); return (e.Email.Status, e.History[0].Status); }
    }

    [Fact]
    public async Task Emails_can_be_searched_filtered_sorted_and_paged()
    {
        var s = New();
        var (one, two) = (await Batch(s.User), await Batch(s.User));
        for (var i = 0; i < 27; i++) await Mail(s.User, one);
        var ready = await Mail(s.User, two, "preparation_finished", """{"status": "ready_for_review"}""");
        await Try(ready, null);
        var failed = await Dead(s.User, two, "smtp_timeout");

        var first = await s.Emails();
        Assert.Equal((29, 25, 1), (first.Total, first.Emails.Count, first.Page));
        var second = await s.Emails("page=2");
        Assert.Equal(29, first.Emails.Concat(second.Emails).Select(e => e.Id).Distinct().Count());
        Assert.Equal(new Dictionary<string, int> { ["queued"] = 27, ["sent"] = 1, ["failed"] = 1 }, first.Counts);

        Assert.Equal(ready, Assert.Single((await s.Emails("search=READY for")).Emails).Id);
        Assert.Equal($"Verity: batch {two.ToString()[..8]} is ready for review", Assert.Single((await s.Emails("type=preparation_finished")).Emails).Subject);
        Assert.Equal(failed, Assert.Single((await s.Emails("status=failed")).Emails).Id);
        Assert.Equal(2, (await s.Emails($"batch={two}")).Total);
        Assert.Equal(27, (await s.Emails($"search={one.ToString()[..8]}")).Total);
        Assert.Equal(failed, (await s.Emails("sort=attempts")).Emails[0].Id);
        Assert.Equal(first.Emails[0].Id, (await s.Emails("page=2&sort=oldest")).Emails[^1].Id);
        Assert.Empty((await s.Emails("search=%25")).Emails); // a wildcard is only a character
        Assert.Empty((await s.Emails("page=99")).Emails);
        Assert.Empty((await s.Emails("status=delivered")).Emails);
    }

    [Fact]
    public async Task A_recipient_is_hidden_unless_it_is_the_reader()
    {
        var s = New();
        var batch = await Batch(s.User);
        var mail = await Mail(s.User, batch);
        Assert.Equal("o•••@example.com", (await s.Email(mail)).Email.Recipient);
        var body = await s.Http.GetStringAsync("/api/emails", Ct) + await s.Http.GetStringAsync($"/api/emails/{mail}", Ct) + await s.Http.GetStringAsync("/api/activity", Ct);
        Assert.DoesNotContain("owner@example.com", body);

        var owner = api.ClientWith(ApiFixture.Token(s.User, email: "Owner@Example.com"));
        Assert.Equal("owner@example.com", (await owner.GetFromJsonAsync<EmailDetail>($"/api/emails/{mail}", Ct))!.Email.Recipient);
    }

    // ---------- Activity ----------

    private static async Task<string> Worker(string sql, params object[] args) => await Sql<string>("select worker_api." + sql, args);

    [Fact]
    public async Task A_batch_is_followed_from_upload_to_loaded_with_only_what_really_happened()
    {
        var s = New();
        var batch = await Batch(s.User);
        await Sql<Guid>("insert into app.approvers (user_id) values ($1) returning user_id", s.User);
        await Expect("waiting_person", "files", "files:waiting_person,verify:pending,profile:pending,questions:pending,plan:pending,approve:pending,clean:pending,approve_output:pending,check:pending,repair:pending,save:pending,review:pending,load:pending");

        await Sql<Guid>("update app.batches set status = 'ready_for_processing', sealed_at = now() where id = $1 returning id", batch);
        await Expect("waiting_worker", "prepare", "files:completed,verify:waiting_worker,profile:pending");

        // As claim_run leaves it, for this batch only.
        var run = await Sql<Guid>("insert into app.runs (owner_id, batch_id, revision, files, status, attempt, claim_token, lease_until, started_at) values ($1, $2, 1, '[]', 'verifying_inputs', 1, gen_random_uuid(), now() + interval '20 minutes', now()) returning id", s.User, batch);
        await Sql<long>("insert into app.run_steps (owner_id, run_id, attempt, status) values ($1, $2, 1, 'verifying_inputs') returning id", s.User, run);
        var token = await Sql<Guid>("select claim_token from app.runs where id = $1", run);
        await Expect("running", "verifying_inputs", "files:completed,verify:running,profile:pending");
        Assert.NotNull((await s.Batch(batch)).Now.LastActivity);

        async Task Go(string next, string result = "{}") => Assert.Equal("ok", await Worker("advance_run($1, $2, $3::jsonb, $4)", run, token, result, next));
        var hash = new string('a', 64);
        async Task Propose(int version)
        {
            var plan = $$$"""{"plan": {"version": {{{version}}}, "batch": "{{{batch}}}", "revision": 1, "inputs": [], "rules": []}, "hash": "{{{hash}}}"}""";
            Assert.Equal("ok", await Worker("propose_plan($1, $2, $3::jsonb, '{}')", run, token, plan));
            await Expect("waiting_person", "approve", "files:completed,verify:completed,profile:completed,questions:not_needed,plan:completed,approve:waiting_person,clean:pending");
            (await s.Http.PostAsJsonAsync($"/api/batches/{batch}/plan", new { runId = run, version, hash, decision = "approved" }, Ct)).EnsureSuccessStatusCode();
            await Expect("waiting_worker", "prepare", "files:completed,verify:completed,profile:completed,questions:not_needed,plan:completed,approve:completed,clean:waiting_worker");
            token = await Sql<Guid>("update app.runs set status = 'checking_approval', attempt = attempt + 1, claim_token = gen_random_uuid(), lease_until = now() + interval '20 minutes' where id = $1 returning claim_token", run);
            await Sql<long>("insert into app.run_steps (owner_id, run_id, attempt, status) select owner_id, id, attempt, status from app.runs where id = $1 returning id", run);
            await Go("executing", $$"""{"planSha256": "{{hash}}"}""");
        }
        const string planned = "files:completed,verify:completed,profile:completed,questions:not_needed,plan:completed,approve:completed";
        // Cleaned and stored: the checks wait for a person, and nothing the worker says gets past that.
        async Task Clean(int version, string repair)
        {
            await Assert.ThrowsAsync<PostgresException>(() => Go("validating_outputs", $$"""{"outputSha256": "{{hash}}"}"""));
            var file = $$"""{"name": "claims.clean.csv", "sha256": "{{hash}}", "bytes": 1""";
            var manifest = $$"""{"run": "{{run}}", "batch": "{{batch}}", "revision": 1, "inputs": [], "planVersion": {{version}}, "planSha256": "{{hash}}", "transformationVersion": "1", "files": [{{file}}}]}""";
            var output = new string($"{version}"[0], 64);
            Assert.Equal("ok", await Worker("submit_output($1, $2, $3::jsonb, $4, $5::jsonb)", run, token, manifest, output, $$"""[{{file}}, "path": "preparation/{{s.User}}/{{batch}}/r1/{{run}}/{{version}}/claims.clean.csv"}]"""));
            await Expect("waiting_person", "approve_output", $"{planned},clean:completed,approve_output:waiting_person,check:pending,repair:{repair},save:pending");
            (await s.Http.PostAsJsonAsync($"/api/batches/{batch}/output", new { runId = run, hash = output, decision = "approved" }, Ct)).EnsureSuccessStatusCode();
            await Expect("waiting_worker", "prepare", $"{planned},clean:completed,approve_output:completed,check:waiting_worker,repair:{repair},save:pending");
            token = await Sql<Guid>("update app.runs set status = 'checking_output', attempt = attempt + 1, claim_token = gen_random_uuid(), lease_until = now() + interval '20 minutes' where id = $1 returning claim_token", run);
            await Sql<long>("insert into app.run_steps (owner_id, run_id, attempt, status) select owner_id, id, attempt, status from app.runs where id = $1 returning id", run);
            await Expect("running", "checking_output", $"{planned},clean:completed,approve_output:completed,check:running,repair:{repair},save:pending");
            await Go("validating_outputs", $$"""{"outputSha256": "{{output}}"}""");
        }
        await Assert.ThrowsAsync<PostgresException>(() => Go("storing")); // the database refuses a jump, so none can be shown
        await Go("profiling"); await Go("generating_rules"); await Propose(1); await Clean(1, "pending"); await Go("repairing");
        await Expect("running", "repairing", "files:completed,verify:completed,profile:completed,questions:not_needed,plan:completed,approve:completed,clean:completed,approve_output:completed,check:completed,repair:running,save:pending");
        await Propose(2);
        await Expect("running", "executing", "files:completed,verify:completed,profile:completed,questions:not_needed,plan:completed,approve:completed,clean:running,approve_output:pending,check:pending,repair:completed,save:pending");
        await Clean(2, "completed"); await Go("storing", """{"passed": true}""");
        Assert.Equal("ready_for_review", await Worker("finish_run($1, $2, 'ready_for_review', null, null, '{}', '{}', (select artifacts from app.outputs where run_id = $1 and plan_version = 2))", run, token));
        await Expect("waiting_person", "review", "files:completed,verify:completed,profile:completed,questions:not_needed,plan:completed,approve:completed,clean:completed,approve_output:completed,check:completed,repair:completed,save:completed,review:waiting_person,load:pending");

        (await s.Http.PostAsJsonAsync($"/api/batches/{batch}/review", new { revision = 1, runId = run, decision = "approved" }, Ct)).EnsureSuccessStatusCode();
        await Expect("waiting_worker", "load", "review:completed,load:waiting_worker", tail: true);
        await Sql<Guid>("update app.loads set status = 'loading', attempt = 1, started_at = now(), lease_until = now() + interval '20 minutes' where batch_id = $1 returning id", batch);
        await Expect("running", "load", "review:completed,load:running", tail: true);
        await Sql<Guid>("""update app.loads set status = 'loaded', finished_at = now(), counts = '{"customers": {"added": 3, "alreadyThere": 2}}' where batch_id = $1 returning id""", batch);
        await Expect("completed", "load", "review:completed,load:completed", tail: true);

        var history = (await s.Batch(batch)).History.Entries;
        Assert.Equal(["load_finished", "load_started", "load_requested", "review_approved", "prepare_finished"], history.Take(5).Select(e => e.Type));
        Assert.Equal(3, history[0].Detail!.Value.GetProperty("rows").GetInt32());
        Assert.Contains(history, e => e.Type == "prepare_stage"); // all of them are counted below: they no longer fit on one page
        Assert.Equal(history.OrderByDescending(e => e.At).Select(e => e.At), history.Select(e => e.At));
        Assert.DoesNotContain((await s.Activity()).Entries, e => e.Type == "prepare_stage"); // these lines per batch would hide the rest
        Assert.Equal(13, (await s.Activity("type=prepare_stage")).Entries.Count);

        async Task Expect(string state, string stage, string stages, bool tail = false)
        {
            var b = await s.Batch(batch);
            Assert.Equal((state, stage), (b.Now.State, b.Now.Stage));
            var all = string.Join(",", b.Stages.Select(x => $"{x.Key}:{x.State}"));
            Assert.True(tail ? all.EndsWith(stages) : all.StartsWith(stages), all);
        }
    }

    private static async Task<(Guid Batch, Guid Run)> Broken(Guid user, string status, string stage = "executing", int attempt = 1, string lease = "null", string? finished = "now()")
    {
        var batch = await Batch(user, true);
        var run = await Sql<Guid>($"insert into app.runs (owner_id, batch_id, revision, files, status, attempt, lease_until, started_at, finished_at, outcome_message) values ($1, $2, 1, '[]', $3, $4, {lease}, now(), {finished ?? "null"}, 'Told in words.') returning id", user, batch, status, attempt);
        foreach (var step in new[] { "verifying_inputs", "profiling", "generating_rules", "plan_frozen", stage })
            await Sql<long>($"insert into app.run_steps (owner_id, run_id, attempt, status, finished_at) values ($1, $2, $3, $4, case when $4 = $5 then {finished ?? "null::timestamptz"} else now() end) returning id", user, run, attempt, step, stage);
        // One statement, so that the run and its last stage end at the same moment, as close_run does it.
        if (finished is not null) await Sql<long>("with r as (update app.runs set finished_at = now() where id = $1 returning id) update app.run_steps s set finished_at = now() from r where s.run_id = r.id and s.status = $2 returning s.id", run, stage);
        return (batch, run);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("blocked")]
    public async Task Nothing_after_a_failed_stage_is_shown_as_done(string status)
    {
        var s = New();
        var (batch, _) = await Broken(s.User, status);
        var b = await s.Batch(batch);
        Assert.Equal((status, "Told in words."), (b.Now.State, b.Now.Message));
        Assert.Equal($"completed,completed,completed,not_needed,completed,not_needed,{status},not_reached,not_reached,not_reached,not_reached,not_reached,not_reached", string.Join(",", b.Stages.Select(x => x.State)));
        Assert.Equal(status, b.History.Entries.Single(e => e.Type == "prepare_stage" && e.Detail!.Value.GetProperty("stage").GetString() == "executing").Status);
        Assert.Equal(status, (await s.Get<ActivityOverview>("/api/activity/overview")).Tasks.Single().State);
    }

    [Fact]
    public async Task A_stopped_worker_and_a_planned_retry_are_not_shown_as_running()
    {
        var s = New();
        var (stopped, _) = await Broken(s.User, "executing", lease: "now() - interval '1 second'", finished: null);
        var (waiting, run) = await Broken(s.User, "queued", lease: "now() + interval '5 minutes'", finished: null);
        await Sql<long>("""update app.run_steps set finished_at = now(), detail = '{"stopped": "worker_stopping"}' where run_id = $1 and status = 'executing' returning id""", run);

        var a = await s.Batch(stopped);
        Assert.Equal(("waiting_worker", "waiting_worker"), (a.Now.State, a.Stages.Single(x => x.Key == "clean").State));
        Assert.Equal("interrupted", a.History.Entries.First(e => e.Type == "prepare_stage").Status);
        var b = await s.Batch(waiting);
        Assert.Equal(("retry_scheduled", "retry_scheduled"), (b.Now.State, b.Stages.Single(x => x.Key == "clean").State));
        Assert.True(b.Now.RetryAt > DateTime.UtcNow);
    }

    [Fact]
    public async Task The_record_comes_in_pages_without_gaps_or_repeats_and_can_be_filtered()
    {
        var s = New();
        var batch = await Batch(s.User);
        // All at the same moment: only the key can keep them in order.
        await Sql<long>("with x as (insert into app.events (owner_id, batch_id, revision, type, dedupe_key, payload, created_at) select $1, $2, 1, 'upload_accepted', gen_random_uuid()::text, '{\"dataset\": \"claims\"}', '2026-01-02T03:04:05.123456Z' from generate_series(1, 60) returning 1) select count(*) from x", s.User, batch);
        await Mail(s.User, batch);

        var keys = new List<string>();
        string? before = "";
        for (var pages = 0; before is not null; pages++)
        {
            Assert.True(pages < 4);
            var page = await s.Activity($"before={Uri.EscapeDataString(before)}");
            keys.AddRange(page.Entries.Select(e => e.Key));
            before = page.Next;
        }
        Assert.Equal((62, 62), (keys.Count, keys.Distinct().Count()));

        Assert.Equal("email_queued", Assert.Single((await s.Activity("worker=email")).Entries).Type);
        Assert.Equal(25, (await s.Activity("type=upload_accepted&to=2026-01-03")).Entries.Count);
        Assert.Equal(2, (await s.Activity("from=2026-01-03T00:00:00Z")).Entries.Count);
        Assert.Empty((await s.Activity("status=failed")).Entries);
        await Refused(HttpStatusCode.BadRequest, "bad_cursor", await s.Http.GetAsync("/api/activity?before=yesterday", Ct));
    }

    [Fact]
    public async Task Another_user_and_a_stranger_see_none_of_it()
    {
        var a = New();
        var batch = await Batch(a.User, true);
        var mail = await Dead(a.User, batch, "smtp_timeout");
        var b = New();
        Assert.Empty((await b.Activity($"batch={batch}")).Entries);
        Assert.Empty((await b.Activity()).Entries);
        Assert.Equal(0, (await b.Emails($"batch={batch}")).Total);
        var overview = await b.Get<ActivityOverview>("/api/activity/overview");
        Assert.Empty(overview.Tasks);
        Assert.Empty(overview.Emails);
        await Refused(HttpStatusCode.NotFound, "not_found", await b.Http.GetAsync($"/api/batches/{batch}/activity", Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await b.Http.GetAsync($"/api/emails/{mail}", Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await b.Retry(mail));
        foreach (var url in new[] { "activity", "activity/overview", $"batches/{batch}/activity", "emails", $"emails/{mail}" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync($"/api/{url}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Workers_are_unknown_until_they_report_and_offline_once_they_stop()
    {
        var s = New();
        await Sql<long>("with d as (delete from app.workers returning 1) select count(*) from d"); // only this test writes here
        Assert.All(await States(), w => Assert.True(w.State is "unknown" or "running", w.State)); // another test may hold a job right now
        await Sql<string>("select 'ok' from worker_api.report_alive('email', 'someones-laptop', now())");
        Assert.Contains((await States()).Single(w => w.Name == "email").State, new[] { "idle", "running" });
        Assert.DoesNotContain("someones-laptop", await s.Http.GetStringAsync("/api/activity/overview", Ct));
        await Sql<string>("update app.workers set seen_at = now() - interval '1 hour' returning name");
        Assert.Contains((await States()).Single(w => w.Name == "email").State, new[] { "offline", "running" });
        async Task<IReadOnlyList<WorkerView>> States() => (await s.Get<ActivityOverview>("/api/activity/overview")).Workers;
    }

    [Fact]
    public async Task The_retained_test_batch_is_never_shown_as_waiting()
    {
        var s = New();
        var kept = Guid.Parse("7e57e3a1-0000-4000-8000-000000000003");
        await Sql<Guid>("insert into app.batches (id, owner_id, expected_datasets, status, sealed_at) values ($1, $2, array['customers'], 'ready_for_processing', now()) returning id", kept, s.User);
        Assert.Equal("cancelled", (await s.Batch(kept)).Now.State);
        Assert.Empty((await s.Get<ActivityOverview>("/api/activity/overview")).Tasks);
    }
}
