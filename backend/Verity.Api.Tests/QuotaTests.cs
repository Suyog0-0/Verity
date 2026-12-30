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
    /// <summary>Its name in the database. Each has a provider of its own, because a provider has only one account.</summary>
    private static string Full(string pool) => $"{pool[..20]}:{pool}";

    /// <summary>One copy of the API: its own connections and its own memory. Nothing is shared with another one but the database.</summary>
    private sealed class Copy : IAsyncDisposable
    {
        private readonly NpgsqlDataSource _source;
        public IAiGateway Gateway { get; }
        public Copy(ApiFixture api, IAiProvider provider, AiLimits limits, int maxOutput = 1_000, string? database = null)
        {
            _source = NpgsqlDataSource.Create((database ?? ApiFixture.ConnectionString("verity_api")) + ";Maximum Pool Size=3"); // the login allows 15
            var config = new ConfigurationBuilder().AddInMemoryCollection([KeyValuePair.Create("AI_ASK_ENABLED", (string?)"true")]).Build();
            var model = new AiModel(provider, new(limits.Pool[..20], limits, TimeProvider.System), maxOutput);
            AiRoute[] routes = [new(AiPurpose.Ask, model)];
            Gateway = new AiGateway(config, new(_source), new LoggerFactory([api.Logs]).CreateLogger<AiGateway>(), routes) { Timeout = TimeSpan.FromSeconds(1) }.SayingYes(routes);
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
        "with u as (update app.ai_quota_uses set created_at = created_at - $2 where pool = $1), p as (update app.ai_quota_pools set closed_until = closed_until - $2, paused_until = paused_until - $2, failures = array(select f - $2 from unnest(failures) f) where pool = $1) select 1", pool, time);

    /// <summary>Calls, tokens, and how many of them have a known size.</summary>
    private static async Task<string> UsedAsync(string pool) => await ApiFixture.ScalarAsync<string>("select count(*) || ' ' || coalesce(sum(tokens), 0) || ' ' || count(settled_at) from app.ai_quota_uses where pool = $1", Full(pool));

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
            "units of a day" => limits with { UnitsPerDay = 40_000 },
            _ => limits with { TokensPerMinute = 20_000 },
        };
        Copy[] copies = [.. Enumerable.Range(0, 3).Select(_ => new Copy(api, fake, limits))];
        var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => Task.Run(() => copies[i % 3].AskAsync(), Ct)));
        foreach (var copy in copies) await copy.DisposeAsync();

        var used = (await UsedAsync(limits.Pool)).Split(' ').Select(int.Parse).ToArray();
        Assert.All(results, r => Assert.True(r.Failure is null or AiFailure.NoRoom, $"{r.Failure} {api.Logs.Text[..Math.Min(600, api.Logs.Text.Length)]}"));
        Assert.Equal((fake.Calls, fake.Calls), (results.Count(r => r.Failure is null), used[0]));
        if (what.StartsWith("requests")) Assert.Equal(7, fake.Calls);
        else
        {
            var (sum, most) = what.StartsWith("units") ? (await ApiFixture.ScalarAsync<double>("select sum(units) from app.ai_quota_uses where pool = $1", Full(limits.Pool)), 40_000) : (used[1], 20_000);
            Assert.InRange(sum, most - sum / used[0] + 1, most); // full, and not one more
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
        var limits = new AiLimits(NewPool(), 1e6, 1_000);
        await using var copy = new Copy(api, fake, limits);
        var call = copy.AskAsync(ct: leaves.Token);
        if (what == "person leaves") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call); else await call;

        var used = (await UsedAsync(limits.Pool)).Split(' ').Select(int.Parse).ToArray();
        Assert.Equal((1, settled), (used[0], used[2]));
        if (tokens is not null) Assert.Equal(tokens, used[1]); else Assert.InRange(used[1], 1_001, 4_000); // all of it: the provider may have done the work
        if (what == "larger") Assert.Equal(AiFailure.NoRoom, (await copy.AskAsync()).Failure); // more than was reserved counts as well, and stops the account
        Assert.DoesNotContain("SENTINEL", api.Logs.Text);
    }

    [Fact]
    public async Task What_a_provider_says_about_waiting_closes_the_account_for_every_copy()
    {
        var wait = (TimeSpan?)TimeSpan.FromSeconds(90);
        var (fault, answers) = (AiFault.RateLimited, false);
        var fake = new FakeProvider(_ => answers ? Task.FromResult(new AiReply(Good, 1, 1)) : throw new AiProviderException(fault, wait));
        var limits = new AiLimits(NewPool(), 1e6, 1_000);
        var pool = Full(limits.Pool);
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
        const string right = "on function app.reserve_ai_quota(uuid, text, int, float8, float8, int, int, int, int, int)";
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
            await other.ExecuteAsync("select 1 from app.ai_quota_pools where pool = $1 for update", Ct, Full(limits.Pool));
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
    private static async Task RunAsync(string sql, string role = "supabase_admin")
    {
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString(role));
        await connection.OpenAsync(Ct);
        await connection.ExecuteAsync(sql, Ct);
    }
    private static Task<long> CallsAsync(Guid user) => ApiFixture.ScalarAsync<long>("select count(*) from app.ai_calls where owner_id = $1", user);
    private static async Task<object?> AsAsync(string sql, Guid user, string role = "verity_api")
    {
        // Not kept open afterwards: the login allows 15, and the next tests need them
        await using var connection = new NpgsqlConnection(ApiFixture.ConnectionString(role) + ";Pooling=false");
        await connection.OpenAsync(Ct);
        await connection.ExecuteAsync("select set_config('app.user_id', $1, false)", Ct, user.ToString());
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }
    private static async Task<Guid> StartAsync(Guid user)
    {
        var id = Guid.NewGuid();
        await Yes.SayAsync(user, (AiPurpose.Ask, "fake", "fake-1"));
        Assert.Equal("ok", await AsAsync($"select app.start_ai_call('{id}', 'ask', null, gen_random_uuid(), 'fake', 'fake-1', 'test-1')", user));
        return id;
    }
    private static Task<object?> ReserveAsync(Guid call, Guid user, string pool, int tokens, string limits = "1000, 5, 6, 500", string seconds = "60, 86400") =>
        AsAsync($"select app.reserve_ai_quota('{call}', '{Full(pool)}', {tokens}, {tokens}, {limits}, {seconds})", user);

    [Fact]
    public async Task Room_is_taken_before_a_call_and_moves_with_time()
    {
        var (user, pool) = (Guid.NewGuid(), NewPool());
        async Task<object?> Take(int tokens) => await ReserveAsync(await StartAsync(user), user, pool, tokens);
        Task Later(double minutes) => LaterAsync(Full(pool), TimeSpan.FromMinutes(minutes));
        var first = await StartAsync(user);
        Assert.Equal("ok", await ReserveAsync(first, user, pool, 400));
        Assert.Equal("rate_limited", await Take(101)); // tokens of a minute
        Assert.Equal(true, await AsAsync($"select app.settle_ai_quota('{first}', 100, 100, null, null)", user));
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
        Assert.Equal("9 1006 1", await UsedAsync(pool)); // older ones no longer count, but are kept in case a longer time is set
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
        Assert.Equal(false, await AsAsync($"select app.settle_ai_quota('{call}', 0, 0, null, null)", other));
        Assert.Equal(true, await AsAsync($"select app.settle_ai_quota('{call}', 7, 7, null, null)", user));
        Assert.Equal(false, await AsAsync($"select app.settle_ai_quota('{call}', 0, 0, null, null)", user)); // once
        Assert.Equal("1 7 1", await UsedAsync(pool));
        Assert.Equal(true, await AsAsync($"select app.finish_ai_call('{call}', 'succeeded', 1, 1, 1)", user));
        Assert.Equal("not_allowed", await ReserveAsync(call, user, pool, 10)); // it has ended

        // Two calls at the same time are told to wait. The shorter time doesn't open what the longer one closed
        Guid[] both = [await StartAsync(user), await StartAsync(user)];
        foreach (var each in both) Assert.Equal("ok", await ReserveAsync(each, user, pool, 10));
        foreach (var (each, seconds) in both.Zip([1_000, 10])) Assert.Equal(true, await AsAsync($"select app.settle_ai_quota('{each}', null, null, {seconds}, null)", user));
        Assert.True(await ApiFixture.ScalarAsync<bool>("select closed_until > now() + interval '900 seconds' from app.ai_quota_pools where pool = $1", Full(pool)));
    }

    [Theory]
    [InlineData("verity_api", "select * from app.ai_quota_uses")]
    [InlineData("verity_api", "select * from app.ai_quota_pools")]
    [InlineData("verity_api", "delete from app.ai_quota_uses")]
    [InlineData("verity_api", "update app.ai_quota_pools set closed_until = null")]
    [InlineData("verity_worker", "select * from app.ai_quota_uses")]
    [InlineData("verity_reader", "select * from app.ai_quota_uses")]
    [InlineData("verity_worker", "select app.reserve_ai_quota(gen_random_uuid(), 'fake:x', 1, 1, 1, 1, 1, 1, 60, 86400)")]
    [InlineData("verity_reader", "select app.settle_ai_quota(gen_random_uuid(), 1, 1, 1, null)")]
    public async Task Nobody_reads_or_writes_the_count_directly(string role, string sql) =>
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => AsAsync(sql, Guid.NewGuid(), role))).SqlState);

    /// <summary>A new column fails this until somebody has thought about it.</summary>
    [Fact]
    public async Task The_count_has_no_place_for_a_person_a_text_or_a_key()
    {
        Assert.Equal("ai_quota_pools.blocked, ai_quota_pools.closed_until, ai_quota_pools.failures, ai_quota_pools.paused_until, ai_quota_pools.pauses, ai_quota_pools.pool, ai_quota_pools.trial, ai_quota_uses.call_id, ai_quota_uses.created_at, ai_quota_uses.pool, ai_quota_uses.settled_at, ai_quota_uses.tokens, ai_quota_uses.units",
            await ApiFixture.ScalarAsync<string>("select string_agg(table_name || '.' || column_name, ', ' order by table_name, column_name) from information_schema.columns where table_schema = 'app' and table_name like 'ai_quota%'"));
        foreach (var bad in (string[])["gsk_AbC123", "a b", "", "main\n", new('a', 41)])
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AI_CLOUDFLARE_NEURONS_PER_DAY"] = "1", ["AI_CLOUDFLARE_REQUESTS_PER_MINUTE"] = "1", ["AI_CLOUDFLARE_POOL"] = bad }).Build();
            Assert.Null(AiLimits.Cloudflare(config));
        }
    }

    // ---------- The provider's health, for every copy and over a restart ----------
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => new(2026, 12, 29, 9, 20, 0, TimeSpan.Zero); }

    [Fact]
    public void Only_what_a_failure_says_about_the_provider_counts()
    {
        var quota = new AiQuota("fake", null, new Clock());
        foreach (var fault in (AiFault?[])[null, AiFault.Unreachable, AiFault.ServerError, AiFault.Busy]) Assert.Equal(("failed", null), quota.Failed(fault));
        foreach (var fault in (AiFault[])[AiFault.Refused, AiFault.Rejected]) Assert.Equal((null, null), quota.Failed(fault));
        Assert.Equal((null, new TimeSpan(14, 40, 0)), quota.Failed(AiFault.UsedUp));
        Assert.Equal(("key_rejected", null), quota.Failed(AiFault.KeyRejected));
        foreach (var (said, wait) in new[] { ((int?)null, 60), (-5, 60), (7, 7), (900_000, 86_400) })
            Assert.Equal(("failed", TimeSpan.FromSeconds(wait)), quota.Failed(AiFault.RateLimited, said is { } s ? TimeSpan.FromSeconds(s) : null));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("server error")]
    [InlineData("rate limit")]
    public async Task After_three_failures_everybody_waits_and_one_call_tries_it(string what)
    {
        var works = false;
        var fake = new FakeProvider(async ct =>
        {
            if (works) { await Task.Delay(200, ct); return new(Good, 1, 1); }
            if (what == "timeout") await Task.Delay(Timeout.Infinite, ct);
            throw new AiProviderException(what == "rate limit" ? AiFault.RateLimited : AiFault.ServerError, TimeSpan.FromSeconds(1));
        });
        var limits = new AiLimits(NewPool(), 1e6, 1_000);
        Copy[] copies = [new(api, fake, limits), new(api, fake, limits)];
        Task Later(double minutes) => LaterAsync(Full(limits.Pool), TimeSpan.FromMinutes(minutes));
        async Task<int> AllAsync() // 20 people at once at both copies. How many of them reach the provider
        {
            var before = fake.Calls;
            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => copies[i % 2].AskAsync(), Ct)));
            Assert.All(results.Where(r => r.CallId is null), r => Assert.True(r is { Failure: AiFailure.NoRoom, Fault: AiFault.Paused } || what == "rate limit" && r is { Failure: AiFailure.NoRoom, Fault: AiFault.UsedUp }, $"{r}"));
            return fake.Calls - before;
        }

        for (var i = 0; i < 3; i++) { await copies[i % 2].AskAsync(); await Later(0.1); }
        Assert.Equal(0, await AllAsync());
        foreach (var copy in copies) await copy.DisposeAsync();
        copies = [new(api, fake, limits), new(api, fake, limits)]; // a restart changes nothing
        Assert.Equal(0, await AllAsync());
        // 10 minutes, of which some have gone. Then 20, 40 and so on, but never more than a day
        foreach (var minutes in (int[])[10, 20, 40, 80, 160, 320, 640, 1_280, 1_440, 1_440])
        {
            await Later(minutes - 0.5); Assert.Equal(0, await AllAsync());
            await Later(0.6); Assert.Equal(1, await AllAsync());
        }
        works = true;
        await Later(1_441); Assert.Equal(1, await AllAsync());
        Assert.Equal(20, await AllAsync()); // it works again, for everybody
        foreach (var copy in copies) await copy.DisposeAsync();
    }

    /// <summary>The one call that tries it can end without a word, when its person leaves or its copy stops. Then another one may.</summary>
    [Fact]
    public async Task A_try_without_an_end_blocks_nobody_for_long()
    {
        var (user, pool) = (Guid.NewGuid(), NewPool());
        async Task<object?> Take() => await ReserveAsync(await StartAsync(user), user, pool, 1, "1000, 50, 60, 500");
        for (var i = 0; i < 3; i++) Assert.Equal(true, await FailAsync(await TakenAsync(user, pool), user));
        Assert.Equal("paused", await Take());
        await LaterAsync(Full(pool), TimeSpan.FromMinutes(11));
        Assert.Equal("ok", await Take());
        Assert.Equal("paused", await Take());
        await LaterAsync(Full(pool), TimeSpan.FromSeconds(31));
        Assert.Equal("ok", await Take());
    }

    [Fact]
    public async Task One_failure_counts_once_and_late_ones_make_a_pause_no_longer()
    {
        var (user, pool) = (Guid.NewGuid(), NewPool());
        Guid[] calls = [.. await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => TakenAsync(user, pool)))];
        Assert.Equal(true, await FailAsync(calls[0], user));
        for (var i = 0; i < 3; i++) Assert.Equal(false, await FailAsync(calls[0], user)); // it has ended
        Assert.Equal(false, await FailAsync(calls[1], Guid.NewGuid())); // somebody else's
        Assert.Equal("1 0", await HealthAsync());
        foreach (var call in calls[1..]) Assert.Equal(true, await FailAsync(call, user));
        Assert.Equal("6 1", await HealthAsync());
        Assert.True(await ApiFixture.ScalarAsync<bool>("select paused_until between now() + interval '9 minutes' and now() + interval '10 minutes' from app.ai_quota_pools where pool = $1", Full(pool)));

        Task<string> HealthAsync() => ApiFixture.ScalarAsync<string>("select cardinality(failures) || ' ' || pauses from app.ai_quota_pools where pool = $1", Full(pool));
    }

    private static async Task<Guid> TakenAsync(Guid user, string pool)
    {
        var call = await StartAsync(user);
        Assert.Equal("ok", await ReserveAsync(call, user, pool, 1, "1000, 50, 60, 500"));
        return call;
    }
    /// <summary>As the gateway does it: both, in one transaction.</summary>
    private static Task<object?> FailAsync(Guid call, Guid user) =>
        AsAsync($"with s as materialized (select app.settle_ai_quota('{call}', null, null, null, 'failed') as ok) select case when ok then app.finish_ai_call('{call}', 'provider_failed', 1, null, null) else false end from s", user);

    // ---------- Until a person has looked ----------
    [Theory]
    [InlineData("key_rejected")]
    [InlineData("overrun")]
    public async Task A_rejected_key_and_a_wrong_sum_stop_every_copy_until_the_owner_has_looked(string why)
    {
        var bad = true;
        var fake = new FakeProvider(_ => !bad ? Task.FromResult(new AiReply(Good, 1, 1)) : why == "overrun" ? Task.FromResult(new AiReply(Good, 100, 1_000_000)) : throw new AiProviderException(AiFault.KeyRejected));
        var limits = new AiLimits(NewPool(), 1e7, 1_000);
        await using (var one = new Copy(api, fake, limits)) Assert.Equal(why == "overrun" ? null : AiFailure.ProviderFailed, (await one.AskAsync()).Failure);
        bad = false;
        await LaterAsync(Full(limits.Pool), TimeSpan.FromDays(40)); // no time heals it
        await using var restarted = new Copy(api, fake, limits);
        var refused = await restarted.AskAsync();
        Assert.Equal((why == "overrun" ? AiFailure.NoRoom : AiFailure.ProviderFailed, why == "overrun" ? AiFault.UsedUp : AiFault.KeyRejected, null, 1), (refused.Failure, refused.Fault, refused.CallId, fake.Calls));
        Assert.Contains($"isn't asked until a person has looked: {why}", api.Logs.Text);
        await RunAsync(Release(Full(limits.Pool)), "postgres");
        Assert.Null((await restarted.AskAsync()).Failure);
    }

    /// <summary>A call that was already on its way when the account stopped.</summary>
    [Fact]
    public async Task A_late_success_opens_nothing_that_was_stopped()
    {
        var (user, pool) = (Guid.NewGuid(), NewPool());
        Guid[] calls = [await TakenAsync(user, pool), await TakenAsync(user, pool)];
        Assert.Equal(true, await AsAsync($"select app.settle_ai_quota('{calls[0]}', null, null, null, 'key_rejected')", user));
        Assert.Equal(true, await AsAsync($"select app.settle_ai_quota('{calls[1]}', 1, 1, null, 'worked')", user));
        Assert.Equal("key_rejected", await ReserveAsync(await StartAsync(user), user, pool, 1));
    }

    /// <summary>The line in the document that the owner uses.</summary>
    private static string Release(string pool) => $"update app.ai_quota_pools set blocked = null where pool = '{pool}'";

    [Fact]
    public async Task Another_name_in_the_settings_never_begins_with_an_empty_count()
    {
        var (user, pool) = (Guid.NewGuid(), NewPool());
        var (old, renamed) = (Full(pool), Full(pool) + "-new");
        async Task<object?> Take(string name) => await AsAsync($"select app.reserve_ai_quota('{await StartAsync(user)}', '{name}', 1, 1, 1000, 2, 2, 500, 60, 86400)", user);
        Assert.Equal("ok", await Take(old));
        Assert.Equal("other_account", await Take(renamed));
        await RunAsync($"update app.ai_quota_pools set pool = '{renamed}' where pool = '{old}'", "postgres"); // the owner renames it, and the count goes along
        Assert.Equal("other_account", await Take(old));
        Assert.Equal("ok", await Take(renamed));
        Assert.Equal("used_up", await Take(renamed));
    }

    // ---------- The largest size ----------
    /// <summary>The worst text there can be: every byte of it is a token, and the reply is as long as it may be. Then the reservation is exactly enough.</summary>
    [Fact]
    public async Task A_reservation_for_the_day_covers_the_largest_call()
    {
        FakeProvider? fake = null;
        fake = new(_ =>
        {
            var prompt = fake!.Last!;
            var bytes = new[] { prompt.Instructions, prompt.Input, ChatProvider.Plain(prompt.Schema).ToJsonString() }.Sum(System.Text.Encoding.UTF8.GetByteCount);
            return Task.FromResult(new AiReply(Good, bytes + 500, prompt.MaxOutput));
        });
        var limits = new AiLimits(NewPool(), 1e6, 1_000);
        await using var copy = new Copy(api, fake, limits);
        for (var i = 0; i < 2; i++) Assert.Null((await copy.AskAsync()).Failure); // the second one: the first was no overrun
        Assert.Equal(1L, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_quota_pools where pool = $1 and blocked is null", Full(limits.Pool)));
        Assert.Equal(6 + 500, AiModel.Most("é€x")); // 2, 3 and 1 bytes
    }

    // ---------- The two lengths ----------
    [Fact]
    public async Task Both_lengths_are_settings_and_a_change_never_forgets_a_use()
    {
        var (user, pool) = (Guid.NewGuid(), NewPool());
        async Task<object?> Take(string seconds) => await ReserveAsync(await StartAsync(user), user, pool, 1, "1000, 1, 2, 500", seconds);
        Assert.Equal("ok", await Take("10, 100"));
        Assert.Equal("rate_limited", await Take("10, 100"));
        await LaterAsync(Full(pool), TimeSpan.FromSeconds(11));
        Assert.Equal("rate_limited", await Take("60, 100")); // longer now, so it counts again
        Assert.Equal("ok", await Take("10, 100"));
        await LaterAsync(Full(pool), TimeSpan.FromDays(3));
        Assert.Equal("used_up", await Take("10, 604800")); // a week: what was used three days ago is still known
        Assert.Equal("ok", await Take("10, 86400"));
        await LaterAsync(Full(pool), TimeSpan.FromDays(27.9));
        Assert.Equal("used_up", await Take("10, 2678400"));
        await LaterAsync(Full(pool), TimeSpan.FromDays(4));
        Assert.Equal("ok", await Take("10, 2678400"));
        Assert.Equal("1 1 0", await UsedAsync(pool)); // and what no setting can ask for any more is gone
        foreach (var bad in (string[])["0, 100", "-1, 100", "null, 100", "3601, 86400", "60, 59", "60, null", "60, 2678401"]) Assert.Equal("not_allowed", await Take(bad));
    }

    [Theory]
    [InlineData(null, null, 60, 86_400)] // what "per minute" and "per day" say
    [InlineData("30", "3600", 30, 3_600)]
    [InlineData("3600", "2678400", 3_600, 2_678_400)]
    [InlineData("0", null, 0, 0)]
    [InlineData("-60", null, 0, 0)]
    [InlineData("3601", null, 0, 0)]
    [InlineData("", null, 0, 0)]
    [InlineData("a minute", null, 0, 0)]
    [InlineData("60", "59", 0, 0)]
    [InlineData(null, "2678401", 0, 0)]
    [InlineData(null, "99999999999999", 0, 0)]
    public void A_length_that_makes_no_sense_closes_the_provider(string? shorter, string? longer, int expectedShort, int expectedLong)
    {
        foreach (var name in (string[])["CLOUDFLARE", "GROQ"])
        {
            AiLimits? Read(params (string, string?)[] changes)
            {
                Dictionary<string, string?> all = new() { [$"AI_{name}_POOL"] = "main" };
                foreach (var each in (string[])["NEURONS_PER_DAY", "TOKENS_PER_DAY", "REQUESTS_PER_DAY", "REQUESTS_PER_MINUTE", "TOKENS_PER_MINUTE"]) all[$"AI_{name}_{each}"] = "10000000";
                foreach (var (key, value) in changes) all[$"AI_{name}_{key}"] = value;
                var config = new ConfigurationBuilder().AddInMemoryCollection(all).Build();
                return name == "GROQ" ? AiLimits.Groq(config) : AiLimits.Cloudflare(config);
            }
            var limits = Read(("SHORT_WINDOW_SECONDS", shorter), ("LONG_WINDOW_SECONDS", longer));
            Assert.Equal((expectedShort, expectedLong), (limits?.ShortSeconds ?? 0, limits?.LongSeconds ?? 0));
            Assert.NotNull(Read());
            Assert.Null(Read(("REQUESTS_PER_MINUTE", "10000001"))); // a slip of the finger
        }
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
        async Task<(string Forth, string Back)> FileAsync(string name) // back: what the file itself says
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(Here())!, $"../../supabase/migrations/{name}.sql"), Ct);
            return ($"set role postgres; {sql}; reset role", sql.Split("-- To go back")[1].Split('\n')[0].Split(": ", 2)[1]);
        }
        var (first, second) = (await FileAsync("20270103090000_ai_quota"), await FileAsync("20270104090000_ai_quota_limits"));
        async Task GoneAsync() => Assert.Equal(0L, await Run("select (select count(*) from pg_class where relname like 'ai_quota%') + (select count(*) from pg_proc where proname like '%ai_quota')"));
        var before = await Run(All);
        await Run(second.Back); await GoneAsync();
        await Run(first.Forth);
        await Run(first.Back); await GoneAsync();
        await Run(first.Forth);
        await Run(second.Forth);
        Assert.Equal(before, await Run(All));
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
