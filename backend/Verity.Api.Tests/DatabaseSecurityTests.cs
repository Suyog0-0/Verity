using Microsoft.Extensions.Configuration;
using Npgsql;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>Checks the database's own defences, as each login role, without the API in front.</summary>
public class DatabaseSecurityTests
{
    private static async Task<object?> RunAsync(string role, string sql, Guid? user = null)
    {
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString(role));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        if (user is not null)
            await new NpgsqlCommand($"select set_config('app.user_id', '{user}', true)", connection).ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return await new NpgsqlCommand(sql, connection).ExecuteScalarAsync(TestContext.Current.CancellationToken); // never commits
    }

    private static async Task DeniedAsync(string role, string sql, Guid? user = null) =>
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => RunAsync(role, sql, user))).SqlState);

    [Fact]
    public async Task Rows_are_invisible_without_the_right_user()
    {
        var owner = Guid.NewGuid();
        await ApiFixture.ScalarAsync<Guid>("insert into app.batches (id, owner_id, expected_datasets) values (gen_random_uuid(), $1, array['customers']) returning id", owner);
        Assert.Equal(1L, await RunAsync("verity_api", "select count(*) from app.batches", owner));
        Assert.Equal(0L, await RunAsync("verity_api", "select count(*) from app.batches", Guid.NewGuid()));
        Assert.Equal(0L, await RunAsync("verity_api", "select count(*) from app.batches")); // no user set: nothing, not everything
        await DeniedAsync("verity_api", $"insert into app.batches (id, owner_id, expected_datasets) values (gen_random_uuid(), '{owner}', array['customers'])", Guid.NewGuid());
        await DeniedAsync("verity_api", "update app.batches set status = 'loaded', sealed_at = now()", owner); // Phase 5's job
    }

    [Theory]
    [InlineData("verity_api", TenantDb.MaxConnections, 3)]
    [InlineData("verity_reader", AskDb.MaxConnections, 2)]
    public async Task Copies_of_the_API_fit_in_the_connection_limit(string role, int each, int copies) =>
        Assert.InRange(each * copies, 1, await ApiFixture.ScalarAsync<int>("select rolconnlimit from pg_roles where rolname = $1", role));

    [Fact]
    public async Task Revision_can_never_go_back()
    {
        var owner = Guid.NewGuid();
        await ApiFixture.ScalarAsync<Guid>("insert into app.batches (id, owner_id, revision, expected_datasets) values (gen_random_uuid(), $1, 3, array['customers']) returning id", owner);
        var error = await Assert.ThrowsAsync<PostgresException>(() => RunAsync("verity_api", "update app.batches set revision = 2", owner));
        Assert.Contains("cannot go back", error.MessageText);
    }

    [Fact]
    public async Task Roles_have_only_the_access_they_need()
    {
        var user = Guid.NewGuid();
        foreach (var table in new[] { "batches", "uploads", "events", "email_outbox", "runs", "run_steps", "approvers", "reviews", "loads", "staging", "email_attempts" })
        {
            await DeniedAsync("verity_api", $"delete from app.{table}", user);
            await DeniedAsync("verity_worker", $"select * from app.{table}");
        }
        await DeniedAsync("verity_api", "update app.events set type = 'batch_ready'", user);
        await DeniedAsync("verity_api", "update app.batches set owner_id = gen_random_uuid()", user);
        await DeniedAsync("verity_api", "select worker_api.claim_outbox()", user);
        await DeniedAsync("verity_api", "select worker_api.claim_run()", user);
        await DeniedAsync("verity_api", "select worker_api.claim_batch_run(gen_random_uuid())", user);
        await DeniedAsync("verity_api", "update app.runs set status = 'ready_for_review'", user);
        await DeniedAsync("verity_api", "insert into app.run_steps (owner_id, run_id, attempt, status) values (gen_random_uuid(), gen_random_uuid(), 1, 'storing')", user);
        await DeniedAsync("verity_api", "select artifacts, claim_token from app.runs", user);
        foreach (var table in new[] { "customers", "policies", "claims", "load_log" })
        {
            await DeniedAsync("verity_api", $"select * from analytics.{table}", user);
            await DeniedAsync("verity_worker", $"select * from analytics.{table}");
        }
        await DeniedAsync("verity_api", "insert into app.approvers (user_id) values (gen_random_uuid())", user);
        await DeniedAsync("verity_api", "insert into app.reviews (owner_id, batch_id, revision, run_id, reviewer_id, decision, snapshot) select gen_random_uuid(), gen_random_uuid(), 1, gen_random_uuid(), gen_random_uuid(), 'approved', '{}'", user);
        await DeniedAsync("verity_api", "select snapshot from app.reviews", user);
        await DeniedAsync("verity_api", "update app.loads set status = 'loaded'", user);
        await DeniedAsync("verity_api", "select worker_api.load_batch(gen_random_uuid(), gen_random_uuid())", user);
        await DeniedAsync("verity_api", "select app.claim_load(null)", user);
        await DeniedAsync("verity_api", "update app.email_attempts set result = 'accepted'", user);
        await DeniedAsync("verity_api", "insert into app.email_attempts (owner_id, email_id, attempt) values (gen_random_uuid(), gen_random_uuid(), 1)", user);
        await DeniedAsync("verity_api", "select claim_token from app.loads", user);
        await DeniedAsync("verity_api", "select * from app.workers", user);
        await DeniedAsync("verity_worker", "select * from app.worker_status()");
        await DeniedAsync("verity_worker", "select app.decide_review(gen_random_uuid(), 1, gen_random_uuid(), 'approved', '')");
        await DeniedAsync("verity_worker", "select app.retry_load(gen_random_uuid(), 1)");
        await DeniedAsync("verity_worker", "select app.review_files(gen_random_uuid())");
        // Answers and approvals are only written by the functions that check them, never directly and never by a worker.
        foreach (var table in new[] { "questions", "answers", "plans", "approvals", "outputs" })
        {
            await DeniedAsync("verity_api", $"insert into app.{table} default values", user);
            await DeniedAsync("verity_api", $"delete from app.{table}", user);
            await DeniedAsync("verity_worker", $"select * from app.{table}");
        }
        await DeniedAsync("verity_api", "update app.approvals set decision = 'approved', invalidated_at = null", user);
        await DeniedAsync("verity_api", "update app.runs set plan_hash = ''", user);
        await DeniedAsync("verity_api", "select app.withdraw_approval(gen_random_uuid(), 'new_plan')", user);
        await DeniedAsync("verity_worker", "select app.answer_question(gen_random_uuid(), gen_random_uuid(), '{}', null)");
        await DeniedAsync("verity_worker", "select app.submit_answers(gen_random_uuid(), gen_random_uuid())");
        await DeniedAsync("verity_worker", "select app.decide_plan(gen_random_uuid(), gen_random_uuid(), 1, '', 'approved', '')");
        await DeniedAsync("verity_worker", "select app.decide_output(gen_random_uuid(), gen_random_uuid(), '', 'approved', '')");
        await DeniedAsync("verity_api", "select artifacts from app.outputs", user); // the storage paths
        await DeniedAsync("verity_api", "select worker_api.submit_output(gen_random_uuid(), gen_random_uuid(), '{}', '', '[]')", user);
        await DeniedAsync("verity_worker", "select app.close_run(gen_random_uuid(), 'failed', '', '')");
    }

    [Fact]
    public async Task Every_table_forces_rls_and_every_privileged_function_is_locked_down()
    {
        const string tables = "select count(*) from pg_class where relnamespace in ('app'::regnamespace, 'analytics'::regnamespace) and relkind = 'r'";
        Assert.Equal(22L, await ApiFixture.ScalarAsync<long>(tables));
        Assert.Equal(22L, await ApiFixture.ScalarAsync<long>(tables + " and relrowsecurity and relforcerowsecurity"));
        Assert.Equal(0L, await ApiFixture.ScalarAsync<long>(
            """
            select count(*) from pg_proc p where p.pronamespace in ('app'::regnamespace, 'worker_api'::regnamespace, 'ask'::regnamespace, 'analytics'::regnamespace)
               and (not coalesce(p.proconfig @> array['search_path=""'], false)
                    or has_function_privilege('anon', p.oid, 'execute') or has_function_privilege('authenticated', p.oid, 'execute')
                    or (p.prosecdef and p.proowner <> 'verity_fn_owner'::regrole))
            """));
        Assert.Equal(0L, await ApiFixture.ScalarAsync<long>("select count(*) from pg_roles where rolname like 'verity%' and (rolsuper or rolbypassrls or rolcreaterole or rolcreatedb)"));
        Assert.Equal(0L, await ApiFixture.ScalarAsync<long>("select count(*) from unnest(array['anon', 'authenticated', 'service_role']) r, unnest(array['app', 'worker_api', 'analytics', 'ask']) s where has_schema_privilege(r, s, 'usage')"));
    }

    [Fact]
    public void Upload_url_fixes_size_and_type_and_cannot_replace_a_file()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SUPABASE_S3_ENDPOINT"] = "https://storage.test/s3", ["SUPABASE_S3_REGION"] = "local",
            ["SUPABASE_S3_ACCESS_KEY_ID"] = "id", ["SUPABASE_S3_SECRET_ACCESS_KEY"] = "very-secret",
        }).Build();
        using var store = new SupabaseObjectStore(config);
        var url = store.SignUpload("incoming/a.csv", 10, TimeSpan.FromMinutes(10));
        Assert.StartsWith("https://storage.test/s3/verity-data/incoming/a.csv?", url);
        Assert.Contains("X-Amz-SignedHeaders=content-length%3Bcontent-type%3Bhost%3Bif-none-match", url);
        Assert.Contains("X-Amz-Expires=600", url);
        Assert.DoesNotContain("very-secret", url);
    }

    [Fact]
    public async Task Bucket_is_private_csv_only_and_capped_at_50_mb() =>
        Assert.True(await ApiFixture.ScalarAsync<bool>("select not public and file_size_limit = 52428800 and allowed_mime_types = array['text/csv'] from storage.buckets where id = 'verity-data'"));
}
