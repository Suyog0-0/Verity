using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Verity.Api.Application;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>A person's own yes, against the real database, and with the gateway as it runs: nobody says yes for them here.</summary>
public sealed class AiPermissionTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private sealed record Said(string Word);

    /// <summary>A provider of its own for each test, because there is one text for each use, provider and model.</summary>
    private readonly string _name = $"p{Guid.NewGuid():N}"[..20];
    private FakeProvider Fake(string model = "one") => new("""{"word":"yes"}""") { Name = _name, Model = model };

    private WebApplicationFactory<Program> With(IAiProvider first, IAiProvider? second = null, string enabled = "true") => api.WithWebHostBuilder(b => b.UseAi(enabled).ConfigureTestServices(s =>
    {
        foreach (var route in TestAi.Routes(first, second)) s.AddSingleton(route);
    }));

    private static Task<string> NoticeAsync(AiPurpose purpose, FakeProvider of, string text = "What is sent, and to whom.") => ApiFixture.ScalarAsync<string>(
        "insert into app.ai_notices (id, purpose, provider, model, body) values ('n-' || gen_random_uuid(), $1, $2, $3, $4) returning id", DataSummary.Named(purpose), of.Name, of.Model, text);

    private static HttpClient Client(WebApplicationFactory<Program> app, Guid user)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", ApiFixture.Token(user));
        return client;
    }
    private static async Task<List<AiPermission>> ListAsync(HttpClient client) => (await client.GetFromJsonAsync<List<AiPermission>>("/api/ai/permissions", Ct))!;
    private static Task<AiResult<Said>> CallAsync(WebApplicationFactory<Program> app, Guid user, bool second = false) => app.Services.GetRequiredService<IAiGateway>()
        .AskAsync<Said>(user, new(AiPurpose.Ask, null, Guid.NewGuid(), Inputs.Raw("a", owner: user), second), Ct);

    [Fact]
    public async Task Nothing_is_sent_before_a_yes_and_nothing_after_it_is_taken_back()
    {
        var (fake, user) = (Fake(), Guid.NewGuid());
        var notice = await NoticeAsync(AiPurpose.Ask, fake);
        await using var app = With(fake);
        var client = Client(app, user);

        Assert.Equal(new AiResult<Said>(null, AiFailure.NoPermission, null), await CallAsync(app, user));
        Assert.Equal((0, 0L), (fake.Calls, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_calls where owner_id = $1", user)));
        Assert.Equal([new(notice, "ask", _name, "one", "What is sent, and to whom.", null, true, null, true)], await ListAsync(client));

        for (var press = 0; press < 2; press++) (await client.PutAsync($"/api/ai/permissions/{notice}", null, Ct)).EnsureSuccessStatusCode();
        Assert.NotNull(Assert.Single(await ListAsync(client)).AllowedAt);
        Assert.Equal("yes", (await CallAsync(app, user)).Value?.Word);

        // Neither for another person nor for another use of the same model
        Assert.Equal(AiFailure.NoPermission, (await CallAsync(app, Guid.NewGuid())).Failure);
        Assert.False(await app.Services.GetRequiredService<IAiGateway>().IsAllowedAsync(user, AiPurpose.CleaningPlan, Ct));

        (await client.DeleteAsync("/api/ai/permissions/ask", Ct)).EnsureSuccessStatusCode();
        var back = Assert.Single(await ListAsync(client));
        Assert.Equal((true, true), (back.AllowedAt is null, back.TakenBackAt is not null));
        Assert.Equal(AiFailure.NoPermission, (await CallAsync(app, user)).Failure);
        Assert.Equal(1, fake.Calls);
        // What was allowed, and until when, can still be shown
        Assert.Equal(1L, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_permissions where owner_id = $1 and withdrawn_at is not null", user));
        Assert.Null(Assert.Single(await ListAsync(Client(app, Guid.NewGuid()))).TakenBackAt); // only to this person
        (await client.PutAsync($"/api/ai/permissions/{notice}", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal((true, true), Assert.Single(await ListAsync(client)) is var again ? (again.AllowedAt is not null, again.TakenBackAt is null) : default);
    }

    [Fact]
    public async Task A_yes_to_one_model_is_none_to_the_second()
    {
        var (first, second, user) = (Fake(), Fake("two"), Guid.NewGuid());
        var notice = await NoticeAsync(AiPurpose.Ask, first);
        var other = await NoticeAsync(AiPurpose.Ask, second);
        await using var app = With(first, second);
        // The other way round it isn't enough to begin, and the list says which one is needed
        var turned = Guid.NewGuid();
        (await Client(app, turned).PutAsync($"/api/ai/permissions/{other}", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal([(notice, true, false), (other, false, true)], (await ListAsync(Client(app, turned))).Select(n => (n.Notice, n.First, n.AllowedAt is not null)));
        Assert.False(await app.Services.GetRequiredService<IAiGateway>().IsAllowedAsync(turned, AiPurpose.Ask, Ct));

        (await Client(app, user).PutAsync($"/api/ai/permissions/{notice}", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal((null, AiFailure.NoPermission), ((await CallAsync(app, user)).Failure, (await CallAsync(app, user, second: true)).Failure));
        Assert.Equal((1, 0), (first.Calls, second.Calls));
    }

    [Fact]
    public async Task A_new_text_needs_a_new_yes()
    {
        var (fake, user) = (Fake(), Guid.NewGuid());
        var old = await NoticeAsync(AiPurpose.Ask, fake);
        await using var app = With(fake);
        var client = Client(app, user);
        (await client.PutAsync($"/api/ai/permissions/{old}", null, Ct)).EnsureSuccessStatusCode();
        await ApiFixture.ScalarAsync<string>("update app.ai_notices set ended_at = now() where id = $1 returning id", old);
        var next = await NoticeAsync(AiPurpose.Ask, fake, "Something else is sent.");

        Assert.Equal(AiFailure.NoPermission, (await CallAsync(app, user)).Failure);
        Assert.Equal((next, null), (Assert.Single(await ListAsync(client)) is var n ? n.Notice : "", n.AllowedAt));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsync($"/api/ai/permissions/{old}", null, Ct)).StatusCode); // a page that was open for long
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task Without_an_approved_text_or_a_switch_nothing_can_be_allowed()
    {
        var (fake, user) = (Fake(), Guid.NewGuid());
        await using var on = With(fake);
        Assert.Empty(await ListAsync(Client(on, user)));
        Assert.Equal(HttpStatusCode.Conflict, (await Client(on, user).PutAsync("/api/ai/permissions/nothing", null, Ct)).StatusCode);

        var notice = await NoticeAsync(AiPurpose.Ask, fake);
        await using var off = With(fake, enabled: "false");
        Assert.Empty(await ListAsync(Client(off, user)));
        Assert.Equal(HttpStatusCode.Conflict, (await Client(off, user).PutAsync($"/api/ai/permissions/{notice}", null, Ct)).StatusCode);

        // Allowed before it was switched off: it is still shown, and can be taken back
        (await Client(on, user).PutAsync($"/api/ai/permissions/{notice}", null, Ct)).EnsureSuccessStatusCode();
        Assert.Single(await ListAsync(Client(off, user)));
        (await Client(off, user).DeleteAsync("/api/ai/permissions/ask", Ct)).EnsureSuccessStatusCode();
        Assert.Equal((true, false), Assert.Single(await ListAsync(Client(off, user))) is var gone ? (gone.TakenBackAt is not null, gone.Open) : default);
        Assert.Equal(HttpStatusCode.Conflict, (await Client(off, user).PutAsync($"/api/ai/permissions/{notice}", null, Ct)).StatusCode); // it stays off
        Assert.Equal(HttpStatusCode.BadRequest, (await Client(off, user).DeleteAsync("/api/ai/permissions/everything", Ct)).StatusCode);
    }

    [Fact]
    public async Task Ask_says_that_it_is_not_allowed_and_sends_nothing()
    {
        var fake = Fake();
        await using var app = With(fake);
        var answer = await (await Client(app, Guid.NewGuid()).PostAsJsonAsync("/api/ask/agent", new { question = "Compare the average premium of motor and home policies" }, Ct)).Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct);
        Assert.Equal(("unavailable", "no_permission", 0), (answer.GetProperty("outcome").GetString(), answer.GetProperty("failure").GetString(), answer.GetProperty("sent").GetArrayLength()));
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task Only_a_migration_writes_a_text_and_a_function_a_yes()
    {
        foreach (var sql in (string[])["insert into app.ai_notices (id, purpose, provider, model, body) values ('x', 'ask', 'x', 'x', 'x')", "update app.ai_notices set body = 'x'", "delete from app.ai_notices",
            "insert into app.ai_permissions (owner_id, notice_id) values (gen_random_uuid(), 'x')", "update app.ai_permissions set withdrawn_at = null", "delete from app.ai_permissions"])
            foreach (var role in (string[])["verity_api", "verity_worker", "verity_reader"])
                Assert.Equal("42501", (await Assert.ThrowsAsync<Npgsql.PostgresException>(async () =>
                {
                    await using var c = new Npgsql.NpgsqlConnection(ApiFixture.ConnectionString(role));
                    await c.OpenAsync(Ct);
                    await using var command = new Npgsql.NpgsqlCommand(sql, c);
                    await command.ExecuteNonQueryAsync(Ct);
                })).SqlState);
    }

    [Fact]
    public async Task Somebody_who_asks_without_end_is_stopped_and_nobody_else()
    {
        await using var app = api.WithWebHostBuilder(_ => { }); // counts for itself
        var (busy, other) = (Client(app, Guid.NewGuid()), Client(app, Guid.NewGuid()));
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i <= Endpoints.AskEndpoints.MostRequests; i++) codes.Add((await busy.GetAsync("/api/ai/permissions", Ct)).StatusCode);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.TooManyRequests), (codes[^2], codes[^1]));
        Assert.Contains("too_many_requests", await (await busy.GetAsync("/api/ai/permissions", Ct)).Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/ai/permissions", Ct)).StatusCode);
    }
}
