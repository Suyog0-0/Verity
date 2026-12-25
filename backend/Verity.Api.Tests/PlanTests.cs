using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Verity.Api.Application;

namespace Verity.Api.Tests;

/// <summary>Questions, answers and the approval of a plan through the API. What the worker may do with them is tested in worker/tests/test_prepare_db.py.</summary>
public class PlanTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string Hash = new('b', 64);
    private const string Body = """{"dataset": "customers", "column": "region", "count": 4, "subject": "spelling", "kind": "single", "allowed": ["North", "Central"], "found": [{"value": "Mid", "count": 4}], "title": "What does “Mid” mean?"}""";

    private sealed record Asked(Guid User, Guid Batch, Guid Run, Guid Question, HttpClient Http)
    {
        public Task<HttpResponseMessage> Post(string path, object body) => Http.PostAsJsonAsync($"/api/batches/{Batch}/{path}", body, Ct);
        public Task<HttpResponseMessage> Answer(string? becomes, string? typed = null) => Post($"questions/{Question}/answer", new { decision = new { map = new Dictionary<string, string?> { ["Mid"] = becomes } }, typed });
        public Task<HttpResponseMessage> Submit() => Post("questions/submit", new { runId = Run });
        public Task<HttpResponseMessage> Decide(string? decision, string? comment = null, int version = 1, string? hash = null) => Post("plan", new { runId = Run, version, hash = hash ?? Hash, decision, comment });
        public async Task<PlanView> Get() => (await Http.GetFromJsonAsync<PlanView>($"/api/batches/{Batch}/plan", Ct))!;
        public async Task<BatchActivity> Activity() => (await Http.GetFromJsonAsync<BatchActivity>($"/api/batches/{Batch}/activity", Ct))!;
    }

    /// <summary>What the worker leaves behind when it has a question.</summary>
    private async Task<Asked> Ask(bool approver = true)
    {
        var (user, batch) = (Guid.NewGuid(), Guid.NewGuid());
        var run = await ApiFixture.ScalarAsync<Guid>(
            """
            with b as (insert into app.batches (id, owner_id, expected_datasets, status, sealed_at) values ($1, $2, array['customers'], 'ready_for_processing', now()) returning *),
                 r as (insert into app.runs (owner_id, batch_id, revision, status, attempt, tries_from, files, started_at)
                       select owner_id, id, 1, 'awaiting_answers', 1, 1, '[{"dataset": "customers"}]', now() from b returning *),
                 s as (insert into app.run_steps (owner_id, run_id, attempt, status, finished_at, detail)
                       select r.owner_id, r.id, 1, x, now(), case when x = 'generating_rules' then '{"questions": 1}' else '{}' end::jsonb from r, unnest(array['verifying_inputs', 'profiling', 'generating_rules']) x)
            select id from r
            """, batch, user);
        var question = await ApiFixture.ScalarAsync<Guid>("insert into app.questions (owner_id, run_id, key, position, required, body) values ($1, $2, 'k', 1, true, $3::jsonb) returning id", user, run, Body);
        if (approver) await ApiFixture.ScalarAsync<Guid>("insert into app.approvers (user_id) values ($1) returning user_id", user);
        return new(user, batch, run, question, api.ClientFor(user));
    }

    /// <summary>What the worker leaves behind when it has written a plan.</summary>
    private static Task<Guid> Propose(Asked a, int version = 1) => ApiFixture.ScalarAsync<Guid>(
        """
        with p as (insert into app.plans (owner_id, run_id, version, origin, plan, hash, facts)
                   values ($1, $2, $3, 'answers', jsonb_build_object('version', $3, 'rules', '[]'::jsonb), $4, '{"rows": {"customers": 100}, "warnings": []}') returning *)
        update app.runs r set status = 'awaiting_approval', plan = p.plan, plan_version = p.version, plan_hash = p.hash from p where r.id = p.run_id returning r.id
        """, a.User, a.Run, version, Hash);

    private static async Task Refused(HttpStatusCode status, string code, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    private static async Task<PlanView> Ok(HttpResponseMessage response) => (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PlanView>(Ct))!;

    [Fact]
    public async Task A_question_is_answered_changed_and_handed_over_with_its_history()
    {
        var a = await Ask();
        var before = await a.Get();
        Assert.Equal(("awaiting_answers", true, true, 0), (before.Status, before.CanAnswer, before.Questions[0].Required, before.Questions[0].Answers.Length));
        await Refused(HttpStatusCode.Conflict, "unanswered", await a.Submit());

        await Ok(await a.Answer("North"));
        var after = await Ok(await a.Answer("Central", "Treat Mid as Central"));
        Assert.Equal([(2, "Treat Mid as Central", "“Mid” becomes Central in 4 rows."), (1, null, "“Mid” becomes North in 4 rows.")], after.Questions[0].Answers.Select(x => (x.Version, x.Typed, x.Says)));
        Assert.Equal("queued", (await Ok(await a.Submit())).Status);
        await Ok(await a.Submit()); // pressed twice
        Assert.Equal(("prepare", "waiting_worker"), ((await a.Activity()).Now.Stage, (await a.Activity()).Now.State));
    }

    [Fact]
    public async Task A_typed_answer_is_shown_first_and_must_mean_what_was_confirmed()
    {
        var a = await Ask();
        var reading = (await (await a.Post($"questions/{a.Question}/read", new { text = "Mid means Central" })).Content.ReadFromJsonAsync<AnswerReading>(Ct))!;
        Assert.Equal(("Central", "“Mid” becomes Central in 4 rows."), ((string?)reading.Decision!["map"]!["Mid"], reading.Says));
        Assert.Empty((await a.Get()).Questions[0].Answers); // reading saves nothing

        await Refused(HttpStatusCode.BadRequest, "unclear_answer", await a.Answer("North", "Mid means Central"));
        await Refused(HttpStatusCode.BadRequest, "unclear_answer", await a.Answer("Central", "drop table app.runs"));
        Assert.Empty((await a.Get()).Questions[0].Answers);
    }

    [Theory]
    [InlineData("""{"decision": {"map": {"Mid": "Atlantis"}}}""")]
    [InlineData("""{"decision": {"map": {"Mid": "Central'); drop table app.runs; --"}}}""")]
    [InlineData("""{"decision": {"map": {"Mid": "Central", "Other": "North"}}}""")]
    [InlineData("""{"decision": {"map": {"Mid": "Central"}, "code": "import os"}}""")]
    [InlineData("""{"decision": {"formats": ["DD/MM/YYYY"]}}""")]
    [InlineData("""{"decision": "Central"}""")]
    [InlineData("""{"decision": null}""")]
    [InlineData("{}")]
    public async Task Only_an_offered_answer_is_saved(string body)
    {
        var a = await Ask();
        await Refused(HttpStatusCode.BadRequest, "invalid_answer", await a.Http.PostAsync($"/api/batches/{a.Batch}/questions/{a.Question}/answer", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Ct));
        Assert.Empty((await a.Get()).Questions[0].Answers);
    }

    [Fact]
    public async Task A_plan_is_approved_once_by_its_listed_owner_and_only_as_it_was_shown()
    {
        var a = await Ask();
        await Ok(await a.Answer("Central"));
        await Refused(HttpStatusCode.Conflict, "stale", await a.Decide("approved"));
        await Propose(a);
        var shown = await a.Get();
        Assert.Equal((1, Hash, "answers"), (shown.Plan!.Version, shown.Plan.Hash, shown.Plan.Origin));
        Assert.Equal(100, shown.Plan.Facts!.Value.GetProperty("rows").GetProperty("customers").GetInt32());

        await Refused(HttpStatusCode.Conflict, "stale", await a.Decide("approved", version: 2));
        await Refused(HttpStatusCode.Conflict, "stale", await a.Decide("approved", hash: new string('c', 64)));
        await Refused(HttpStatusCode.Conflict, "stale", await a.Decide("approved", hash: ""));
        var after = await Ok(await a.Decide("approved", " Good "));
        Assert.Equal(("queued", "approved", "Good"), (after.Status, after.Versions[0].Decision!.Decision, after.Versions[0].Decision!.Comment));
        await Ok(await a.Decide("approved"));
        await Refused(HttpStatusCode.Conflict, "already_decided", await a.Decide("rejected", "No"));
        Assert.Equal(a.User, await ApiFixture.ScalarAsync<Guid>("select approver_id from app.approvals where run_id = $1", a.Run));
    }

    [Fact]
    public async Task Approve_and_reject_at_the_same_moment_leave_one_decision()
    {
        var a = await Ask();
        await Ok(await a.Answer("Central"));
        await Propose(a);
        var answers = await Task.WhenAll(a.Decide("approved"), a.Decide("rejected", "No"), a.Decide("approved"), a.Decide("rejected", "No"));
        Assert.Equal(2, answers.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1L, await ApiFixture.ScalarAsync<long>("select count(*) from app.approvals where run_id = $1", a.Run));
    }

    [Fact]
    public async Task Changing_an_answer_withdraws_the_approval_and_the_record_says_so()
    {
        var a = await Ask();
        await Ok(await a.Answer("Central"));
        await Propose(a);
        await Ok(await a.Decide("approved"));
        var changed = await Ok(await a.Answer("North"));
        Assert.Equal(("awaiting_answers", "answer_changed"), (changed.Status, changed.Versions[0].Decision!.InvalidatedBy));

        var seen = await a.Activity();
        Assert.Equal(("questions", "waiting_person"), (seen.Now.Stage, seen.Now.State));
        Assert.Equal(["answer_changed", "approval_withdrawn", "plan_approved", "plan_proposed", "question_answered", "questions_asked"],
            seen.History.Entries.Select(e => e.Type).Where(t => t is not ("batch_created" or "prepare_stage" or "prepare_started")).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("Mid", JsonSerializer.Serialize(seen)); // the feed never holds a value or an answer
        Assert.DoesNotContain("Central", JsonSerializer.Serialize(seen));

        await ApiFixture.ScalarAsync<Guid>("update app.runs set status = 'executing' where id = $1 returning id", a.Run);
        await Refused(HttpStatusCode.Conflict, "too_late", await a.Answer("Central"));
        Assert.False((await a.Get()).CanAnswer);
    }

    [Fact]
    public async Task Rejecting_and_sending_back_need_a_reason()
    {
        var a = await Ask();
        await Ok(await a.Answer("Central"));
        await Propose(a);
        await Refused(HttpStatusCode.BadRequest, "comment_required", await a.Decide("rejected", " "));
        await Refused(HttpStatusCode.BadRequest, "comment_required", await a.Decide("revision_requested"));
        await Refused(HttpStatusCode.BadRequest, "comment_too_long", await a.Decide("rejected", new string('x', 1001)));
        await Refused(HttpStatusCode.BadRequest, "invalid_comment", await a.Decide("rejected", "a\0b"));
        await Refused(HttpStatusCode.BadRequest, "invalid_decision", await a.Decide("maybe"));
        Assert.Equal("awaiting_answers", (await Ok(await a.Decide("revision_requested", "Mid is wrong"))).Status);

        var b = await Ask();
        await Ok(await b.Answer("Central"));
        await Propose(b);
        Assert.Equal("plan_rejected", (await Ok(await b.Decide("rejected", "Wrong file"))).Status);
        var seen = await b.Activity();
        Assert.Equal(("approve", "cancelled"), (seen.Now.Stage, seen.Now.State));
        Assert.Equal("not_reached", seen.Stages.Single(s => s.Key == "clean").State);
        Assert.Equal("plan_rejected", (await b.Http.GetFromJsonAsync<BatchView>($"/api/batches/{b.Batch}", Ct))!.Stage);
    }

    [Fact]
    public async Task A_stranger_sees_and_changes_nothing_and_an_unlisted_owner_cannot_approve()
    {
        var a = await Ask(approver: false);
        await Ok(await a.Answer("Central"));
        await Propose(a);
        Assert.False((await a.Get()).CanDecide);
        await Refused(HttpStatusCode.Forbidden, "not_approver", await a.Decide("approved"));

        var other = await Ask();
        var stranger = a with { Http = other.Http }; // listed, but it isn't their batch
        await Refused(HttpStatusCode.NotFound, "not_found", await stranger.Http.GetAsync($"/api/batches/{a.Batch}/plan", Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await stranger.Post($"questions/{a.Question}/read", new { text = "Central" }));
        await Refused(HttpStatusCode.NotFound, "not_found", await stranger.Answer("North"));
        await Refused(HttpStatusCode.NotFound, "not_found", await stranger.Submit());
        await Refused(HttpStatusCode.NotFound, "not_found", await stranger.Decide("approved"));
        // Their own batch in the address, somebody else's question or run in the request.
        await Refused(HttpStatusCode.NotFound, "not_found", await (other with { Question = a.Question }).Answer("North"));
        await Refused(HttpStatusCode.NotFound, "not_found", await (other with { Run = a.Run }).Decide("approved"));
        foreach (var path in new[] { $"questions/{a.Question}/read", $"questions/{a.Question}/answer", "questions/submit", "plan" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().PostAsJsonAsync($"/api/batches/{a.Batch}/{path}", new { }, Ct)).StatusCode);
        Assert.Equal(1L, await ApiFixture.ScalarAsync<long>("select count(*) from app.answers where question_id = $1", a.Question));
    }

    [Fact]
    public async Task Revising_the_batch_leaves_nothing_to_decide()
    {
        var a = await Ask();
        await Ok(await a.Answer("Central"));
        await Propose(a);
        (await a.Post("revise", new { revision = 1 })).EnsureSuccessStatusCode();
        await Refused(HttpStatusCode.Conflict, "stale", await a.Decide("approved"));
        await Refused(HttpStatusCode.Conflict, "stale", await a.Answer("North"));
        Assert.Null((await a.Get()).RunId);
    }

    [Fact]
    public async Task The_stages_show_whose_turn_it_is_across_rounds()
    {
        var a = await Ask();
        string State(BatchActivity x, string key) => x.Stages.Single(s => s.Key == key).State;
        var asked = await a.Activity();
        Assert.Equal(("completed", "waiting_person", "pending", "pending"), (State(asked, "profile"), State(asked, "questions"), State(asked, "plan"), State(asked, "clean")));
        await Ok(await a.Answer("Central"));
        await Propose(a);
        var planned = await a.Activity();
        Assert.Equal(("completed", "completed", "waiting_person", "pending"), (State(planned, "questions"), State(planned, "plan"), State(planned, "approve"), State(planned, "clean")));
        await Ok(await a.Decide("approved"));
        var approved = await a.Activity();
        Assert.Equal(("completed", "completed", "waiting_worker"), (State(approved, "profile"), State(approved, "approve"), State(approved, "clean")));
        Assert.Equal("awaiting_answers", (await Ask()).Http.GetFromJsonAsync<BatchSummary[]>("/api/batches", Ct).Result!.Single().Stage);
    }
}
