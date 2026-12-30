using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Verity.Api.Application;

namespace Verity.Api.Tests;

public class IngestionTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static readonly string[] AllThree = ["customers", "policies", "claims"];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Csv(string dataset, string note = "1") => dataset switch
    {
        "customers" => $"customer_id,age,gender,region,join_date\nC{note},34,F,North,2020-01-01\n",
        "policies" => $"policy_id,customer_id,type,premium,start_date,end_date\nP{note},C1,auto,100,2020-01-01,2021-01-01\n",
        _ => $"claim_id,policy_id,claim_date,amount,status\nL{note},P1,2020-02-02,50.00,paid\n",
    };

    /// <summary>One signed-in user working on one batch.</summary>
    private sealed class Session(ApiFixture api, Guid user)
    {
        public Guid User { get; } = user;
        public Guid Batch { get; } = Guid.NewGuid();
        public HttpClient Http { get; } = api.ClientFor(user);
        private string Url => $"/api/batches/{Batch}";

        public async Task<BatchView> Create(params string[] datasets) => await Ok(await Http.PutAsJsonAsync(Url, new { expectedDatasets = datasets }, Ct));
        public async Task<BatchView> Get() => await Ok(await Http.GetAsync(Url, Ct));
        public async Task<BatchSummary> Listed() => (await Http.GetFromJsonAsync<BatchSummary[]>("/api/batches", Ct))!.Single(b => b.Id == Batch);
        public Task<HttpResponseMessage> Seal(int revision = 1) => Http.PostAsJsonAsync($"{Url}/seal", new { revision }, Ct);
        public Task<HttpResponseMessage> Revise(int revision = 1) => Http.PostAsJsonAsync($"{Url}/revise", new { revision }, Ct);
        public Task<HttpResponseMessage> Complete(Guid upload) => Http.PostAsync($"{Url}/uploads/{upload}/complete", null, Ct);
        public Task<HttpResponseMessage> Request(string dataset, byte[] file, string name = "file.csv", string? sha = null, long? size = null) =>
            Http.PostAsJsonAsync($"{Url}/uploads", new { dataset, fileName = name, sizeBytes = size ?? file.Length, sha256 = sha ?? Convert.ToHexStringLower(SHA256.HashData(file)) }, Ct);

        public async Task<UploadTicket> Ticket(string dataset, string csv) => (await (await Request(dataset, Encoding.UTF8.GetBytes(csv))).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<UploadTicket>(Ct))!;

        /// <summary>What a browser does: ask for a URL, send the bytes there, confirm.</summary>
        public async Task<BatchView> Upload(string dataset, string? csv = null, string? storedInstead = null)
        {
            csv ??= Csv(dataset);
            var ticket = await Ticket(dataset, csv);
            if (ticket.UploadUrl is not null) Put(ticket, storedInstead ?? csv);
            return await Ok(await Complete(ticket.UploadId));
        }

        public void Put(UploadTicket ticket, string csv) => api.Store.Files[new Uri(ticket.UploadUrl!).AbsolutePath[1..]] = Encoding.UTF8.GetBytes(csv);
        public Task<long> Count(string table, string where = "true") => ApiFixture.ScalarAsync<long>($"select count(*) from app.{table} where batch_id = $1 and {where}", Batch);
    }

    private Session NewSession() => new(api, Guid.NewGuid());

    private static async Task<BatchView> Ok(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<BatchView>(Ct))!;
    }

    private static async Task Refused(HttpStatusCode status, string code, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    private static DatasetView Of(BatchView batch, string dataset) => batch.Datasets.Single(d => d.Dataset == dataset);

    // ---------- Uploads ----------

    [Theory, InlineData("customers"), InlineData("policies"), InlineData("claims")]
    public async Task Valid_file_is_accepted_with_one_event_and_one_email(string dataset)
    {
        var s = NewSession();
        await s.Create(AllThree);
        var batch = await s.Upload(dataset);

        Assert.Equal("valid", Of(batch, dataset).State);
        Assert.Equal(1, await s.Count("events", "type = 'upload_accepted'"));
        Assert.Equal(1, await s.Count("email_outbox", "status = 'pending' and recipient = 'owner@example.com'"));
        // The email's data is metadata only: no file name, storage path or row from the file.
        var payload = await ApiFixture.ScalarAsync<string>("select payload::text from app.email_outbox where batch_id = $1", s.Batch);
        Assert.DoesNotContain("2020-0", payload);
        Assert.DoesNotContain("incoming/", payload);
    }

    [Fact]
    public async Task Bad_requests_are_refused_before_anything_is_stored()
    {
        var s = NewSession();
        await s.Create("customers");
        var file = Encoding.UTF8.GetBytes(Csv("customers"));
        await Refused(HttpStatusCode.BadRequest, "file_type", await s.Request("customers", file, "data.xlsx"));
        await Refused(HttpStatusCode.BadRequest, "file_size", await s.Request("customers", file, size: 50 * 1024 * 1024 + 1));
        await Refused(HttpStatusCode.BadRequest, "file_size", await s.Request("customers", file, size: 0));
        await Refused(HttpStatusCode.BadRequest, "unknown_dataset", await s.Request("../secrets", file));
        await Refused(HttpStatusCode.BadRequest, "invalid_sha256", await s.Request("customers", file, sha: "abc"));
        await Refused(HttpStatusCode.Conflict, "dataset_not_expected", await s.Request("claims", file));
        Assert.Equal(0, await s.Count("uploads"));
    }

    [Theory]
    [InlineData("missing_column", "customer_id,age\nC1,34\n", null)]
    [InlineData("invalid_csv", "customer_id,age,gender,region,join_date\nC1,34\n", null)]
    [InlineData("sha256_mismatch", "customer_id,age,gender,region,join_date\nC1,34,F,North,2020-01-01\n", "customer_id,age,gender,region,join_date\nC1,99,F,North,2020-01-01\n")]
    [InlineData("size_mismatch", "customer_id,age,gender,region,join_date\nC1,34,F,North,2020-01-01\n", "customer_id,age,gender,region,join_date\nC1,34,F,North,2020-01-01\nextra")]
    [InlineData("size_mismatch", "customer_id,age,gender,region,join_date\nC1,34,F,North,2020-01-01\n", "customer_id")]
    public async Task Rejected_file_leaves_no_event_and_no_email_and_blocks_sealing(string code, string csv, string? stored)
    {
        var s = NewSession();
        await s.Create("customers");
        var batch = await s.Upload("customers", csv, stored);

        Assert.Equal("invalid", Of(batch, "customers").State);
        Assert.Equal(code, batch.Uploads.Single().RejectCode);
        Assert.Equal(0, await s.Count("events"));
        Assert.Equal(0, await s.Count("email_outbox"));
        await Refused(HttpStatusCode.Conflict, "missing_files", await s.Seal());
    }

    /// <summary>The worker reads the file the same way, so what the API found is stored with the upload.</summary>
    [Fact]
    public async Task A_file_with_other_column_names_is_accepted_and_says_how_it_was_read()
    {
        var s = NewSession();
        await s.Create("customers");
        var file = Of(await s.Upload("customers", "Cust No,Age,Sex,Area,Joined\nC00001,34,F,North,2020-01-01\n"), "customers").Current!;
        Assert.Equal("""[{"kind":"delimited","columns":5,"records":1,"separator":","}]""", file.Layout!.Value.GetProperty("formats").GetRawText());
        Assert.Null(Of(await s.Upload("customers"), "customers").Current!.Layout); // exactly Verity's own columns: nothing to say
    }

    [Fact]
    public async Task Failed_storage_upload_can_be_retried()
    {
        var s = NewSession();
        await s.Create("customers");
        var first = await s.Ticket("customers", Csv("customers"));
        await Refused(HttpStatusCode.Conflict, "file_not_arrived", await s.Complete(first.UploadId));

        var retry = await s.Ticket("customers", Csv("customers"));
        Assert.Equal(first.UploadId, retry.UploadId); // same file, same upload
        s.Put(retry, Csv("customers"));
        await Ok(await s.Complete(retry.UploadId));
        Assert.Equal(1, await s.Count("uploads"));
    }

    [Fact]
    public async Task Repeated_and_simultaneous_completions_count_once()
    {
        var s = NewSession();
        await s.Create("customers");
        var ticket = await s.Ticket("customers", Csv("customers"));
        s.Put(ticket, Csv("customers"));
        foreach (var response in await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => s.Complete(ticket.UploadId)))) await Ok(response);

        var again = await s.Ticket("customers", Csv("customers")); // the same file once more
        Assert.Null(again.UploadUrl);
        Assert.Equal(1, await s.Count("uploads"));
        Assert.Equal(1, await s.Count("events"));
        Assert.Equal(1, await s.Count("email_outbox"));
    }

    [Fact]
    public async Task New_version_supersedes_the_old_one_but_a_bad_version_does_not()
    {
        var s = NewSession();
        await s.Create("customers");
        var old = Of(await s.Upload("customers", Csv("customers", "1")), "customers").Current!;
        var batch = await s.Upload("customers", Csv("customers", "2"));
        var current = Of(batch, "customers").Current!;

        Assert.NotEqual(old.Id, current.Id);
        var replaced = batch.Uploads.Single(u => u.Id == old.Id);
        Assert.Equal(("superseded", (Guid?)current.Id), (replaced.Status, replaced.SupersededBy));

        batch = await s.Upload("customers", "customer_id\nC1\n");
        Assert.Equal(current.Id, Of(batch, "customers").Current!.Id);
        Assert.Equal(1, await s.Count("uploads", "status = 'valid'"));
    }

    [Fact]
    public async Task An_upload_overtaken_by_a_newer_one_cannot_be_completed()
    {
        var s = NewSession();
        await s.Create("customers");
        var slow = await s.Ticket("customers", Csv("customers", "1"));
        s.Put(slow, Csv("customers", "1"));
        await s.Upload("customers", Csv("customers", "2"));
        await Refused(HttpStatusCode.Conflict, "upload_superseded", await s.Complete(slow.UploadId));
    }

    // ---------- Batch lifecycle ----------

    [Fact]
    public async Task Files_arrive_in_any_order_and_the_batch_seals_when_complete()
    {
        var s = NewSession();
        Assert.Equal("collecting", (await s.Create(AllThree)).Status);
        var batch = await s.Upload("claims");
        Assert.Equal("waiting_for_dependencies", batch.Status);
        Assert.Equal(["policies"], Of(batch, "claims").WaitingFor);
        await Refused(HttpStatusCode.Conflict, "missing_files", await s.Seal());
        batch = await s.Upload("customers");
        Assert.Equal(["policies"], Of(batch, "claims").WaitingFor); // the early file was kept
        Assert.Equal("ready_to_seal", (await s.Upload("policies")).Status);

        batch = await Ok(await s.Seal());
        Assert.Equal("ready_for_processing", batch.Status);
        Assert.NotNull(batch.SealedAt);
        Assert.Equal(1, await s.Count("events", "type = 'batch_ready' and revision = 1 and jsonb_array_length(payload->'files') = 3"));
    }

    [Theory, InlineData("policies", "customers"), InlineData("claims", "policies")]
    public async Task A_dataset_whose_parent_is_neither_included_nor_loaded_cannot_be_sealed(string dataset, string parent)
    {
        var s = NewSession();
        await s.Create(dataset);
        Assert.Equal([parent], Of(await s.Upload(dataset), dataset).WaitingFor);
        await Refused(HttpStatusCode.Conflict, "missing_dependencies", await s.Seal());

        // Someone else's loaded data doesn't count. Your own does.
        await Loaded(Guid.NewGuid(), parent);
        await Refused(HttpStatusCode.Conflict, "missing_dependencies", await s.Seal());
        await Loaded(s.User, parent);
        Assert.Equal("ready_for_processing", (await Ok(await s.Seal())).Status);
    }

    private static Task<Guid> Loaded(Guid owner, string dataset) => ApiFixture.ScalarAsync<Guid>(
        "insert into app.batches (id, owner_id, status, expected_datasets, sealed_at) values (gen_random_uuid(), $1, 'loaded', array[$2], now()) returning id", owner, dataset);

    [Fact]
    public async Task Customers_alone_can_be_sealed_and_expected_datasets_can_change_while_open()
    {
        var s = NewSession();
        await s.Create(AllThree);
        await s.Upload("customers");
        Assert.Equal("ready_to_seal", (await s.Create("customers")).Status);
        await Ok(await s.Seal());
        await Refused(HttpStatusCode.Conflict, "batch_sealed", await s.Http.PutAsJsonAsync($"/api/batches/{s.Batch}", new { expectedDatasets = AllThree }, Ct));
    }

    [Fact]
    public async Task Preparation_shows_real_stages_of_the_current_revision_to_its_owner_only()
    {
        var s = NewSession();
        await s.Create("customers");
        await s.Upload("customers");
        var url = $"/api/batches/{s.Batch}/preparation";
        await Refused(HttpStatusCode.Conflict, "not_sealed", await s.Http.GetAsync(url, Ct));
        await Ok(await s.Seal());
        Assert.Equal("queued", (await s.Http.GetFromJsonAsync<PreparationView>(url, Ct))!.Status); // no worker has picked it up yet

        await ApiFixture.ScalarAsync<int>(
            """
            with r as (insert into app.runs (owner_id, batch_id, revision, status, attempt, files, artifacts, claim_token, plan_version, plan_hash)
                       select owner_id, id, revision, 'executing', 1, '[]', '[{"path": "preparation/secret-path"}]', gen_random_uuid(), 2, repeat('b', 64) from app.batches where id = $1 returning *),
            s as (insert into app.run_steps (owner_id, run_id, attempt, status, detail, finished_at)
                  select owner_id, id, 1, x.status, x.detail::jsonb, x.done from r, (values
                    ('verifying_inputs', '{"files": []}', now()),
                    ('profiling', '{"questions": 2}', now()),
                    ('profiling', '{"datasets": {"customers": {"rows": 9, "duplicate_rows": 1, "relationships": {}, "columns": {"age": {"problems": {"missing": 2}}, "region": {"problems": {}}}}}}', now()),
                    ('generating_rules', '{"hash": "' || repeat('a', 64) || '", "version": 1, "refused": [], "model": {"model": "m"}, "plan": {"rules": [{"id": "S01", "severity": "low"}]}}', now()),
                    ('repairing', '{"hash": "' || repeat('b', 64) || '", "version": 2, "plan": {"rules": [{"id": "S01", "severity": "low"}, {"id": "M02", "severity": "medium"}]}}', now()),
                    ('executing', null, null)) x(status, detail, done) returning 1)
            select count(*)::int from s
            """, s.Batch);
        var json = await s.Http.GetStringAsync(url, Ct);
        var view = JsonSerializer.Deserialize<PreparationView>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(["verifying_inputs", "profiling", "profiling", "generating_rules", "repairing", "executing"], view.Steps.Select(x => x.Status));
        Assert.Equal("{\"questions\":2}", view.Steps[1].Facts!.Value.GetRawText()); // it stopped to ask about columns, so nothing was counted
        Assert.Equal((9, 3), (view.Steps[2].Facts!.Value.GetProperty("rows").GetInt32(), view.Steps[2].Facts!.Value.GetProperty("problems").GetInt32()));
        Assert.Null(view.Steps[5].FinishedAt);
        // The plan the run is using, not the first one, with each rule's severity as it was recorded.
        Assert.Equal((2, "low medium"), (view.PlanVersion, string.Join(' ', view.Rules!.Value.EnumerateArray().Select(r => r.GetProperty("severity").GetString()))));
        Assert.DoesNotContain("secret-path", json);
        Assert.DoesNotContain("claim", json, StringComparison.OrdinalIgnoreCase);

        await Refused(HttpStatusCode.NotFound, "not_found", await NewSession().Http.GetAsync(url, Ct));
        await Ok(await s.Http.PostAsJsonAsync($"/api/batches/{s.Batch}/revise", new { revision = 1 }, Ct));
        await Ok(await s.Seal(2));
        Assert.Equal("queued", (await s.Http.GetFromJsonAsync<PreparationView>(url, Ct))!.Status); // revision 1's run doesn't count any more
    }

    [Fact]
    public async Task Sealing_is_safe_when_repeated_or_simultaneous()
    {
        var s = NewSession();
        await s.Create("customers");
        await s.Upload("customers");
        foreach (var response in await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => s.Seal()))) await Ok(response);
        Assert.Equal(1, await s.Count("events", "type = 'batch_ready'"));
    }

    [Fact]
    public async Task Seal_racing_a_replacement_never_seals_a_file_that_then_changes()
    {
        var s = NewSession();
        await s.Create("customers");
        await s.Upload("customers", Csv("customers", "1"));
        var ticket = await s.Ticket("customers", Csv("customers", "2"));
        s.Put(ticket, Csv("customers", "2"));
        await Task.WhenAll(s.Seal(), s.Complete(ticket.UploadId));

        await Ok(await s.Seal());
        var sealedFile = await ApiFixture.ScalarAsync<string>("select payload->'files'->0->>'uploadId' from app.events where batch_id = $1 and type = 'batch_ready'", s.Batch);
        Assert.Equal(sealedFile, Of(await s.Get(), "customers").Current!.Id.ToString());
    }

    [Fact]
    public async Task Sealed_batch_refuses_uploads_until_revised_and_old_revisions_stay_dead()
    {
        var s = NewSession();
        await s.Create("customers");
        await s.Upload("customers", Csv("customers", "1"));
        var stale = await s.Ticket("customers", Csv("customers", "2")); // asked for in revision 1, never finished
        s.Put(stale, Csv("customers", "2"));
        await Refused(HttpStatusCode.Conflict, "not_sealed", await s.Revise());
        await Ok(await s.Seal());
        await Refused(HttpStatusCode.Conflict, "batch_sealed", await s.Request("customers", Encoding.UTF8.GetBytes(Csv("customers", "3"))));
        await Refused(HttpStatusCode.Conflict, "batch_sealed", await s.Complete(stale.UploadId));

        var batch = await Ok(await s.Revise());
        Assert.Equal((2, "ready_to_seal"), (batch.Revision, batch.Status)); // the accepted file carried over
        await Refused(HttpStatusCode.Conflict, "upload_superseded", await s.Complete(stale.UploadId));
        await Refused(HttpStatusCode.Conflict, "stale_revision", await s.Seal(1));
        await Refused(HttpStatusCode.Conflict, "stale_revision", await s.Revise(1));

        // The rule Phase 4 must use: an event counts only if its revision is still the batch's and the batch is ready.
        const string live = "select count(*) from app.events e join app.batches b on b.id = e.batch_id and b.revision = e.revision and b.status = 'ready_for_processing' where e.type = 'batch_ready' and b.id = $1";
        Assert.Equal(0, await ApiFixture.ScalarAsync<long>(live, s.Batch));
        await s.Upload("customers", Csv("customers", "3"));
        await Ok(await s.Seal(2));
        Assert.Equal(1, await ApiFixture.ScalarAsync<long>(live, s.Batch));
        Assert.Equal(2, await s.Count("events", "type = 'batch_ready'"));
    }

    private static Task<object> Hold(Guid batch, string reason = "Kept as test evidence.") => ApiFixture.ScalarAsync<object>("select app.hold_batch($1, $2)", batch, reason);

    [Fact]
    public async Task A_batch_on_hold_says_why_and_refuses_every_change()
    {
        var s = NewSession();
        await s.Create("customers", "policies");
        await s.Upload("customers");
        var started = await s.Ticket("policies", Csv("policies"));
        s.Put(started, Csv("policies"));
        await Hold(s.Batch);

        var batch = await s.Get();
        Assert.Equal(("on_hold", "Kept as test evidence.", 1), (batch.Status, batch.HeldReason, batch.Uploads.Count(u => u.Status == "valid")));
        Assert.Equal("on_hold", (await s.Listed()).Status);
        await Refused(HttpStatusCode.Conflict, "batch_on_hold", await s.Seal());
        await Refused(HttpStatusCode.Conflict, "batch_on_hold", await s.Request("customers", Encoding.UTF8.GetBytes(Csv("customers", "2"))));
        await Refused(HttpStatusCode.Conflict, "batch_on_hold", await s.Complete(started.UploadId)); // it was on its way when the hold came
        await Refused(HttpStatusCode.Conflict, "batch_on_hold", await s.Http.PutAsJsonAsync($"/api/batches/{s.Batch}", new { expectedDatasets = new[] { "customers" } }, Ct));
        await Refused(HttpStatusCode.Conflict, "not_sealed", await s.Revise());

        var activity = (await s.Http.GetFromJsonAsync<BatchActivity>($"/api/batches/{s.Batch}/activity", Ct))!;
        Assert.Equal(("on_hold", "files", "Kept as test evidence."), (activity.Now.State, activity.Now.Stage, activity.Now.Message));
        Assert.Equal("on_hold", activity.Stages[0].State);
        Assert.All(activity.Stages.Skip(1), x => Assert.Equal("pending", x.State));
        Assert.Equal("Kept as test evidence.", Assert.Single(activity.History.Entries, e => e.Type == "batch_held").Message);
        Assert.Equal((1, 1), (await s.Count("events", "type = 'upload_accepted'"), await s.Count("email_outbox"))); // a hold sends nothing

        await ApiFixture.ScalarAsync<object>("select app.release_batch($1, 'Needed after all.')", s.Batch);
        await Ok(await s.Complete(started.UploadId));
        Assert.Equal("ready_for_processing", (await Ok(await s.Seal())).Status);
    }

    [Fact]
    public async Task A_hold_and_a_finish_at_the_same_moment_never_both_win()
    {
        for (var round = 0; round < 10; round++)
        {
            var s = NewSession();
            await s.Create("customers");
            await s.Upload("customers");
            var held = Task.Run(async () =>
            {
                try { await Hold(s.Batch); return true; }
                catch (PostgresException e) when (e.MessageText.Contains("only an open batch")) { return false; }
            }, Ct);
            var finished = await s.Seal();
            if (await held) await Refused(HttpStatusCode.Conflict, "batch_on_hold", finished);
            else await Ok(finished);
            Assert.Equal((await held ? 1 : 0, await held ? 0 : 1), (await s.Count("events", "type = 'batch_held'"), await s.Count("events", "type = 'batch_ready'")));
        }
    }

    [Fact]
    public async Task Creating_the_same_batch_twice_makes_one_batch()
    {
        var s = NewSession();
        await s.Create("customers");
        await s.Create("customers");
        var list = await s.Http.GetFromJsonAsync<BatchSummary[]>("/api/batches", Ct);
        Assert.Equal(s.Batch, Assert.Single(list!).Id);
        await Refused(HttpStatusCode.BadRequest, "invalid_datasets", await s.Http.PutAsJsonAsync($"/api/batches/{Guid.NewGuid()}", new { expectedDatasets = new[] { "people" } }, Ct));
    }

    // ---------- The list ----------

    private static string States(BatchSummary b) => $"{b.Status}: {string.Join(" ", b.Datasets.Select(d => d.Expected ? d.State + (d.WaitingFor.Length > 0 ? "*" : "") : "-"))}";

    /// <summary>The list must tell the same story as the batch page.</summary>
    private static async Task<string> SameInBoth(Session s)
    {
        var (listed, opened) = (await s.Listed(), await s.Get());
        Assert.Equal(opened.Status, listed.Status);
        Assert.Equal(opened.Datasets.Select(d => (d.Dataset, d.Expected, d.State, string.Join(",", d.WaitingFor))), listed.Datasets.Select(d => (d.Dataset, d.Expected, d.State, string.Join(",", d.WaitingFor))));
        return States(listed);
    }

    [Fact]
    public async Task List_shows_each_files_state_from_missing_to_finished()
    {
        var s = NewSession();
        await s.Create("customers", "policies"); // * = waiting for the file it depends on
        Assert.Equal("collecting: missing missing* -", await SameInBoth(s));
        await s.Upload("policies");
        Assert.Equal("waiting_for_dependencies: missing valid* -", await SameInBoth(s));
        await s.Upload("customers", "customer_id,age\nC1,34\n");
        Assert.Equal("waiting_for_dependencies: invalid valid* -", await SameInBoth(s));

        await s.Ticket("customers", Csv("customers"));
        Assert.Equal("waiting_for_dependencies: uploading valid* -", States(await s.Listed()));
        await ApiFixture.ScalarAsync<Guid>("update app.uploads set created_at = now() - interval '11 minutes' where batch_id = $1 and status = 'receiving' returning id", s.Batch);
        Assert.Equal("waiting_for_dependencies: invalid valid* -", States(await s.Listed())); // its link has expired, so it isn't arriving any more

        await s.Upload("customers");
        Assert.Equal("ready_to_seal: valid valid -", await SameInBoth(s));
        await Ok(await s.Seal());
        Assert.Equal("ready_for_processing: valid valid -", await SameInBoth(s));
        Assert.NotNull((await s.Listed()).SealedAt);
    }

    [Fact]
    public async Task List_ignores_superseded_files_and_rejections_from_earlier_revisions()
    {
        var s = NewSession();
        await s.Create("customers", "policies");
        await s.Upload("customers", Csv("customers", "1"));
        await s.Upload("customers", Csv("customers", "2"));
        Assert.Equal(1, await s.Count("uploads", "status = 'superseded'"));
        await s.Upload("policies", "policy_id,customer_id\nP1,C1\n");
        Assert.Equal("collecting: valid invalid -", await SameInBoth(s));
        var files = (await s.Listed()).Datasets.Select(d => d.File).ToArray();
        Assert.Equal(Encoding.UTF8.GetByteCount(Csv("customers", "2")), files[0]!.SizeBytes);
        Assert.Contains("missing", files[1]!.RejectReason); // says why, without opening the batch
        Assert.Null(files[2]);

        await s.Create("customers");
        await Ok(await s.Seal());
        await Ok(await s.Revise());
        await s.Create("customers", "policies");
        Assert.Equal("collecting: valid missing -", await SameInBoth(s)); // the accepted file carried over, the old rejection didn't
        Assert.Null((await s.Listed()).Datasets[1].File);
        Assert.Equal(2, (await s.Listed()).Revision);

        await s.Ticket("policies", Csv("policies", "1"));
        await s.Ticket("policies", Csv("policies", "2")); // replaces the one above before it arrives
        await ApiFixture.ScalarAsync<Guid>("update app.uploads set created_at = now() - interval '11 minutes' where batch_id = $1 and status = 'receiving' returning id", s.Batch);
        Assert.Equal("collecting: valid missing -", States(await s.Listed()));
    }

    [Fact]
    public async Task List_counts_your_own_loaded_data_and_never_someone_elses()
    {
        var (a, b) = (NewSession(), NewSession());
        foreach (var s in new[] { a, b })
        {
            await s.Create("policies");
            await s.Upload("policies");
        }
        await Loaded(a.User, "customers");
        Assert.Equal("ready_to_seal: - valid -", States(await a.Listed()));
        Assert.Equal("waiting_for_dependencies: - valid* -", States(await b.Listed()));
        Assert.Equal(b.Batch, Assert.Single((await b.Http.GetFromJsonAsync<BatchSummary[]>("/api/batches", Ct))!).Id);
    }

    [Fact]
    public async Task List_reveals_no_storage_details()
    {
        var s = NewSession();
        await s.Create("customers");
        await s.Upload("customers");
        var body = JsonDocument.Parse(await s.Http.GetStringAsync("/api/batches", Ct)).RootElement[0];
        Assert.Equal(["id", "status", "revision", "expectedDatasets", "createdAt", "sealedAt", "datasets", "stage"], body.EnumerateObject().Select(p => p.Name));
        var dataset = body.GetProperty("datasets")[0];
        Assert.Equal(["dataset", "expected", "state", "waitingFor", "file"], dataset.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["fileName", "sizeBytes", "createdAt", "rejectReason"], dataset.GetProperty("file").EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task List_makes_the_same_number_of_queries_for_one_batch_and_for_many()
    {
        var user = Guid.NewGuid();
        async Task Add(int batches)
        {
            for (var i = 0; i < batches; i++)
            {
                var s = new Session(api, user);
                await s.Create(AllThree);
                await s.Upload("customers");
            }
        }

        await Add(1);
        var one = await QueriesToList(user, 1);
        await Add(11);
        Assert.Equal(3, one); // who the user is, the batches, their files
        Assert.Equal(one, await QueriesToList(user, 12));
    }

    /// <summary>Counts the commands Npgsql reports for this one request, told apart from other tests' by its trace id.</summary>
    private async Task<int> QueriesToList(Guid user, int expectedBatches)
    {
        var trace = ActivityTraceId.CreateRandom();
        var queries = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Npgsql" or "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a =>
            {
                if (a.Source.Name == "Npgsql" && a.TraceId == trace && a.TagObjects.Any(t => t.Key is "db.query.text" or "db.statement")) Interlocked.Increment(ref queries);
            },
        };
        ActivitySource.AddActivityListener(listener);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/batches");
        request.Headers.Add("traceparent", $"00-{trace}-{ActivitySpanId.CreateRandom()}-01");
        var response = await api.ClientFor(user).SendAsync(request, Ct);
        Assert.Equal(expectedBatches, (await response.Content.ReadFromJsonAsync<BatchSummary[]>(Ct))!.Length);
        return queries;
    }

    // ---------- Security ----------

    [Fact]
    public async Task Another_user_sees_nothing_and_changes_nothing()
    {
        var a = NewSession();
        await a.Create("customers");
        var ticket = await a.Ticket("customers", Csv("customers"));
        a.Put(ticket, Csv("customers"));
        await Ok(await a.Complete(ticket.UploadId));
        var email = await ApiFixture.ScalarAsync<Guid>("update app.email_outbox set status = 'dead', attempts = 5 where batch_id = $1 returning id", a.Batch);

        var b = api.ClientFor(Guid.NewGuid());
        var url = $"/api/batches/{a.Batch}";
        await Refused(HttpStatusCode.NotFound, "not_found", await b.GetAsync(url, Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await b.PutAsJsonAsync(url, new { expectedDatasets = AllThree }, Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await b.PostAsJsonAsync($"{url}/seal", new { revision = 1 }, Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await b.PostAsync($"{url}/uploads/{ticket.UploadId}/complete", null, Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await b.GetAsync($"{url}/notifications", Ct));
        await Refused(HttpStatusCode.NotFound, "not_found", await b.PostAsync($"/api/notifications/{email}/requeue", null, Ct));
        Assert.Empty((await b.GetFromJsonAsync<BatchSummary[]>("/api/batches", Ct))!);
        Assert.Equal(1, (await a.Get()).Revision);
    }

    [Fact]
    public async Task Tenant_comes_only_from_the_token()
    {
        var s = NewSession();
        var victim = Guid.NewGuid();
        await Ok(await s.Http.PutAsJsonAsync($"/api/batches/{s.Batch}?owner_id={victim}", new { expectedDatasets = new[] { "customers" }, ownerId = victim, owner_id = victim }, Ct));
        Assert.Equal(s.User, await ApiFixture.ScalarAsync<Guid>("select owner_id from app.batches where id = $1", s.Batch));
    }

    [Theory]
    [InlineData("https://site.test", true)]
    [InlineData("https://evil.test", false)]
    [InlineData("https://site.test.evil.test", false)]
    public async Task Only_the_hosted_site_may_call_from_another_address(string origin, bool allowed)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Options, "/api/batches");
        ask.Headers.Add("Origin", origin);
        ask.Headers.Add("Access-Control-Request-Method", "GET");
        ask.Headers.Add("Access-Control-Request-Headers", "authorization");
        using var refused = new HttpRequestMessage(HttpMethod.Get, "/api/batches");  // no token: the site must still be able to read the 401
        refused.Headers.Add("Origin", origin);
        var client = api.CreateClient();
        foreach (var reply in new[] { await client.SendAsync(ask, Ct), await client.SendAsync(refused, Ct) })
        {
            Assert.Equal(allowed ? [origin] : [], reply.Headers.TryGetValues("Access-Control-Allow-Origin", out var to) ? to : []);
            Assert.False(reply.Headers.Contains("Access-Control-Allow-Credentials"));
        }
    }

    /// <summary>The hosted website has another address than the API, so its browser asks first. What isn't on the list never arrives, and no test on one address sees that.</summary>
    [Fact]
    public async Task The_hosted_site_may_use_every_method_the_API_has()
    {
        var client = api.CreateClient();
        foreach (var method in api.Services.GetRequiredService<EndpointDataSource>().Endpoints.SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Distinct())
        {
            using var ask = new HttpRequestMessage(HttpMethod.Options, "/api/batches");
            ask.Headers.Add("Origin", "https://site.test");
            ask.Headers.Add("Access-Control-Request-Method", method);
            Assert.Contains(method, string.Join(",", (await client.SendAsync(ask, Ct)).Headers.GetValues("Access-Control-Allow-Methods")).Split(','));
        }
    }

    [Fact]
    public async Task Requests_without_a_valid_token_are_refused()
    {
        var user = Guid.NewGuid();
        var otherKey = new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = "test" };
        string[] bad =
        [
            "", "not-a-token", ApiFixture.Token(user, audience: "someone-else"), ApiFixture.Token(user, issuer: "https://evil.example"),
            ApiFixture.Token(user, minutes: -10), ApiFixture.Token(user, key: otherKey),
            ApiFixture.Token(user, key: new SymmetricSecurityKey(new byte[32]) { KeyId = "test" }),
        ];
        foreach (var token in bad)
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.ClientWith(token).GetAsync("/api/batches", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/batches", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.ClientWith(ApiFixture.Token(user, role: "anon")).GetAsync("/api/batches", Ct)).StatusCode);
    }

    [Fact]
    public void Every_endpoint_needs_a_sign_in_except_the_two_public_ones()
    {
        var open = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IAuthorizeData>() is null || e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => e.RoutePattern.RawText).Where(path => path?.StartsWith("/openapi/", StringComparison.Ordinal) != true); // only in development
        Assert.Equal(["/api/config", "/health"], open.Order());
    }

    [Fact]
    public async Task Storage_path_is_built_from_ids_and_ignores_the_file_name()
    {
        var s = NewSession();
        await s.Create("customers");
        var response = await s.Request("customers", Encoding.UTF8.GetBytes(Csv("customers")), "../../processed/evil.csv");
        var ticket = (await response.Content.ReadFromJsonAsync<UploadTicket>(Ct))!;
        Assert.Equal($"/incoming/{s.User}/{s.Batch}/r1/{ticket.UploadId}.csv", new Uri(ticket.UploadUrl!).AbsolutePath);
        Assert.Contains("expires=600", ticket.UploadUrl);
    }

    [Fact]
    public async Task Unexpected_errors_and_logs_reveal_nothing_private()
    {
        var s = NewSession();
        await s.Create("customers");
        await s.Upload("customers", Csv("customers", "PRIVATE-ROW"));
        var ticket = await s.Ticket("customers", Csv("customers", "2"));
        api.Store.Failure = new HttpRequestException("internal-host refused");
        try
        {
            var response = await s.Complete(ticket.UploadId);
            await Refused(HttpStatusCode.ServiceUnavailable, "service_unavailable", response);
            Assert.DoesNotContain("internal-host", await response.Content.ReadAsStringAsync(Ct));
        }
        finally { api.Store.Failure = null; }
        Assert.DoesNotContain("PRIVATE-ROW", api.Logs.Text);
        Assert.DoesNotContain("test-only", api.Logs.Text); // the database password
        Assert.DoesNotContain("storage.test", api.Logs.Text); // signed URLs
    }

    // ---------- Notifications ----------

    [Fact]
    public async Task If_the_email_cannot_be_queued_the_file_is_not_accepted_either()
    {
        var s = NewSession();
        await s.Create("customers");
        var ticket = await s.Ticket("customers", Csv("customers"));
        s.Put(ticket, Csv("customers"));
        using var broken = api.WithWebHostBuilder(b => b.UseSetting("NOTIFY_EMAIL_TO", ""));
        var client = broken.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", ApiFixture.Token(s.User));

        await Refused(HttpStatusCode.InternalServerError, "internal_error", await client.PostAsync($"/api/batches/{s.Batch}/uploads/{ticket.UploadId}/complete", null, Ct));
        Assert.Equal(1, await s.Count("uploads", "status = 'receiving'"));
        Assert.Equal(0, await s.Count("events"));

        await Ok(await s.Complete(ticket.UploadId)); // and the same upload succeeds once the problem is fixed
        Assert.Equal(1, await s.Count("email_outbox"));
    }

    [Fact]
    public async Task Requeue_restarts_a_dead_email_and_keeps_its_history()
    {
        var s = NewSession();
        await s.Create("customers");
        await s.Upload("customers");
        var id = await ApiFixture.ScalarAsync<Guid>("select id from app.email_outbox where batch_id = $1", s.Batch);
        await Refused(HttpStatusCode.Conflict, "not_dead", await s.Http.PostAsync($"/api/notifications/{id}/requeue", null, Ct));

        await ApiFixture.ScalarAsync<Guid>("update app.email_outbox set status = 'dead', attempts = 5, last_error = 'timeout', dead_at = now() where id = $1 returning id", id);
        Assert.Equal(HttpStatusCode.NoContent, (await s.Http.PostAsync($"/api/notifications/{id}/requeue", null, Ct)).StatusCode);

        var row = Assert.Single((await s.Http.GetFromJsonAsync<NotificationView[]>($"/api/batches/{s.Batch}/notifications", Ct))!);
        Assert.Equal(("pending", 0, "timeout"), (row.Status, row.Attempts, row.LastError));
        Assert.Equal(1, await s.Count("events", "type = 'notification_requeued' and payload->>'previousAttempts' = '5' and payload->>'previousError' = 'timeout'"));
    }

    [Fact]
    public async Task Forty_requests_at_once_wait_for_a_connection_instead_of_failing()
    {
        var client = api.ClientFor(Guid.NewGuid());
        var responses = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => client.GetAsync("/api/batches", TestContext.Current.CancellationToken)));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }
}
