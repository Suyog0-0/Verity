using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Verity.Api.Application;
using Verity.Api.Infrastructure;
using static Verity.Api.Tests.AiGatewayTests;

namespace Verity.Api.Tests;

/// <summary>What is left at a provider, counted in the real database: supabase/migrations/20270103090000_ai_quota.sql. No provider, only fakes.</summary>
public sealed class QuotaTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private const string Good = """{"column":"region","kind":"code_list","values":["North"]}""", Secret = "SENTINEL Rose Miller C00017";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string NewPool() => Guid.NewGuid().ToString("N");

    /// <summary>One copy of the API: its own connections and its own memory. Nothing is shared with another one but the database.</summary>
    private sealed class Copy : IAsyncDisposable
    {
        private readonly NpgsqlDataSource _source;
        public AiGateway Gateway { get; }
        public Copy(ApiFixture api, IAiProvider provider, AiLimits limits, int maxOutput = 1_000, string? database = null)
        {
            _source = NpgsqlDataSource.Create((database ?? ApiFixture.ConnectionString("verity_api")) + ";Maximum Pool Size=3"); // the login allows 15
            var config = new ConfigurationBuilder().AddInMemoryCollection([KeyValuePair.Create("AI_ASK_ENABLED", (string?)"true")]).Build();
            var model = new AiModel(provider, new(provider.Name, limits, TimeProvider.System), maxOutput);
            Gateway = new(config, new(_source), new LoggerFactory([api.Logs]).CreateLogger<AiGateway>(), [new(AiPurpose.Ask, model)]) { Timeout = TimeSpan.FromSeconds(1) };
        }
        public Task<AiResult<Suggestion>> AskAsync(Guid? user = null, CancellationToken? ct = null)
        {
            var who = user ?? Guid.NewGuid();
            return Gateway.AskAsync<Suggestion>(who, new(AiPurpose.Ask, null, Guid.NewGuid(), Inputs.Raw(Secret, owner: who)), ct ?? Ct);
        }
        public ValueTask DisposeAsync() => _source.DisposeAsync();
    }

    /// <summary>Time passes for one account. The database's own clock can't be set, so everything it remembers becomes older.</summary>
    internal static Task<int> LaterAsync(string pool, TimeSpan time) => ApiFixture.ScalarAsync<int>(
        "with u as (update app.ai_quota_uses set created_at = created_at - $2 where pool = $1), p as (update app.ai_quota_pools set closed_until = closed_until - $2 where pool = $1) select 1", pool, time);

    /// <summary>Calls, tokens, and how many of them have a known size.</summary>
    private static async Task<string> UsedAsync(string pool) => await ApiFixture.ScalarAsync<string>("select count(*) || ' ' || coalesce(sum(tokens), 0) || ' ' || count(settled_at) from app.ai_quota_uses where pool = $1", $"fake:{pool}");

    // ---------- Shared, and kept ----------
    [Fact]
    public async Task Copies_of_the_API_share_one_count_and_a_restart_keeps_it()
    {
        var (fake, limits) = (new FakeProvider(Good), new AiLimits(NewPool(), 1e6, 1_000, RequestsPerDay: 3));
        await using (var one = new Copy(api, fake, limits))
        await using (var two = new Copy(api, fake, limits))
        {
            Assert.Null((await one.AskAsync()).Failure);
            Assert.Null((await two.AskAsync()).Failure);
            Assert.Null((await one.AskAsync()).Failure);
            Assert.Equal((AiFailure.NoRoom, AiFault.UsedUp), await two.AskAsync() is var r ? (r.Failure, r.Fault) : default);
        }
        await using var restarted = new Copy(api, fake, limits);
        Assert.Equal((AiFailure.NoRoom, AiFault.UsedUp), await restarted.AskAsync() is var after ? (after.Failure, after.Fault) : default);
        await using var elsewhere = new Copy(api, fake, limits with { Pool = NewPool() }); // another account
        Assert.Null((await elsewhere.AskAsync()).Failure);
        Assert.Equal((4, "3 138 3"), (fake.Calls, await UsedAsync(limits.Pool)));
    }

    /// <summary>Three copies and 60 people at the same moment. Whichever limit is the smallest, it holds.</summary>
    [Theory]
    [InlineData("requests of a day")]
    [InlineData("requests of a minute")]
    [InlineData("units of a day")]
    [InlineData("tokens of a minute")]
    public async Task Many_at_once_never_pass_a_limit(string what)
    {
        // No size comes back, so each call keeps its whole reservation
        var fake = new FakeProvider(_ => Task.FromResult(new AiReply(Good)));
        var limits = new AiLimits(NewPool(), 1e6, 1_000);
        limits = what switch
        {
            "requests of a day" => limits with { RequestsPerDay = 7 },
            "requests of a minute" => limits with { RequestsPerMinute = 7 },
            "units of a day" => limits with { UnitsPerDay = 20_000 },
            _ => limits with { TokensPerMinute = 20_000 },
        };
        Copy[] copies = [.. Enumerable.Range(0, 3).Select(_ => new Copy(api, fake, limits))];
        var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => Task.Run(() => copies[i % 3].AskAsync(), Ct)));
        foreach (var copy in copies) await copy.DisposeAsync();

        var used = (await UsedAsync(limits.Pool)).Split(' ').Select(int.Parse).ToArray();
        Assert.All(results, r => Assert.True(r.Failure is null or AiFailure.NoRoom, $"{r.Failure}"));
        Assert.Equal((fake.Calls, fake.Calls), (results.Count(r => r.Failure is null), used[0]));
        if (what.StartsWith("requests")) Assert.Equal(7, fake.Calls);
        else
        {
            var each = used[1] / used[0];
            Assert.InRange(used[1], 20_000 - each + 1, 20_000); // full, and not one more
        }
    }

    // ---------- Reserved, then corrected ----------
    [Theory]
    [InlineData("smaller", 46, 1)]
    [InlineData("larger", 9_000, 1)]
    [InlineData("no size", null, 0)]
    [InlineData("bad reply", 46, 1)]
    [InlineData("timeout", null, 0)]
    [InlineData("server error", null, 0)]
    [InlineData("connection lost", null, 0)]
    [InlineData("unknown error", null, 0)]
    [InlineData("person leaves", null, 0)]
    public async Task Only_a_size_from_the_provider_changes_a_reservation(string what, int? tokens, int settled)
    {
        using var leaves = new CancellationTokenSource();
        var fake = new FakeProvider(async ct =>
        {
            if (what == "person leaves") leaves.Cancel();
            if (what is "timeout" or "person leaves") await Task.Delay(Timeout.Infinite, ct);
            return what switch
            {
                "larger" => new AiReply(Good, 1_000, 8_000),
                "no size" => new AiReply(Good, 12, null), // half a size is none
                "bad reply" => new AiReply("{}", 12, 34),
                "server error" => throw new AiProviderException(AiFault.ServerError),
                "connection lost" => throw new AiProviderException(AiFault.Unreachable),
                "unknown error" => throw new InvalidOperationException(Secret),
                _ => new AiReply(Good, 12, 34),
            };
        });
        var limits = new AiLimits(NewPool(), 9_500, 1_000);
        await using var copy = new Copy(api, fake, limits);
        var call = copy.AskAsync(ct: leaves.Token);
        if (what == "person leaves") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call); else await call;

        var used = (await UsedAsync(limits.Pool)).Split(' ').Select(int.Parse).ToArray();
        Assert.Equal((1, settled), (used[0], used[2]));
        if (tokens is not null) Assert.Equal(tokens, used[1]); else Assert.InRange(used[1], 1_001, 4_000); // all of it: the provider may have done the work
        if (what == "larger") Assert.Equal(AiFailure.NoRoom, (await copy.AskAsync()).Failure); // more than was reserved counts as well
        Assert.DoesNotContain("SENTINEL", api.Logs.Text);
    }

    [Fact]
    public async Task What_a_provider_says_about_waiting_closes_the_account_for_every_copy()
    {
        var wait = (TimeSpan?)TimeSpan.FromSeconds(90);
        var (fault, answers) = (AiFault.RateLimited, false);
        var fake = new FakeProvider(_ => answers ? Task.FromResult(new AiReply(Good, 1, 1)) : throw new AiProviderException(fault, wait));
        var limits = new AiLimits(NewPool(), 1e6, 1_000);
        var pool = $"fake:{limits.Pool}";
        await using var one = new Copy(api, fake, limits);
        await using var two = new Copy(api, fake, limits);
        async Task<bool> Open() { answers = true; var open = (await two.AskAsync()).Failure is null; answers = false; return open; }

        await one.AskAsync(); Assert.False(await Open());
        await LaterAsync(pool, TimeSpan.FromSeconds(80)); Assert.False(await Open());
        await LaterAsync(pool, TimeSpan.FromSeconds(11)); Assert.True(await Open());
        wait = null; await one.AskAsync(); // no number: a minute
        await LaterAsync(pool, TimeSpan.FromSeconds(50)); Assert.False(await Open());
        await LaterAsync(pool, TimeSpan.FromSeconds(11)); Assert.True(await Open());
        wait = TimeSpan.FromDays(900); await one.AskAsync(); // never longer than a day
        await LaterAsync(pool, TimeSpan.FromHours(23.9)); Assert.False(await Open());
        await LaterAsync(pool, TimeSpan.FromHours(0.2)); Assert.True(await Open());
        fault = AiFault.UsedUp; await one.AskAsync(); // Cloudflare's code for the day: until 00:00 UTC
        Assert.True(await ApiFixture.ScalarAsync<bool>("select abs(extract(epoch from closed_until - (date_trunc('day', now(), 'UTC') + interval '1 day'))) < 5 from app.ai_quota_pools where pool = $1", pool));
        Assert.False(await Open());
    }

    // ---------- No count, no call ----------
    [Fact]
    public async Task Without_a_database_nobody_is_asked()
    {
        var fake = new FakeProvider(Good);
        await using var copy = new Copy(api, fake, new(NewPool(), 1e6, 1_000), database: "Host=127.0.0.1;Port=1;Database=postgres;Username=verity_api;Password=test-only");
        Assert.Equal((AiFailure.Internal, 0), ((await copy.AskAsync()).Failure, fake.Calls));
    }

    /// <summary>The record works and only the count doesn't. Then the record goes too, and the person loses none of their 50.</summary>
    [Fact]
    public async Task If_only_the_count_fails_nobody_is_asked_and_nothing_is_recorded()
    {
        var (fake, user, limits) = (new FakeProvider(Good), Guid.NewGuid(), new AiLimits(NewPool(), 1e6, 1_000));
        await using var copy = new Copy(api, fake, limits);
        const string right = "on function app.reserve_ai_quota(uuid, text, int, float8, float8, int, int, int)";
        await RunAsync($"revoke execute {right} from verity_api");
        try { Assert.Equal(AiFailure.Internal, (await copy.AskAsync(user)).Failure); }
        finally { await RunAsync($"grant execute {right} to verity_api"); }
        Assert.Equal((0, 0L, "0 0 0"), (fake.Calls, await CallsAsync(user), await UsedAsync(limits.Pool)));

        // Somebody holds the account, and the person leaves before it is free
        Assert.Null((await copy.AskAsync()).Failure);
        await using var other = new NpgsqlConnection(ApiFixture.ConnectionString("supabase_admin"));
        await other.OpenAsync(Ct);
        await using (await other.BeginTransactionAsync(Ct))
        {
            await other.ExecuteAsync("select 1 from app.ai_quota_pools where pool = $1 for update", Ct, $"fake:{limits.Pool}");
            using var leaves = new CancellationTokenSource(500);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy.AskAsync(user, leaves.Token));
        }
        Assert.Equal((1, 0L, "1 46 1"), (fake.Calls, await CallsAsync(user), await UsedAsync(limits.Pool)));
    }

    [Fact]
    public async Task The_limit_of_a_person_and_that_of_a_provider_count_apart()
    {
        var (fake, user, limits) = (new FakeProvider(Good), Guid.NewGuid(), new AiLimits(NewPool(), 1e6, 1_000, RequestsPerDay: 1));
        await using var copy = new Copy(api, fake, limits);
        Assert.Null((await copy.AskAsync()).Failure);
        Assert.Equal((AiFailure.NoRoom, 0L), ((await copy.AskAsync(user)).Failure, await CallsAsync(user))); // refused by the account: none of the person's 50
        await using var roomy = new Copy(api, fake, limits with { RequestsPerDay = 1_000 });
        await RunAsync($"insert into app.ai_calls (id, owner_id, purpose, correlation_id, provider, model, prompt_version) select gen_random_uuid(), '{user}', 'ask', gen_random_uuid(), 'fake', 'fake-1', 'test-1' from generate_series(1, 50)");
        Assert.Equal((AiFailure.LimitReached, "1 46 1"), ((await roomy.AskAsync(user)).Failure, await UsedAsync(limits.Pool))); // refused by the person's: none of the account's
    }

    // ---------- The functions by themselves ----------
    private static async Task RunAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString("supabase_admin"));
        await connection.OpenAsync(Ct);
        await connection.ExecuteAsync(sql, Ct);
    }
    private static Task<long> CallsAsync(Guid user) => ApiFixture.ScalarAsync<long>("select count(*) from app.ai_calls where owner_id = $1", user);
    private static async Task<object?> AsAsync(string sql, Guid user, string role = "verity_api")
    {
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString(role));
        await connection.OpenAsync(Ct);
        await connection.ExecuteAsync("select set_config('app.user_id', $1, false)", Ct, user.ToString());
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }
    private static async Task<Guid> StartAsync(Guid user)
    {
        var id = Guid.NewGuid();
        Assert.Equal("ok", await AsAsync($"select app.start_ai_call('{id}', 'ask', null, gen_random_uuid(), 'fake', 'fake-1', 'test-1')", user));
        return id;
    }
    private static Task<object?> ReserveAsync(Guid call, Guid user, string pool, int tokens, string limits = "1000, 5, 6, 500") =>
        AsAsync($"select app.reserve_ai_quota('{call}', 'fake:{pool}', {tokens}, {tokens}, {limits})", user);

    [Fact]
    public async Task Room_is_taken_before_a_call_and_moves_with_time()
    {
        var (user, pool) = (Guid.NewGuid(), NewPool());
        async Task<object?> Take(int tokens) => await ReserveAsync(await StartAsync(user), user, pool, tokens);
        Task Later(double minutes) => LaterAsync($"fake:{pool}", TimeSpan.FromMinutes(minutes));
        var first = await StartAsync(user);
        Assert.Equal("ok", await ReserveAsync(first, user, pool, 400));
        Assert.Equal("rate_limited", await Take(101)); // tokens of a minute
        Assert.Equal(true, await AsAsync($"select app.settle_ai_quota('{first}', 100, 100, null)", user));
        Assert.Equal("ok", await Take(400));
        await Later(1);
        Assert.Equal("ok", await Take(500)); // 1,000 of the day
        await Later(1);
        Assert.Equal("used_up", await Take(1));
        await Later(24 * 60 - 1.5); // the first two calls are more than a day old, the third isn't
        for (var i = 0; i < 5; i++) Assert.Equal("ok", await Take(1));
        Assert.Equal("used_up", await Take(1)); // six requests of a day
        await Later(1);
        Assert.Equal("ok", await Take(1));
        Assert.Equal("6 6 0", await UsedAsync(pool)); // and what is older than a day is gone
    }

    [Fact]
    public async Task A_call_counts_once_and_only_its_own_person_can_reserve_or_settle_it()
    {
        var (user, other, pool) = (Guid.NewGuid(), Guid.NewGuid(), NewPool());
        var call = await StartAsync(user);
        Assert.Equal("not_allowed", await ReserveAsync(call, other, pool, 10));
        Assert.Equal("not_allowed", await ReserveAsync(Guid.NewGuid(), user, pool, 10)); // no such call
        foreach (var limits in (string[])["null, 5, 6, 500", "0, 5, 6, 500", "1000, null, 6, 500", "1000, -1, 6, 500"]) Assert.Equal("not_allowed", await ReserveAsync(call, user, pool, 10, limits));
        Assert.Equal("ok", await ReserveAsync(call, user, pool, 10));
        Assert.Equal("duplicate", await ReserveAsync(call, user, pool, 10));
        Assert.Equal("duplicate", await ReserveAsync(call, user, NewPool(), 10)); // not at another account either
        Assert.Equal(false, await AsAsync($"select app.settle_ai_quota('{call}', 0, 0, null)", other));
        Assert.Equal(true, await AsAsync($"select app.settle_ai_quota('{call}', 7, 7, null)", user));
        Assert.Equal(false, await AsAsync($"select app.settle_ai_quota('{call}', 0, 0, null)", user)); // once
        Assert.Equal("1 7 1", await UsedAsync(pool));
        Assert.Equal(true, await AsAsync($"select app.finish_ai_call('{call}', 'succeeded', 1, 1, 1)", user));
        Assert.Equal("not_allowed", await ReserveAsync(call, user, pool, 10)); // it has ended

        // Two calls at the same time are told to wait. The shorter time doesn't open what the longer one closed
        Guid[] both = [await StartAsync(user), await StartAsync(user)];
        foreach (var each in both) Assert.Equal("ok", await ReserveAsync(each, user, pool, 10));
        foreach (var (each, seconds) in both.Zip([1_000, 10])) Assert.Equal(true, await AsAsync($"select app.settle_ai_quota('{each}', null, null, {seconds})", user));
        Assert.True(await ApiFixture.ScalarAsync<bool>("select closed_until > now() + interval '900 seconds' from app.ai_quota_pools where pool = $1", $"fake:{pool}"));
    }

    [Theory]
    [InlineData("verity_api", "select * from app.ai_quota_uses")]
    [InlineData("verity_api", "select * from app.ai_quota_pools")]
    [InlineData("verity_api", "delete from app.ai_quota_uses")]
    [InlineData("verity_api", "update app.ai_quota_pools set closed_until = null")]
    [InlineData("verity_worker", "select * from app.ai_quota_uses")]
    [InlineData("verity_reader", "select * from app.ai_quota_uses")]
    [InlineData("verity_worker", "select app.reserve_ai_quota(gen_random_uuid(), 'fake:x', 1, 1, 1, 1, 1, 1)")]
    [InlineData("verity_reader", "select app.settle_ai_quota(gen_random_uuid(), 1, 1, 1)")]
    public async Task Nobody_reads_or_writes_the_count_directly(string role, string sql) =>
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => AsAsync(sql, Guid.NewGuid(), role))).SqlState);

    /// <summary>A new column fails this until somebody has thought about it.</summary>
    [Fact]
    public async Task The_count_has_no_place_for_a_person_a_text_or_a_key()
    {
        Assert.Equal("ai_quota_pools.closed_until, ai_quota_pools.pool, ai_quota_uses.call_id, ai_quota_uses.created_at, ai_quota_uses.pool, ai_quota_uses.settled_at, ai_quota_uses.tokens, ai_quota_uses.units",
            await ApiFixture.ScalarAsync<string>("select string_agg(table_name || '.' || column_name, ', ' order by table_name, column_name) from information_schema.columns where table_schema = 'app' and table_name like 'ai_quota%'"));
        foreach (var bad in (string[])["gsk_AbC123", "a b", "", "main\n", new('a', 41)])
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AI_CLOUDFLARE_NEURONS_PER_DAY"] = "1", ["AI_CLOUDFLARE_REQUESTS_PER_MINUTE"] = "1", ["AI_CLOUDFLARE_POOL"] = bad }).Build();
            Assert.Null(AiLimits.Cloudflare(config));
        }
    }

    // ---------- The provider's health, in memory ----------
    private sealed class Clock : TimeProvider { public DateTimeOffset Now = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero); public override DateTimeOffset GetUtcNow() => Now; }

    [Fact]
    public void After_three_failures_one_call_at_a_time_tries_a_provider()
    {
        var clock = new Clock();
        var quota = new AiQuota("fake", new("x", 1, 1), clock);
        bool Open() => quota.Closed() is null;
        void Later(double seconds) => clock.Now = clock.Now.AddSeconds(seconds);
        foreach (var fault in (AiFault[])[AiFault.Busy, AiFault.Refused, AiFault.Rejected]) for (var i = 0; i < 4; i++) Assert.Null(quota.Failed(fault));
        Assert.True(Open());
        for (var i = 0; i < 3; i++) quota.Failed(null); // too slow three times: it rests
        Later(599); Assert.False(Open()); Later(1); Assert.True(Open()); Assert.False(Open());
        quota.Failed(AiFault.ServerError); Later(599); Assert.False(Open()); Later(1); // one failure is enough now
        Assert.True(Open()); quota.Worked(); Assert.True(Open()); Assert.True(Open());
        Assert.Equal(new(14, 40, 0), quota.Failed(AiFault.UsedUp));
        Assert.Equal(AiFault.UsedUp, new AiQuota("fake", null, clock).Closed()); // no limits, no call
    }

    // ---------- The migration ----------
    /// <summary>Back and forth again, in a transaction that is never saved. The calls of M1 stay as they are.</summary>
    [Fact]
    public async Task The_migration_can_be_undone_and_done_again()
    {
        const string All = """
            select jsonb_build_object(
              'calls', (select count(*) from app.ai_calls),
              'tables', (select jsonb_agg(jsonb_build_array(relname, relkind, relrowsecurity, relforcerowsecurity, relowner, relacl::text) order by relname) from pg_class where relnamespace = 'app'::regnamespace),
              'columns', (select jsonb_agg(jsonb_build_array(table_name, column_name, data_type, is_nullable) order by table_name, column_name) from information_schema.columns where table_schema = 'app'),
              'rules', (select jsonb_agg(jsonb_build_array(conname, pg_get_constraintdef(oid)) order by conrelid::regclass::text, conname) from pg_constraint where connamespace = 'app'::regnamespace),
              'policies', (select jsonb_agg(p order by tablename, policyname) from pg_policies p where schemaname = 'app'),
              'functions', (select jsonb_agg(jsonb_build_array(proname, prosrc, proowner, proacl::text) order by proname) from pg_proc where pronamespace = 'app'::regnamespace),
              'schema', (select nspacl::text from pg_namespace where nspname = 'app'))::text
            """;
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString("supabase_admin"));
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        async Task<object?> Run(string sql) { await using var command = new NpgsqlCommand(sql, connection); return await command.ExecuteScalarAsync(Ct); }
        var file = await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(Here())!, "../../supabase/migrations/20270103090000_ai_quota.sql"), Ct);
        var before = await Run(All);
        await Run(file.Split("-- To go back: ")[1].Split('\n')[0]); // what the file itself says
        Assert.Equal(0L, await Run("select (select count(*) from pg_class where relname like 'ai_quota%') + (select count(*) from pg_proc where proname like '%ai_quota')"));
        await Run("set role postgres");
        await Run(file);
        await Run("reset role");
        Assert.Equal(before, await Run(All));
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
