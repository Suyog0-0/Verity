using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>
/// A web server on this computer that plays both providers. It hears the real bytes of a real connection, and answers what a test wrote down.
/// It says something about Verity's adapters and routing. It says nothing about a provider or a model.
/// </summary>
internal sealed class StandIn : IAsyncDisposable
{
    public sealed record Got(string Side, string Method, string Path, Dictionary<string, string> Headers, string Body)
    {
        public JsonNode Json => JsonNode.Parse(Body)!;
        public string Input => Json["messages"]![1]!["content"]!.GetValue<string>();
        public string Everything => $"{Path} {string.Join(' ', Headers.Select(h => $"{h.Key}: {h.Value}"))} {Body}";
    }

    private readonly WebApplication _app;
    private readonly Dictionary<string, Queue<Func<HttpContext, Task>>> _script;
    public ConcurrentQueue<Got> All { get; } = new();
    public Uri Cloudflare => new($"{_app.Urls.Single()}/cloudflare/v1/");
    public Uri Groq => new($"{_app.Urls.Single()}/groq/v1/");
    public string Calls => $"{All.Count(g => g.Side == "cloudflare")}+{All.Count(g => g.Side == "groq")}";

    private StandIn(Func<HttpContext, Task>[] cloudflare, Func<HttpContext, Task>[] groq)
    {
        _script = new() { ["cloudflare"] = new(cloudflare), ["groq"] = new(groq) };
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        _app = builder.Build();
        _app.Urls.Add("http://127.0.0.1:0");
        _app.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var side = context.Request.Path.Value!.Split('/')[1];
            All.Enqueue(new(side, context.Request.Method, context.Request.Path, context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString()), await reader.ReadToEndAsync()));
            // Asking for more than was written down is a mistake, never a silent success
            await (_script[side].TryDequeue(out var next) ? next : Status(418))(context);
        });
    }

    public static async Task<StandIn> StartAsync(Func<HttpContext, Task>[] cloudflare, params Func<HttpContext, Task>[] groq)
    {
        var made = new StandIn(cloudflare, groq);
        await made._app.StartAsync();
        return made;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    // ---------- What it can answer ----------
    public static string Chat(string? content, string finish = "stop", string usage = """{"prompt_tokens":12,"completion_tokens":34,"total_tokens":46}""") =>
        $$"""{"id":"x","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"message":{"role":"assistant","content":{{JsonSerializer.Serialize(content)}}},"finish_reason":"{{finish}}"}],"usage":{{usage}}}""";
    public static Func<HttpContext, Task> Says(string content) => Status(200, Chat(content));
    public static Func<HttpContext, Task> Status(int status, string body = "", params (string Name, string Value)[] headers) => async context =>
    {
        context.Response.StatusCode = status;
        foreach (var (name, value) in headers) context.Response.Headers[name] = value;
        await context.Response.WriteAsync(body);
    };
    public static readonly Func<HttpContext, Task> Breaks = context => { context.Abort(); return Task.CompletedTask; };
    /// <summary>Until the caller gives up.</summary>
    public static readonly Func<HttpContext, Task> Hangs = async context => { try { await Task.Delay(System.Threading.Timeout.Infinite, context.RequestAborted); } catch (OperationCanceledException) { } };
}

/// <summary>The adapters for Cloudflare and Groq, the routing and the shared quota, against a stand-in on this computer.</summary>
public sealed class ProviderTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private const string Sentinel = "SENTINEL-Rose-Miller-key-very-secret";
    private const string Question = "How many claims over 500 in the North in 2024?";
    private static readonly string Plan = JsonSerializer.Serialize(AskAgentTests.Plan(ConclusionKind.Show, ["r1"], AskAgentTests.Run("r1", AskAgentTests.Query())), Contract.Json);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly Dictionary<string, string?> Limits = new()
    {
        ["AI_CLOUDFLARE_NEURONS_PER_DAY"] = "8000", ["AI_CLOUDFLARE_REQUESTS_PER_MINUTE"] = "200",
        ["AI_GROQ_TOKENS_PER_DAY"] = "160000", ["AI_GROQ_REQUESTS_PER_MINUTE"] = "8", ["AI_GROQ_REQUESTS_PER_DAY"] = "80", ["AI_GROQ_TOKENS_PER_MINUTE"] = "7000",
        ["AI_CLOUDFLARE_POOL"] = "test", ["AI_GROQ_POOL"] = "test",
    };
    private static IConfiguration Config(params (string Name, string? Value)[] changes)
    {
        var all = new Dictionary<string, string?>(Limits);
        foreach (var (name, value) in changes) all[name] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(all).Build();
    }

    // ---------- What is sent ----------
    private static AiPrompt Prompt<T>(string input = "{\"a\":\"“b” é\"}") => new("Do this.", input, AiGateway.Json.GetJsonSchemaAsNode(typeof(T)), 1_234);
    private static ChatProvider Provider(bool groq, StandIn at) => groq ? new GroqProvider(AiRoutes.GptOss, at.Groq) : new CloudflareProvider(AiRoutes.Glm, at.Cloudflare);

    [Theory]
    [InlineData(false, """{"model":"@cf/zai-org/glm-4.7-flash","messages":[{"role":"system","content":"Do this."},{"role":"user","content":"{\"a\":\"“b” é\"}"}],"response_format":{"type":"json_schema","json_schema":{"name":"reply","schema":FORM}},"max_completion_tokens":1234,"temperature":0,"stream":false,"chat_template_kwargs":{"enable_thinking":false}}""")]
    [InlineData(true, """{"model":"openai/gpt-oss-120b","messages":[{"role":"system","content":"Do this."},{"role":"user","content":"{\"a\":\"“b” é\"}"}],"response_format":{"type":"json_schema","json_schema":{"name":"reply","strict":true,"schema":FORM}},"max_completion_tokens":1234,"temperature":0,"stream":false,"reasoning_effort":"low","include_reasoning":false}""")]
    public async Task The_request_has_these_bytes_and_no_others(bool groq, string expected)
    {
        await using var at = await StandIn.StartAsync([StandIn.Says("{}")], StandIn.Says("{}"));
        // As inside the running API, where every request of a person has an id that .NET would pass on
        using var activity = new Activity("a request").SetIdFormat(ActivityIdFormat.W3C).AddBaggage("user", Sentinel).Start();
        var reply = await Provider(groq, at).CompleteAsync(Prompt<Conclusion>(), Ct);
        Assert.Equal(new AiReply("{}", 12, 34), reply);
        var got = Assert.Single(at.All);
        const string form = """{"type":"object","properties":{"kind":{"enum":["show","top","bottom","change","is_more","is_less","same_top","at_top","at_bottom","where_more","where_less"],"type":"string"},"on":{"type":"array","items":{"type":"string"}}},"required":["kind","on"],"additionalProperties":false}""";
        Assert.Equal(expected.Replace("FORM", form), got.Body);
        Assert.Equal(("POST", groq ? "/groq/v1/chat/completions" : "/cloudflare/v1/@cf/zai-org/glm-4.7-flash"), (got.Method, got.Path));
        Assert.Equal(["Content-Length", "Content-Type", "Host"], got.Headers.Keys.Order()); // no trace id, no cookie, no name of a program
        Assert.Equal("application/json", got.Headers["Content-Type"]);
    }

    /// <summary>Groq's strict mode wants every field required and nothing else allowed. References and types that are left out aren't described there, so they aren't used.</summary>
    [Theory]
    [InlineData(typeof(SuggestionReply), 6)]
    [InlineData(typeof(Step), 0)] // Ask's form has no free text
    public void The_form_of_a_reply_fits_a_strict_mode(Type reply, int texts)
    {
        var form = ChatProvider.Plain((JsonNode)typeof(Contract).GetMethod(nameof(Contract.Schema))!.MakeGenericMethod(reply).Invoke(null, null)!); // as the gateway asks for it
        Assert.Equal("object", form["type"]!.GetValue<string>());
        var objects = 0;
        void Look(JsonNode? node)
        {
            if (node is JsonArray a) foreach (var n in a) Look(n);
            if (node is not JsonObject o) return;
            Assert.False(o.ContainsKey("$ref"));
            if (o["enum"] is not null) Assert.NotNull(o["type"]);
            if (o["items"] is { } items) Assert.True(items["type"] is JsonValue || items["anyOf"]!.AsArray().All(i => i!["type"] is JsonValue)); // one type, so never null
            if (o["properties"] is JsonObject fields)
            {
                objects++;
                Assert.False(o["additionalProperties"]!.GetValue<bool>());
                Assert.Equal(fields.Select(f => f.Key).Order(), o["required"]!.AsArray().Select(r => r!.GetValue<string>()).Order());
            }
            foreach (var (_, n) in o) Look(n);
        }
        Look(form);
        Assert.True(objects >= 6);
        Assert.Equal(texts, form.ToJsonString().Split("{\"type\":\"string\",\"maxLength\":240}").Length - 1);
    }

    /// <summary>Groq's page doesn't name "maxLength" for strict mode, so it isn't sent there. The check refuses a long text whatever a provider does.</summary>
    [Fact]
    public async Task Groq_gets_no_longest_length_and_a_long_text_is_refused_all_the_same()
    {
        await using var at = await StandIn.StartAsync([StandIn.Says("{}")], StandIn.Says("{}"));
        foreach (var groq in (bool[])[false, true]) await Provider(groq, at).CompleteAsync(Prompt<SuggestionReply>(), Ct);
        var (cloudflare, strict) = (at.All.First().Body, at.All.Last().Body);
        Assert.Equal((6, 0), (cloudflare.Split("maxLength").Length - 1, strict.Split("maxLength").Length - 1));
        Assert.Contains("\"reason\":{\"type\":\"string\"}", strict);
        var summary = SuggestionTests.Values.Summary;
        var reply = JsonNode.Parse(SuggestionTests.Good(SuggestionTests.Values))!;
        Assert.Empty(SuggestionCheck.Problems(Contract.Parse<SuggestionReply>(reply.ToJsonString())!, summary));
        reply["meanings"]![0]!["reason"] = new string('a', SuggestionCheck.MostText + 1);
        Assert.NotEmpty(SuggestionCheck.Problems(Contract.Parse<SuggestionReply>(reply.ToJsonString())!, summary));
    }

    /// <summary>Until the owner allows a provider. An address that only looks local isn't.</summary>
    [Theory]
    [InlineData("https://provider.example/v1/")]
    [InlineData("https://localhost.provider.example/v1/")]
    [InlineData("http://192.168.1.20/v1/")]
    public void No_address_outside_this_computer_is_accepted(string address)
    {
        Assert.Throws<InvalidOperationException>(() => new CloudflareProvider(AiRoutes.Gemma, new(address)));
        Assert.Throws<InvalidOperationException>(() => new GroqProvider(AiRoutes.GptOss, new(address)));
        Assert.Throws<InvalidOperationException>(() => AiRoutes.Candidates(Config(), TimeProvider.System, new("http://127.0.0.1:1/"), new(address)));
    }

    private const string Real = "https://api.cloudflare.com/client/v4/accounts/0123456789abcdef0123456789abcdef/ai/run/";

    /// <summary>The owner said yes to one address, for two models and with a key. Nothing here is asked: making a provider opens no connection.</summary>
    [Fact]
    public void Of_Cloudflare_only_the_one_address_is_accepted()
    {
        foreach (var model in (string[])[AiRoutes.Gemma, AiRoutes.Glm]) Assert.Equal(model, new CloudflareProvider(model, new(Real), key: "k").Model);
        foreach (var other in (string[])[Real.Replace("https", "http"), Real.Replace(".com", ".com.example.net"), Real.Replace("api.", "api.x@evil."), Real.Replace("https://", "https://a:b@"), Real.Replace(".com/", ".com:8443/"), Real.Replace("api.cloudflare.com", "apiXcloudflare.com"),
            Real.Replace("ai/run", "ai/v1"), Real.Replace("abcdef/", "abcde/"), Real.Replace("abcdef/", "ABCDEF/"), Real + "x/", Real + "?a=b", Real.TrimEnd('/'), Real.Replace("/ai/run/", "/../../ai/run/")])
            Assert.Throws<InvalidOperationException>(() => new CloudflareProvider(AiRoutes.Gemma, new(other), key: "k"));
        foreach (var key in (string?[])[null, ""]) Assert.Throws<InvalidOperationException>(() => new CloudflareProvider(AiRoutes.Gemma, new(Real), key: key));
        foreach (var model in (string[])[AiRoutes.GptOss, "@cf/openai/gpt-oss-120b", "", AiRoutes.Glm + "/../x"]) Assert.Throws<InvalidOperationException>(() => new CloudflareProvider(model, new(Real), key: "k"));
        Assert.Throws<InvalidOperationException>(() => new GroqProvider(AiRoutes.GptOss, new(Real)));
    }

    /// <summary>The same for Groq: one address, one model, and only with a key. The running API has no route to it.</summary>
    [Fact]
    public void Of_Groq_only_the_one_address_is_accepted()
    {
        const string real = "https://api.groq.com/openai/v1/";
        Assert.Equal(AiRoutes.GptOss, new GroqProvider(AiRoutes.GptOss, new(real), key: "k").Model);
        foreach (var other in (string[])[real.Replace("https", "http"), real.Replace(".com", ".com.example.net"), real.Replace("api.", "api.x@evil."), real.Replace("https://", "https://a:b@"), real.Replace(".com/", ".com:8443/"), real.Replace("api.groq", "apiXgroq"),
            real.Replace("v1", "v2"), real + "x/", real + "?a=b", real.TrimEnd('/'), real.Replace("/v1/", "/v1/../v1/"), Real])
            Assert.Throws<InvalidOperationException>(() => new GroqProvider(AiRoutes.GptOss, new(other), key: "k"));
        foreach (var key in (string?[])[null, ""]) Assert.Throws<InvalidOperationException>(() => new GroqProvider(AiRoutes.GptOss, new(real), key: key));
        foreach (var model in (string[])["openai/gpt-oss-20b", "groq/compound", "qwen/qwen3.8-27b", "", AiRoutes.Gemma]) Assert.Throws<InvalidOperationException>(() => new GroqProvider(model, new(real), key: "k"));
        Assert.Throws<InvalidOperationException>(() => AiRoutes.Candidates(Config(), TimeProvider.System, new("http://127.0.0.1:1/"), new(real), key: "k")); // Cloudflare's key opens nothing here
    }

    /// <summary>Each key is in one header of requests to its own provider, and the other one never sees it. Cloudflare's own address answers inside "result".</summary>
    [Fact]
    public async Task Each_key_goes_only_to_its_provider_and_a_wrapped_reply_is_read()
    {
        await using var at = await StandIn.StartAsync([StandIn.Status(200, $$"""{"result":{{StandIn.Chat("{}")}},"success":true,"errors":[],"messages":[]}""")], StandIn.Says("{}"));
        var route = AiRoutes.Candidates(Config(), TimeProvider.System, at.Cloudflare, at.Groq, key: Sentinel, groqKey: "another")[0];
        Assert.Equal(new AiReply("{}", 12, 34), await route.First.Provider.CompleteAsync(Prompt<Conclusion>(), Ct));
        await route.Second!.Provider.CompleteAsync(Prompt<Conclusion>(), Ct);
        var (cloudflare, groq) = (at.All.First(), at.All.Last());
        Assert.Equal("Bearer " + Sentinel, cloudflare.Headers["Authorization"]);
        Assert.DoesNotContain(Sentinel, cloudflare.Path + cloudflare.Body + groq.Everything);
        Assert.Equal("Bearer another", groq.Headers["Authorization"]);
        Assert.DoesNotContain("another", cloudflare.Everything + groq.Path + groq.Body);
    }

    [Fact]
    public void The_program_holds_no_address_of_a_provider_and_only_the_candidates()
    {
        var bytes = File.ReadAllBytes(typeof(Program).Assembly.Location);
        var text = Encoding.Unicode.GetString(bytes) + Encoding.Unicode.GetString(bytes, 1, bytes.Length - 1) + Encoding.UTF8.GetString(bytes);
        Assert.Contains(AiRoutes.Gemma, text); // so the search finds things
        text = text.Replace("https://api.groq.com/openai/v1/", ""); // the one address its check compares with. Any other mention is still found
        foreach (var never in (string[])["api.groq", "groq.com", "workers.dev", "openrouter", "qwen"]) Assert.DoesNotContain(never, text, StringComparison.OrdinalIgnoreCase);

        var routes = AiRoutes.Candidates(Config(), TimeProvider.System, new("http://127.0.0.1:1/"), new("http://127.0.0.1:1/"));
        Assert.Equal([(AiPurpose.CleaningPlan, "cloudflare @cf/google/gemma-4-26b-a4b-it", "groq openai/gpt-oss-120b"), (AiPurpose.Ask, "cloudflare @cf/zai-org/glm-4.7-flash", "groq openai/gpt-oss-120b")],
            routes.Select(r => (r.Purpose, $"{r.First.Provider.Name} {r.First.Provider.Model}", $"{r.Second!.Provider.Name} {r.Second.Provider.Model}"))); // and none for explanations
        Assert.Same(routes[0].Second!.Quota, routes[1].Second!.Quota);
        Assert.Same(routes[0].First.Quota, routes[1].First.Quota);
    }

    // ---------- What comes back ----------
    public static TheoryData<string> Unusable => new(
        "", "not json", "<html>Bad gateway</html>", "null", "[]", "{}", """{"choices":null}""", """{"choices":[]}""", """{"choices":[null]}""", """{"choices":[{}]}""", """{"result":{"response":"{}"},"success":true}""",
        "data: {\"choices\":[]}\n\ndata: [DONE]\n\n", // a stream nobody asked for
        StandIn.Chat(null), StandIn.Chat(""), StandIn.Chat("{\"version\":1", "length"), StandIn.Chat("{}", "tool_calls"), StandIn.Chat("{}", "something_new"),
        """{"choices":[{"message":{"content":{"version":1}},"finish_reason":"stop"}]}""", """{"choices":[{"message":{"content":"{}"}}]}""",
        """{"choices":[{"message":{"content":"{}","tool_calls":[{"id":"1"}]},"finish_reason":"stop"}]}""",
        """{"choices":[{"message":{"content":"{}"},"finish_reason":"stop"},{"message":{"content":"{}"},"finish_reason":"stop"}]}""");

    [Theory]
    [MemberData(nameof(Unusable))]
    public async Task Anything_but_one_finished_reply_is_empty_and_never_guessed(string body)
    {
        foreach (var groq in new[] { false, true })
        {
            await using var at = await StandIn.StartAsync([StandIn.Status(200, body)], StandIn.Status(200, body));
            Assert.Equal("", (await Provider(groq, at).CompleteAsync(Prompt<Conclusion>(), Ct)).Json);
        }
    }

    [Theory]
    [InlineData("null", null, null)]
    [InlineData("{}", null, null)]
    [InlineData("""{"prompt_tokens":-5,"completion_tokens":7}""", null, null)]
    [InlineData("""{"prompt_tokens":0,"completion_tokens":7}""", null, null)] // nothing is given back for a size that can't be true
    [InlineData("""{"prompt_tokens":5,"completion_tokens":0}""", null, null)]
    [InlineData("""{"prompt_tokens":5,"completion_tokens":7,"total_tokens":40}""", 5, 35)] // the parts leave something out
    [InlineData("""{"prompt_tokens":5,"completion_tokens":7,"neurons":3.5}""", 5, 7)]
    public async Task Sizes_are_taken_only_if_they_make_sense(string usage, int? tokensIn, int? tokensOut)
    {
        await using var at = await StandIn.StartAsync([StandIn.Status(200, StandIn.Chat("{}", usage: usage))]);
        Assert.Equal(new AiReply("{}", tokensIn, tokensOut), await Provider(false, at).CompleteAsync(Prompt<Conclusion>(), Ct));
    }

    [Fact]
    public async Task A_reply_without_an_end_is_cut_and_thrown_away()
    {
        await using var at = await StandIn.StartAsync([StandIn.Says(new('x', ChatProvider.MaxReplyBytes))]);
        Assert.Equal(new AiReply(""), await Provider(false, at).CompleteAsync(Prompt<Conclusion>(), Ct));
    }

    [Theory]
    [InlineData(false, 401, "", AiFault.KeyRejected)]
    [InlineData(true, 403, "", AiFault.KeyRejected)]
    [InlineData(false, 429, """{"success":false,"errors":[{"code":3036,"message":"used up"}]}""", AiFault.UsedUp)]
    [InlineData(false, 429, """{"success":false,"errors":[{"code":3040,"message":"busy"}]}""", AiFault.Busy)]
    [InlineData(false, 429, """{"error":{"code":3036}}""", AiFault.UsedUp)]
    [InlineData(false, 429, "<html>", AiFault.RateLimited)]
    [InlineData(true, 429, """{"error":{"code":"rate_limit_exceeded"}}""", AiFault.RateLimited)]
    [InlineData(true, 429, """{"error":{"code":"3036"}}""", AiFault.RateLimited)] // that number means something only at Cloudflare
    [InlineData(false, 408, "", AiFault.ServerError)]
    [InlineData(true, 500, "[]", AiFault.ServerError)]
    [InlineData(true, 503, "3", AiFault.ServerError)]
    [InlineData(false, 400, "", AiFault.Rejected)]
    [InlineData(true, 404, "", AiFault.Rejected)]
    [InlineData(true, 413, "", AiFault.Rejected)]
    [InlineData(true, 204, "", AiFault.Rejected)]
    [InlineData(true, 200, """{"choices":[{"message":{"content":null,"refusal":"No."},"finish_reason":"stop"}]}""", AiFault.Refused)]
    [InlineData(false, 200, """{"choices":[{"message":{"content":"{}"},"finish_reason":"content_filter"}]}""", AiFault.Refused)]
    public async Task A_failure_becomes_a_kind_without_the_providers_words(bool groq, int status, string body, AiFault fault)
    {
        await using var at = await StandIn.StartAsync([StandIn.Status(status, status == 204 ? "" : body, ("x-note", Sentinel))], StandIn.Status(status, status == 204 ? "" : body, ("Retry-After", "7")));
        var e = await Assert.ThrowsAsync<AiProviderException>(() => Provider(groq, at).CompleteAsync(Prompt<Conclusion>(), Ct));
        Assert.Equal((fault, groq ? TimeSpan.FromSeconds(7) : null), (e.Fault, status == 200 && groq ? TimeSpan.FromSeconds(7) : e.RetryAfter));
        Assert.Null(e.InnerException);
        Assert.Equal(fault.ToString(), e.Message);
        Assert.Single(at.All); // nothing is repeated
    }

    [Fact]
    public async Task A_reply_the_provider_threw_away_itself_is_a_bad_reply_and_not_a_failure()
    {
        await using var at = await StandIn.StartAsync([], StandIn.Status(400, """{"error":{"code":"json_validate_failed","failed_generation":"x"}}"""));
        Assert.Equal(new AiReply(""), await Provider(true, at).CompleteAsync(Prompt<Conclusion>(), Ct));
    }

    /// <summary>The other way to write it: a time of day.</summary>
    [Fact]
    public async Task A_wait_until_a_time_is_understood_too()
    {
        await using var at = await StandIn.StartAsync([], StandIn.Status(429, "", ("Retry-After", DateTimeOffset.UtcNow.AddMinutes(10).ToString("R"))));
        var e = await Assert.ThrowsAsync<AiProviderException>(() => Provider(true, at).CompleteAsync(Prompt<Conclusion>(), Ct));
        Assert.InRange(e.RetryAfter!.Value, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task A_redirect_is_not_followed_and_a_closed_door_is_a_kind_too()
    {
        await using var at = await StandIn.StartAsync([StandIn.Status(307, "", ("Location", "/groq/v1/elsewhere"))]);
        Assert.Equal(AiFault.Rejected, (await Assert.ThrowsAsync<AiProviderException>(() => Provider(false, at).CompleteAsync(Prompt<Conclusion>(), Ct))).Fault);
        Assert.Equal("1+0", at.Calls);
        Assert.Equal(AiFault.Unreachable, (await Assert.ThrowsAsync<AiProviderException>(() => new GroqProvider("m", new("http://127.0.0.1:1/")).CompleteAsync(Prompt<Conclusion>(), Ct))).Fault);
    }

    // ---------- From the question through the gateway to the stand-in ----------
    /// <summary>The API with the candidates' routes, as it will be put together one day, but at the stand-in.</summary>
    private WebApplicationFactory<Program> App(StandIn at, Clock? clock = null, double seconds = 20, string cleaning = "true", string ask = "true", bool alone = false, params (string, string?)[] limits) => api.WithWebHostBuilder(b =>
    {
        // Each test begins with new accounts, because the count and the pauses are in the database
        ApiFixture.ScalarAsync<int>("with u as (delete from app.ai_quota_uses where pool ~ '^(cloudflare|groq):') select 1").GetAwaiter().GetResult();
        ApiFixture.ScalarAsync<int>("with p as (delete from app.ai_quota_pools where pool ~ '^(cloudflare|groq):') select 1").GetAwaiter().GetResult();
        var pool = Guid.NewGuid().ToString("N");
        limits = [("AI_CLOUDFLARE_POOL", pool), ("AI_GROQ_POOL", pool), .. limits];
        b.UseSetting("AI_CLEANING_ENABLED", cleaning).UseSetting("AI_ASK_ENABLED", ask).UseSetting("AI_EXPLANATIONS_ENABLED", "true");
        b.ConfigureTestServices(s =>
        {
            s.UseOldForms();
            foreach (var route in AiRoutes.Candidates(Config(limits), clock ?? TimeProvider.System, at.Cloudflare, at.Groq)) s.AddSingleton(alone ? route with { Second = null } : route);
            s.AddSingleton<IAiGateway>(p => new AiGateway(p.GetRequiredService<IConfiguration>(), p.GetRequiredService<TenantDb>(), p.GetRequiredService<ILogger<AiGateway>>(), p.GetServices<AiRoute>()) { Timeout = TimeSpan.FromSeconds(seconds) }.SayingYes(p.GetServices<AiRoute>()));
        });
    });

    private static Task<Planned> PlanAsync(WebApplicationFactory<Program> app, Guid user, CancellationToken? ct = null) =>
        app.Services.GetRequiredService<AskPlanner>().PlanAsync(AskOutline.Of(user, Question, new(2026, 12, 29)).Outline!, ct ?? Ct);

    /// <summary>What was recorded, in order: who was asked and what came of it.</summary>
    private static async Task<string> RecordAsync(Guid user) => await ApiFixture.ScalarAsync<string>(
        "select coalesce(string_agg(provider || ' ' || coalesce(outcome, 'open'), ', ' order by created_at), '') || ' / ' || count(distinct correlation_id) from app.ai_calls where owner_id = $1", user);

    private static readonly Func<HttpContext, Task> Good = StandIn.Says(Plan), Bad = StandIn.Says("{}"), Down = StandIn.Status(503, Sentinel);

    /// <summary>The numbers are those of the failure tests in docs/v3/benchmark-plan.md, which were only simulated before. Calls: the first provider, then the second.</summary>
    public static TheoryData<string, string, string, string> Cases => new()
    {
        { "F1 the first answers", "cloudflare", "1+0", "cloudflare succeeded" },
        { "F2 the first takes too long", "groq", "1+1", "cloudflare timed_out, groq succeeded" },
        { "F3a the first can't be reached", "groq", "1+1", "cloudflare provider_failed, groq succeeded" },
        { "F3b the first has a server error", "groq", "1+1", "cloudflare provider_failed, groq succeeded" },
        { "F4 the first has a rate limit", "groq", "1+1", "cloudflare provider_failed, groq succeeded" },
        { "F6 the first is busy", "groq", "1+1", "cloudflare provider_failed, groq succeeded" },
        { "F7 a bad reply and a good correction", "cloudflare", "2+0", "cloudflare succeeded, cloudflare succeeded" },
        { "F8 a bad reply and a bad correction", "groq", "2+1", "cloudflare succeeded, cloudflare succeeded, groq succeeded" },
        { "F9 cut off, and then null in a list", "groq", "2+1", "cloudflare invalid_response, cloudflare succeeded, groq succeeded" },
        { "F10 no reply is any good", "invalid_response", "2+1", "cloudflare invalid_response, cloudflare invalid_response, groq invalid_response" },
        { "F11 both are down", "provider_failed", "1+1", "cloudflare provider_failed, groq provider_failed" },
        { "F12 the key isn't accepted", "provider_failed", "1+0", "cloudflare provider_failed" },
        { "F15 the model refuses", "provider_failed", "1+0", "cloudflare provider_failed" },
        { "F16 the request isn't accepted", "provider_failed", "1+0", "cloudflare provider_failed" },
        { "F24 the first fails at its correction", "groq", "2+1", "cloudflare succeeded, cloudflare provider_failed, groq succeeded" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Who_is_asked_and_who_answers(string what, string expected, string calls, string record)
    {
        // A plan with a wrong name of a limit has the right structure and breaks a rule
        var wrong = StandIn.Says(Plan.Replace("\"filters\":[]", "\"filters\":[\"a9\"]"));
        var withNull = StandIn.Says(Plan.Replace("\"filters\":[]", "\"filters\":[null]"));
        Func<HttpContext, Task>[] first = what.Split(' ')[0] switch
        {
            "F1" => [Good], "F2" => [StandIn.Hangs], "F3a" => [StandIn.Breaks], "F3b" or "F11" => [Down], "F4" => [StandIn.Status(429)], "F6" => [StandIn.Status(429, """{"errors":[{"code":3040}]}""")],
            "F7" => [wrong, Good], "F8" => [wrong, wrong], "F9" => [StandIn.Status(200, StandIn.Chat(Plan[..40], "length")), withNull], "F10" => [Bad, Bad],
            "F12" => [StandIn.Status(401, Sentinel)], "F15" => [StandIn.Status(200, StandIn.Chat(Sentinel, "content_filter"))], "F16" => [StandIn.Status(400, Sentinel)], _ => [wrong, Down],
        };
        await using var at = await StandIn.StartAsync(first, what.StartsWith("F10") ? Bad : what.StartsWith("F11") ? Down : Good);
        await using var app = App(at, seconds: what.StartsWith("F2 ") ? 1 : 20);
        var user = Guid.NewGuid();
        using var web = new AiGatewayTests.WebRequests();
        var plan = await PlanAsync(app, user);
        Assert.Equal((expected is "cloudflare" or "groq", calls, true), (plan.Step is not null, at.Calls, plan.Asked));
        if (plan.Step is null) Assert.Equal((expected, null), (plan.Failure, plan.Call));
        else Assert.Equal((expected, null), (await ApiFixture.ScalarAsync<string>("select provider from app.ai_calls where id = $1", plan.Call!), plan.Failure));
        Assert.Equal($"{record} / 1", await RecordAsync(user));
        // Every request took room once, a correction and a second model too. Only a reply with a size gives some back
        Assert.Equal((long)at.All.Count, await ApiFixture.ScalarAsync<long>("select count(*) from app.ai_calls c join app.ai_quota_uses u on u.call_id = c.id where c.owner_id = $1 and (u.settled_at is not null) = (c.output_tokens is not null)", user));

        // Nothing left this computer, and everything that was sent says the same
        Assert.Equal(["127.0.0.1"], web.Seen.Distinct());
        Assert.Equal(at.All.Count, web.Seen.Count);
        var start = at.All.First().Input;
        foreach (var got in at.All)
        {
            if (got.Input == start) continue;
            Assert.Equal("cloudflare", got.Side); // only the correction differs, and only by Verity's own words about the reply
            var (input, was) = (JsonNode.Parse(got.Input)!.AsObject(), JsonNode.Parse(start)!.AsObject());
            Assert.All(input["problems"]!.AsArray(), p => Assert.True(Contract.Known.Contains(p!.GetValue<string>())));
            input.Remove("problems"); input.Remove("replies_left"); was.Remove("replies_left");
            Assert.Equal(was.ToJsonString(), input.ToJsonString());
        }
        foreach (var never in (string[])["500", "North", "2024", "How many", "a9"]) Assert.All(at.All, g => Assert.DoesNotContain(never, g.Input, StringComparison.OrdinalIgnoreCase));
        Assert.All(at.All, g => Assert.DoesNotContain(user.ToString(), g.Everything));
        // And no log has any of it
        foreach (var never in (string[])["SENTINEL", start, "\"calls\"", AskPlanner.Prompt[..60], "127.0.0.1:" + at.Groq.Port, "chat/completions"]) Assert.DoesNotContain(never, api.Logs.Text);
    }

    /// <summary>As in the first pilot: without a second model in the route nothing goes to Groq, whatever happens. And without room for the day nobody is asked.</summary>
    [Theory]
    [InlineData("bad", "2+0")]
    [InlineData("down", "1+0")]
    [InlineData("slow", "1+0")]
    [InlineData("no room", "0+0")]
    public async Task With_one_model_there_is_no_fallback(string what, string calls)
    {
        await using var at = await StandIn.StartAsync(what switch { "bad" => [Bad, Bad], "down" => [Down], "slow" => [StandIn.Hangs], _ => [] }, Good);
        await using var app = App(at, seconds: what == "slow" ? 1 : 20, alone: true, limits: ("AI_CLOUDFLARE_NEURONS_PER_DAY", what == "no room" ? "50" : "2000"));
        var plan = await PlanAsync(app, Guid.NewGuid());
        Assert.Equal((null, calls), (plan.Step, at.Calls));
    }

    [Fact]
    public async Task A_person_who_leaves_wakes_nobody_else()
    {
        await using var at = await StandIn.StartAsync([StandIn.Hangs], Good);
        await using var app = App(at);
        var user = Guid.NewGuid();
        using var leaves = new CancellationTokenSource();
        var plan = PlanAsync(app, user, leaves.Token);
        while (at.All.IsEmpty) await Task.Delay(10, Ct);
        leaves.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => plan);
        Assert.Equal(("1+0", "cloudflare cancelled / 1"), (at.Calls, await RecordAsync(user)));
    }

    [Fact]
    public async Task Without_enough_time_the_second_is_not_asked()
    {
        await using var at = await StandIn.StartAsync([Down], Good);
        await using var app = App(at);
        var (user, gateway) = (Guid.NewGuid(), app.Services.GetRequiredService<IAiGateway>());
        var input = AiInput.Of(AskOutline.Of(user, Question, new(2026, 12, 29)).Outline!, 2);
        var talked = await gateway.TalkAsync<Step>(user, _ => new(AiPurpose.Ask, null, Guid.NewGuid(), input), AiTalk.Least, "", _ => [], api.Logs.CreateLogger("test"), Ct);
        Assert.Equal((AiFailure.ProviderFailed, "1+0"), (talked.Failure, at.Calls));
        // The three uses leave enough: a first call of 20 seconds, and still time for another
        Assert.All([AiTalk.Batch, AskAgent.Longest], whole => Assert.True(whole - TimeSpan.FromSeconds(20) > AiTalk.Least));
        Assert.True(AiTalk.Batch < TimeSpan.FromSeconds(50));
    }

    // ---------- The switches ----------
    [Theory]
    [InlineData("true", "false")]
    [InlineData("false", "true")]
    [InlineData("false", "false")]
    public async Task Each_use_has_a_switch_of_its_own(string cleaning, string ask)
    {
        await using var at = await StandIn.StartAsync([Good]);
        await using var app = App(at, cleaning: cleaning, ask: ask);
        var gateway = app.Services.GetRequiredService<IAiGateway>();
        Assert.Equal((cleaning == "true", ask == "true", false), (gateway.IsAvailable(AiPurpose.CleaningPlan), gateway.IsAvailable(AiPurpose.Ask), gateway.IsAvailable(AiPurpose.Explanation))); // that one is switched on here, and has no model
        var plan = await PlanAsync(app, Guid.NewGuid());
        Assert.Equal(ask == "true" ? (null, "1+0") : ("disabled", "0+0"), (plan.Failure, at.Calls));
    }

    /// <summary>The old name for all three turns nothing on.</summary>
    [Fact]
    public async Task The_old_switch_does_nothing()
    {
        await using var app = api.WithWebHostBuilder(b => b.UseSetting("AI_ENABLED", "true").ConfigureTestServices(s => s.AddAi(new FakeProvider("{}"))));
        Assert.All(Enum.GetValues<AiPurpose>(), p => Assert.False(app.Services.GetRequiredService<IAiGateway>().IsAvailable(p)));
    }

    // ---------- Cleaning, from the button on ----------
    [Fact]
    public async Task Cleaning_falls_back_too_and_sends_nothing_of_the_file()
    {
        var round = SuggestionTests.Values;
        await using var at = await StandIn.StartAsync([Bad, Bad], StandIn.Says(SuggestionTests.Good(round)));
        await using var app = App(at);
        var w = await SuggestionTests.Wait(round);
        var http = SuggestionTests.Client(app, w.User);
        var made = (await (await w.Ask(http)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<SuggestionsView>(Ct))!;
        Assert.Equal(("ready", "groq", AiRoutes.GptOss, "2+1"), (made.Status, made.Provider, made.Model, at.Calls));
        Assert.Equal("cloudflare invalid_response, cloudflare invalid_response, groq succeeded / 1", await RecordAsync(w.User));

        var all = at.All.ToArray();
        Assert.Equal((round.Summary.Input(), round.Summary.Input([SuggestionCheck.NoStructure]), round.Summary.Input()), (all[0].Input, all[1].Input, all[2].Input));
        Assert.All(all, g => Assert.Equal((SuggestionService.Prompt, 3_000), (g.Json["messages"]![0]!["content"]!.GetValue<string>(), g.Json["max_completion_tokens"]!.GetValue<int>())));
        foreach (var id in (string[])[w.User.ToString(), w.Batch.ToString(), w.Run.ToString(), .. round.Open.Select(q => q.Id.ToString())]) Assert.All(all, g => Assert.DoesNotContain(id, g.Everything));
        Assert.All(all, g => Assert.DoesNotContain("40", g.Input)); // the number of its rows
        Assert.DoesNotContain(all[0].Input, api.Logs.Text);
    }

    [Fact]
    public async Task When_both_fail_everything_of_V2_goes_on()
    {
        await using var at = await StandIn.StartAsync([Down, Down], Down, Down);
        await using var app = App(at, limits: ("AI_GROQ_TOKENS_PER_MINUTE", "100000"));
        var w = await SuggestionTests.Wait(SuggestionTests.Values);
        var http = SuggestionTests.Client(app, w.User);
        var view = (await (await w.Ask(http)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<SuggestionsView>(Ct))!;
        Assert.Equal(("failed", 0, "1+1"), (view.Status, view.Items!.Length, at.Calls));
        Assert.Equal(0L, await ApiFixture.ScalarAsync<long>("select (select count(*) from app.answers where owner_id = $1) + (select count(*) from app.approvals where owner_id = $1)", w.User)); // nothing was decided
        // The person answers the question as in V2
        var round = SuggestionTests.Values;
        var use = SuggestionService.Items(JsonSerializer.Deserialize<SuggestionReply>(SuggestionTests.Good(round), AiGateway.Json)!, round.Summary).SelectMany(i => i.Uses).First();
        var question = await ApiFixture.ScalarAsync<Guid>("select id from app.questions where run_id = $1 and position = $2", w.Run, round.Open.FindIndex(q => q.Id == use.Question) + 1);
        (await http.PostAsJsonAsync($"/api/batches/{w.Batch}/questions/{question}/answer", new { decision = use.Decision, typed = (string?)null }, Ct)).EnsureSuccessStatusCode();

        var person = await AskAgentTests.PersonAsync();
        var client = SuggestionTests.Client(app, person);
        var answer = await AskAgentTests.AskAsync(client, "claims by region");
        Assert.Equal(("unavailable", "provider_failed", 0, "2+2"), (answer.Outcome, answer.Failure, answer.Evidence.Count, at.Calls));
        var v2 = await client.PostAsJsonAsync("/api/ask", new { question = "claims by region" }, Ct);
        Assert.Contains("North", await v2.EnsureSuccessStatusCode().Content.ReadAsStringAsync(Ct));
        Assert.Equal("2+2", at.Calls); // and it asked nobody
    }

    // ---------- What is left ----------
    [Fact]
    public async Task A_provider_that_is_used_up_is_left_alone_until_its_new_day()
    {
        var clock = new Clock();
        await using var at = await StandIn.StartAsync([StandIn.Status(429, """{"errors":[{"code":3036}]}"""), Good], Good, Good);
        var pool = Guid.NewGuid().ToString("N");
        await using var app = App(at, clock, limits: ("AI_CLOUDFLARE_POOL", pool));
        var user = Guid.NewGuid();
        foreach (var (hours, calls) in new[] { (0, "1+1"), (14.9, "1+2"), (0.2, "2+2") }) // 09:00, 23:54 and 00:06 UTC
        {
            clock.Now = clock.Now.AddHours(hours);
            await QuotaTests.LaterAsync($"cloudflare:{pool}", TimeSpan.FromHours(hours));
            Assert.NotNull((await PlanAsync(app, user)).Step);
            Assert.Equal(calls, at.Calls);
        }
    }

    [Fact]
    public async Task After_three_failures_a_provider_rests_and_then_one_call_tries_it()
    {
        var clock = new Clock();
        await using var at = await StandIn.StartAsync([Down, Down, Down, Good], Good, Good, Good, Good);
        var pool = Guid.NewGuid().ToString("N");
        await using var app = App(at, clock, limits: ("AI_CLOUDFLARE_POOL", pool));
        var user = Guid.NewGuid();
        foreach (var (minutes, calls) in new[] { (0, "1+1"), (1, "2+2"), (1, "3+3"), (9, "3+4"), (2, "4+4") })
        {
            await QuotaTests.LaterAsync($"cloudflare:{pool}", TimeSpan.FromMinutes(minutes));
            Assert.NotNull((await PlanAsync(app, user)).Step);
            Assert.Equal(calls, at.Calls);
        }
    }

    [Fact]
    public async Task A_rejected_key_closes_the_provider_and_nobody_stands_in()
    {
        await using var at = await StandIn.StartAsync([StandIn.Status(403), Good], Good);
        await using var app = App(at);
        var user = Guid.NewGuid();
        for (var i = 0; i < 2; i++) Assert.Equal((null, "provider_failed", i == 0, "1+0"), await PlanAsync(app, user) is var p ? (p.Step, p.Failure, p.Asked, at.Calls) : default);
    }

    /// <summary>One missing or unreadable number, and this provider isn't asked. Without any, nobody is.</summary>
    [Theory]
    [InlineData("AI_CLOUDFLARE_NEURONS_PER_DAY", null, "0+1")]
    [InlineData("AI_CLOUDFLARE_REQUESTS_PER_MINUTE", "0", "0+1")]
    [InlineData("AI_CLOUDFLARE_NEURONS_PER_DAY", "-1", "0+1")]
    [InlineData("AI_CLOUDFLARE_NEURONS_PER_DAY", "a lot", "0+1")]
    [InlineData("AI_CLOUDFLARE_NEURONS_PER_DAY", "99999999", "0+1")]
    [InlineData("AI_CLOUDFLARE_LONG_WINDOW_SECONDS", "0", "0+1")]
    [InlineData("AI_CLOUDFLARE_POOL", null, "0+1")]
    [InlineData("AI_CLOUDFLARE_POOL", "Has Spaces", "0+1")]
    [InlineData("*", null, "0+0")]
    public async Task Without_a_limit_there_is_no_call(string name, string? value, string calls)
    {
        await using var at = await StandIn.StartAsync([Good], Good);
        await using var app = App(at, limits: name == "*" ? [.. Limits.Keys.Select(k => (k, (string?)null))] : [(name, value)]);
        var user = Guid.NewGuid();
        var plan = await PlanAsync(app, user);
        Assert.Equal((calls, calls == "0+0" ? "no_room" : null, calls != "0+0"), (at.Calls, plan.Failure, plan.Asked));
        foreach (var each in Limits.Keys.Where(k => k.Contains("GROQ"))) Assert.Null(AiLimits.Groq(Config((each, null))));
    }

    /// <summary>Cleaning and Ask use one account at Groq, so what one takes the other doesn't have.</summary>
    [Fact]
    public async Task Both_uses_and_all_people_share_the_second_provider()
    {
        var clock = new Clock();
        await using var at = await StandIn.StartAsync([Down, Down], StandIn.Status(200, StandIn.Chat(SuggestionTests.Good(SuggestionTests.Values), usage: "null")), Good); // without a size, so all of it stays counted
        var pool = Guid.NewGuid().ToString("N");
        await using var app = App(at, clock, limits: [("AI_CLOUDFLARE_POOL", pool), ("AI_GROQ_POOL", pool)]);
        var w = await SuggestionTests.Wait(SuggestionTests.Values);
        (await w.Ask(SuggestionTests.Client(app, w.User))).EnsureSuccessStatusCode();
        var plan = await PlanAsync(app, Guid.NewGuid());
        Assert.Equal((null, "provider_failed", "2+1"), (plan.Step, plan.Failure, at.Calls)); // no room in this minute, and nobody waits for it
        // Two models at Cloudflare and one account. Two uses at Groq and one account
        Assert.Equal("ask @cf/zai-org/glm-4.7-flash, cleaning_plan @cf/google/gemma-4-26b-a4b-it", await UsesAsync($"cloudflare:{pool}"));
        Assert.Equal("cleaning_plan openai/gpt-oss-120b", await UsesAsync($"groq:{pool}"));
        static Task<string> UsesAsync(string name) => ApiFixture.ScalarAsync<string>("select string_agg(c.purpose || ' ' || c.model, ', ' order by c.purpose) from app.ai_quota_uses u join app.ai_calls c on c.id = u.call_id where u.pool = $1", name);
    }

    /// <summary>Verity's own limit for a person comes first. It takes nothing from the provider's, and the second one isn't a way around it.</summary>
    [Fact]
    public async Task The_limit_of_a_person_holds_for_both()
    {
        await using var at = await StandIn.StartAsync([Good], Good);
        await using var app = App(at, limits: [("AI_CLOUDFLARE_REQUESTS_PER_MINUTE", "1")]);
        var user = Guid.NewGuid();
        await ApiFixture.ScalarAsync<long>("with n as (insert into app.ai_calls (id, owner_id, purpose, correlation_id, provider, model, prompt_version) select gen_random_uuid(), $1, 'ask', gen_random_uuid(), 'fake', 'fake-1', 'test-1' from generate_series(1, 50) returning 1) select count(*) from n", user);
        Assert.Equal(("limit_reached", "0+0"), ((await PlanAsync(app, user)).Failure, at.Calls));
        Assert.Equal("1+0", (await PlanAsync(app, Guid.NewGuid())).Step is not null ? at.Calls : "none"); // the only place of this minute was still free
    }
}
