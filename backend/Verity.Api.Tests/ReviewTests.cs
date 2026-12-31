using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Verity.Api.Application;

namespace Verity.Api.Tests;

/// <summary>Reviewing a prepared result through the API. Loading itself is tested in worker/tests/test_load.py.</summary>
public class ReviewTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Prepared(Guid User, Guid Batch, Guid Run, HttpClient Http)
    {
        public string Url => $"/api/batches/{Batch}/review";
        public Task<HttpResponseMessage> Decide(string? decision, string? comment = null, int revision = 1, Guid? run = null) =>
            Http.PostAsJsonAsync(Url, new { revision, runId = run ?? Run, decision, comment }, Ct);
        public async Task<ReviewView> Get() => (await Http.GetFromJsonAsync<ReviewView>(Url, Ct))!;
        public async Task<string?> Stage()
        {
            var stage = (await Http.GetFromJsonAsync<BatchSummary[]>("/api/batches", Ct))!.Single().Stage;
            Assert.Equal(stage, (await Http.GetFromJsonAsync<BatchView>($"/api/batches/{Batch}", Ct))!.Stage); // the list and the batch page never disagree
            return stage;
        }
    }

    /// <summary>What the preparation worker leaves behind: a checked result with its files in Storage.</summary>
    private async Task<Prepared> Prepare(bool approver = true, string status = "ready_for_review")
    {
        var (user, batch) = (Guid.NewGuid(), Guid.NewGuid());
        void Put(string name, string csv) => api.Store.Files[$"secret/{batch}/{name}"] = Encoding.UTF8.GetBytes(csv);
        Put("in.csv", "region,customer_id,age,gender,join_date\nN.,C00001,34,F,2020/01/15\n\"South\",C00002,41,male,2020-02-16\nEast,C00003,250,male,2020-01-01\n West ,C00004,50,other,2020-01-01\nN.,C00001,34,F,2020/01/15\n");
        Put("clean.csv", "customer_id,age,gender,region,join_date,source_row\nC00001,34,female,North,2020-01-15,1\nC00002,41,male,South,2020-02-16,2\nC00004,50,other,West,2020-01-01,4\n");
        Put("aside.csv", "customer_id,age,gender,region,join_date,source_row,source_file,reason,failed_check,rule_id,proposed,run_id,set_aside_at\nC00003,250,male,East,2020-01-01,3,in.csv,out_of_range,customers.age.out_of_range,S03,,x,y\nC00001,34,F,N.,2020/01/15,5,in.csv,exact_duplicate,customers.duplicate_row,S01,same as row 1,x,y\n");
        var run = await ApiFixture.ScalarAsync<Guid>(
            """
            with b as (insert into app.batches (id, owner_id, expected_datasets, status, sealed_at) values ($1, $2, array['customers'], 'ready_for_processing', now()) returning *),
                 u as (insert into app.uploads (id, owner_id, batch_id, revision, dataset, file_name, object_path, sha256, size_bytes, status)
                       select gen_random_uuid(), owner_id, id, 1, 'customers', 'in.csv', 'secret/' || id || '/in.csv', repeat('a', 64), 10, 'valid' from b returning id as upload)
            insert into app.runs (owner_id, batch_id, revision, status, attempt, files, artifacts, report, plan_hash, finished_at)
            select owner_id, id, 1, $3, 1, jsonb_build_array(jsonb_build_object('dataset', 'customers', 'uploadId', upload, 'sha256', repeat('a', 64))),
                   jsonb_build_array(jsonb_build_object('name', 'customers.clean.csv', 'path', 'secret/' || id || '/clean.csv'), jsonb_build_object('name', 'customers.set_aside.csv', 'path', 'secret/' || id || '/aside.csv')),
                   '{"datasets": {"customers": {"clean": 3}}}', repeat('a', 64), now() from b, u returning id
            """, batch, user, status);
        if (approver) await ApiFixture.ScalarAsync<Guid>("insert into app.approvers (user_id) values ($1) returning user_id", user);
        return new(user, batch, run, api.ClientFor(user));
    }

    private static async Task Refused(HttpStatusCode status, string code, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    /// <summary>The upload has other columns, so the rows are compared with what the worker took from it, and each says its line.</summary>
    [Fact]
    public async Task Rows_of_a_file_with_other_columns_come_from_the_stored_trace_with_their_lines()
    {
        var p = await Prepare();
        api.Store.Files[$"secret/{p.Batch}/in.csv"] = "Cust No;Sex\nC00001;F\n"u8.ToArray();
        api.Store.Files[$"secret/{p.Batch}/source.csv"] = Encoding.UTF8.GetBytes("customer_id,age,gender,region,join_date,source_row,source_line,value_lines\nC00001,34,F,N.,2020/01/15,1,2,2 2 2 0 3\n"
            + "C00002,41,male,South,2020-02-16,2,4,4 4 4 4 4\nC00003,250,male,East,2020-01-01,3,5,5 5 5 5 5\nC00004,50,other,West,2020-01-01,4,6,6 6 6 6 6\nC00001,34,F,N.,2020/01/15,5,7,7 7 7 7 7\n");
        await ApiFixture.ScalarAsync<Guid>("update app.runs set artifacts = artifacts || jsonb_build_array(jsonb_build_object('name', 'customers.source.csv', 'path', 'secret/' || batch_id || '/source.csv')) where id = $1 returning id", p.Run);
        var rows = (await Rows(p)).Rows;
        Assert.Equal((5, "changed", 2), (rows.Count, rows[0].Kind, rows[0].Line));
        Assert.Equal([2, 2, 2, 0, 3], rows[0].Lines!);
        Assert.Equal(["C00001", "34", "F", "N.", "2020/01/15"], rows[0].Before);
        Assert.Null((await Rows(await Prepare())).Rows[0].Line);
    }

    [Fact]
    public async Task Approving_records_who_and_when_and_queues_exactly_one_load()
    {
        var p = await Prepare();
        var before = await p.Get();
        Assert.True(before.CanDecide);
        Assert.Equal((p.Run, true, null, 0), (before.Runs[0].Id, before.Runs[0].Current, before.Runs[0].Decision, before.Runs[0].Loads.Length));
        Assert.Equal("ready_for_review", await p.Stage());

        var after = (await (await p.Decide("approved", " Looks right ")).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ReviewView>(Ct))!.Runs[0];
        Assert.Equal(("approved", "Looks right", "queued"), (after.Decision, after.Comment, Assert.Single(after.Loads).Status));
        (await p.Decide("approved")).EnsureSuccessStatusCode(); // a second press changes nothing
        Assert.Single((await p.Get()).Runs[0].Loads);
        Assert.Equal("approved", await p.Stage());
        Assert.Equal(p.User, await ApiFixture.ScalarAsync<Guid>("select reviewer_id from app.reviews where run_id = $1", p.Run));
        await Refused(HttpStatusCode.Conflict, "already_decided", await p.Decide("rejected", "No"));
    }

    [Fact]
    public async Task Rejecting_needs_a_reason_and_loads_nothing()
    {
        var p = await Prepare();
        await Refused(HttpStatusCode.BadRequest, "comment_required", await p.Decide("rejected", "  "));
        await Refused(HttpStatusCode.BadRequest, "comment_too_long", await p.Decide("rejected", new string('x', 1001)));
        await Refused(HttpStatusCode.BadRequest, "invalid_comment", await p.Decide("rejected", "a\0b"));
        await Refused(HttpStatusCode.BadRequest, "invalid_decision", await p.Decide("loaded"));
        await Refused(HttpStatusCode.BadRequest, "invalid_decision", await p.Decide(null));
        Assert.Null((await p.Get()).Runs[0].Decision);
        (await p.Decide("rejected", "Wrong month")).EnsureSuccessStatusCode();
        var run = (await p.Get()).Runs[0];
        Assert.Equal(("rejected", "Wrong month", 0), (run.Decision, run.Comment, run.Loads.Length));
        Assert.Equal("rejected", await p.Stage());
        await Refused(HttpStatusCode.Conflict, "not_failed", await p.Http.PostAsJsonAsync($"/api/batches/{p.Batch}/load/retry", new { revision = 1 }, Ct));
    }

    [Fact]
    public async Task Only_a_listed_owner_can_decide_and_a_stranger_sees_nothing()
    {
        var p = await Prepare(approver: false);
        Assert.False((await p.Get()).CanDecide);
        await Refused(HttpStatusCode.Forbidden, "not_approver", await p.Decide("approved"));

        var stranger = p with { Http = (await Prepare()).Http }; // listed, but it isn't their batch
        await Refused(HttpStatusCode.NotFound, "not_found", await stranger.Http.GetAsync(p.Url, Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await stranger.Http.GetAsync($"{p.Url}/{p.Run}/customers", Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await stranger.Decide("approved"));
        await Refused(HttpStatusCode.NotFound, "not_found", await stranger.Http.PostAsJsonAsync($"/api/batches/{p.Batch}/load/retry", new { revision = 1 }, Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().PostAsJsonAsync(p.Url, new { revision = 1, runId = p.Run, decision = "approved" }, Ct)).StatusCode);
        Assert.Equal(0L, await ApiFixture.ScalarAsync<long>("select count(*) from app.reviews where run_id = $1", p.Run));
    }

    [Fact]
    public async Task An_outdated_or_unfinished_result_cannot_be_decided()
    {
        var p = await Prepare();
        await Refused(HttpStatusCode.Conflict, "stale", await p.Decide("approved", revision: 2));
        await Refused(HttpStatusCode.Conflict, "stale", await p.Decide("approved", run: Guid.NewGuid()));
        (await p.Http.PostAsJsonAsync($"/api/batches/{p.Batch}/revise", new { revision = 1 }, Ct)).EnsureSuccessStatusCode();
        await Refused(HttpStatusCode.Conflict, "stale", await p.Decide("approved"));
        await Refused(HttpStatusCode.Conflict, "not_ready", await (await Prepare(status: "failed")).Decide("approved"));
    }

    [Fact]
    public async Task Approve_and_reject_at_the_same_moment_leave_one_decision()
    {
        var p = await Prepare();
        var answers = await Task.WhenAll(p.Decide("approved"), p.Decide("rejected", "No"), p.Decide("approved"), p.Decide("rejected", "No"));
        Assert.Equal(2, answers.Count(a => a.StatusCode == HttpStatusCode.OK)); // both presses of whichever came first
        Assert.Equal(2, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
        var run = (await p.Get()).Runs[0];
        Assert.Equal(run.Decision == "approved" ? 1 : 0, run.Loads.Length);
    }

    [Fact]
    public async Task A_failed_load_can_be_tried_again()
    {
        var p = await Prepare();
        (await p.Decide("approved")).EnsureSuccessStatusCode();
        await ApiFixture.ScalarAsync<Guid>("update app.loads set status = 'failed', outcome_message = 'It clashed.', finished_at = now() where batch_id = $1 returning id", p.Batch);
        Assert.Equal("load_failed", await p.Stage());
        var retry = () => p.Http.PostAsJsonAsync($"/api/batches/{p.Batch}/load/retry", new { revision = 1 }, Ct);
        (await retry()).EnsureSuccessStatusCode();
        (await retry()).EnsureSuccessStatusCode();
        Assert.Equal(["queued", "failed"], (await p.Get()).Runs[0].Loads.Select(l => l.Status));
    }

    private static async Task<RowsView> Rows(Prepared p, string query = "") => (await p.Http.GetFromJsonAsync<RowsView>($"{p.Url}/{p.Run}/customers{query}", Ct))!;

    [Fact]
    public async Task Every_received_row_is_shown_once_with_what_became_of_it_but_no_storage_path()
    {
        var p = await Prepare();
        var response = await p.Http.GetAsync($"{p.Url}/{p.Run}/customers", Ct);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var json = await response.Content.ReadAsStringAsync(Ct);
        var view = JsonSerializer.Deserialize<RowsView>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(["customer_id", "age", "gender", "region", "join_date"], view.Columns);
        Assert.Equal([(1, "changed"), (2, "unchanged"), (3, "set_aside"), (4, "changed"), (5, "duplicate")], view.Rows.Select(r => (r.Row, r.Kind)));
        Assert.Equal(new RowCounts(1, 2, 1, 1, ChangedValues: 4), view.Counts); // three values in row 1, and only spaces in row 4
        Assert.Equal(["C00001", "34", "F", "N.", "2020/01/15"], view.Rows[0].Before);
        Assert.Equal(["C00001", "34", "female", "North", "2020-01-15"], view.Rows[0].After!);
        Assert.Equal((" West ", "West"), (view.Rows[3].Before[3], view.Rows[3].After![3]));
        Assert.Equal(view.Rows[1].Before, view.Rows[1].After);
        var aside = view.Rows[2];
        Assert.Equal(("250", null, "out_of_range", "age", null), (aside.Before[1], aside.After, aside.Reason, aside.Column, aside.Proposed));
        Assert.Equal((null, null, "same as row 1"), (view.Rows[4].After, view.Rows[4].Column, view.Rows[4].Proposed));
        Assert.DoesNotContain("secret", json + await p.Http.GetStringAsync(p.Url, Ct));
        // One record that was written in two ways is a copy as well.
        api.Store.Files[$"secret/{p.Batch}/aside.csv"] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(api.Store.Files[$"secret/{p.Batch}/aside.csv"]).Replace("exact_duplicate", "same_after_cleaning"));
        Assert.Equal(("duplicate", "same_after_cleaning"), (await p.Http.GetFromJsonAsync<RowsView>($"{p.Url}/{p.Run}/customers?page=1&pageSize=5", Ct))!.Rows.Select(r => (r.Kind, r.Reason!)).Last());

        await Refused(HttpStatusCode.NotFound, "not_found", await p.Http.GetAsync($"{p.Url}/{p.Run}/policies", Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await p.Http.GetAsync($"{p.Url}/{p.Run}/passwords", Ct));
        api.Store.Files.Remove($"secret/{p.Batch}/clean.csv", out _);
        await Refused(HttpStatusCode.Conflict, "result_missing", await p.Http.GetAsync($"{p.Url}/{p.Run}/customers", Ct));
    }

    [Fact]
    public async Task Rows_can_be_shown_without_the_values_nobody_has_to_judge()
    {
        var p = await Prepare();
        await ApiFixture.ScalarAsync<Guid>( // cleaned, and waiting for the second approval
            """
            with r as (update app.runs set status = 'awaiting_output_review', finished_at = null, plan_version = 1 where id = $1 returning *),
                 p as (insert into app.plans (owner_id, run_id, version, origin, plan, hash, facts) select owner_id, id, 1, 'first', '{}', repeat('a', 64), '{}' from r returning run_id)
            insert into app.outputs (owner_id, run_id, plan_version, hash, manifest, artifacts) select r.owner_id, r.id, 1, repeat('d', 64), '{}', r.artifacts from r, p returning run_id
            """, p.Run);
        var rows = (await Rows(p, "?masked=true")).Rows;
        Assert.Equal(["•••", "•••", "F", "N.", "2020/01/15"], rows[0].Before);
        Assert.Equal(["•••", "•••", "female", "North", "2020-01-15"], rows[0].After!);
        Assert.Equal(["•••", "250", "•••", "•••", "•••"], rows[2].Before);
        Assert.All(rows[1].Before.Concat(rows[4].Before), v => Assert.Equal("•••", v));
        Assert.Equal("C00002", (await Rows(p)).Rows[1].Before[0]);
    }

    [Fact]
    public async Task Rows_come_in_pages_and_can_be_narrowed_to_one_kind()
    {
        var p = await Prepare();
        void Put(string name, string header, IEnumerable<string> rows) => api.Store.Files[$"secret/{p.Batch}/{name}"] = Encoding.UTF8.GetBytes($"{header}\n{string.Join('\n', rows)}\n");
        const string columns = "customer_id,age,gender,region,join_date";
        // Every tenth of 120 rows is set aside, and the row after it only loses a space.
        Put("in.csv", columns, Enumerable.Range(1, 120).Select(n => $"C{n:00000},{(n % 10 == 0 ? "" : "30")},male,{(n % 10 == 1 ? "East " : "East")},2020-01-01"));
        Put("clean.csv", columns + ",source_row", Enumerable.Range(1, 120).Where(n => n % 10 != 0).Select(n => $"C{n:00000},30,male,East,2020-01-01,{n}"));
        Put("aside.csv", columns + ",source_row,reason,failed_check,proposed", Enumerable.Range(1, 12).Select(n => $"C{n * 10:00000},,male,East,2020-01-01,{n * 10},missing,customers.age.missing,"));

        var pages = new[] { await Rows(p), await Rows(p, "?page=2"), await Rows(p, "?page=3"), await Rows(p, "?page=4") };
        Assert.Equal([50, 50, 20, 0], pages.Select(v => v.Rows.Count));
        Assert.Equal(Enumerable.Range(1, 120), pages.SelectMany(v => v.Rows).Select(r => r.Row));
        Assert.All(pages, v => Assert.Equal((120, new RowCounts(96, 12, 12, 0, 12)), (v.Total, v.Counts)));

        var unchanged = new[] { await Rows(p, "?show=unchanged"), await Rows(p, "?show=unchanged&page=2") };
        Assert.Equal((96, 50, 46), (unchanged[0].Total, unchanged[0].Rows.Count, unchanged[1].Rows.Count));
        Assert.All(unchanged.SelectMany(v => v.Rows), r => Assert.Equal(r.Before, r.After));
        Assert.Equal(Enumerable.Range(1, 12).Select(n => n * 10), (await Rows(p, "?show=set_aside")).Rows.Select(r => r.Row));

        foreach (var wrong in new[] { "?page=0", "?page=-1", "?show=everything" })
            await Refused(HttpStatusCode.BadRequest, "invalid_page", await p.Http.GetAsync($"{p.Url}/{p.Run}/customers{wrong}", Ct));
        Assert.Empty((await Rows(p, $"?page={int.MaxValue}")).Rows);
    }

    [Fact]
    public async Task A_compared_result_is_kept_for_its_owner_but_not_a_failed_or_a_big_one()
    {
        async Task<Prepared> Sized(long bytes)
        {
            var p = await Prepare();
            await ApiFixture.ScalarAsync<Guid>("update app.runs set artifacts = (select jsonb_agg(a || jsonb_build_object('bytes', $2)) from jsonb_array_elements(artifacts) a) where id = $1 returning id", p.Run, bytes);
            return p;
        }
        var p = await Sized(100);
        var aside = $"secret/{p.Batch}/aside.csv";
        api.Store.Files.Remove(aside, out var stored);
        await Refused(HttpStatusCode.Conflict, "result_missing", await p.Http.GetAsync($"{p.Url}/{p.Run}/customers", Ct));
        api.Store.Files[aside] = stored!;
        Assert.Equal(5, (await Rows(p)).Rows.Count);

        var big = await Sized(3 * 1024 * 1024); // two files of this size
        Assert.Equal(5, (await Rows(big)).Rows.Count);
        foreach (var path in api.Store.Files.Keys.Where(k => k.Contains($"{p.Batch}") || k.Contains($"{big.Batch}"))) api.Store.Files.Remove(path, out _);

        // Nothing is left to read, so these come from what was kept.
        Assert.Equal([1, 4], (await Rows(p, "?show=changed")).Rows.Select(r => r.Row));
        var masked = (await Rows(p, "?show=changed&masked=true")).Rows;
        Assert.NotEqual("C00004", masked[1].Before[0]);
        Assert.Equal("C00004", (await Rows(p, "?show=changed")).Rows[1].Before[0]); // hiding values doesn't change what is kept
        await Refused(HttpStatusCode.NotFound, "not_found", await api.ClientFor(Guid.NewGuid()).GetAsync($"{p.Url}/{p.Run}/customers", Ct));
        await Refused(HttpStatusCode.Conflict, "result_missing", await big.Http.GetAsync($"{big.Url}/{big.Run}/customers", Ct));
    }

    [Fact]
    public async Task A_result_that_loses_a_row_is_refused_and_other_users_get_nothing()
    {
        var p = await Prepare();
        foreach (var query in new[] { "", "?show=unchanged&page=1" })
            await Refused(HttpStatusCode.NotFound, "not_found", await api.ClientFor(Guid.NewGuid()).GetAsync($"{p.Url}/{p.Run}/customers{query}", Ct));
        var other = await Prepare();
        await Refused(HttpStatusCode.NotFound, "not_found", await other.Http.GetAsync($"{other.Url}/{p.Run}/customers", Ct)); // their own batch, somebody else's run
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync($"{p.Url}/{p.Run}/customers", Ct)).StatusCode);

        api.Store.Files[$"secret/{p.Batch}/aside.csv"] = Encoding.UTF8.GetBytes("customer_id,age,gender,region,join_date,source_row,reason,failed_check,proposed\n");
        await Refused(HttpStatusCode.Conflict, "result_inconsistent", await p.Http.GetAsync($"{p.Url}/{p.Run}/customers", Ct));
    }
}
