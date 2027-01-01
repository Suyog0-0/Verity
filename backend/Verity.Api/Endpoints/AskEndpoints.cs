using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Domain;

namespace Verity.Api.Endpoints;

public static class AskEndpoints
{
    /// <param name="After">The question of the answer before it, for a follow-up such as "and by gender?". It isn't stored.</param>
    public sealed record AskQuestion(string? Question, string? After = null);
    internal const int MostRequests = 300;

    public static IServiceCollection AddAskLimit(this IServiceCollection services) => services.AddRateLimiter(options =>
    {
        // shortcut: both are counted in this process, which is right for one API instance. Move them to the database if there are more.
        // Far more than the website needs, for everything a signed-in person does. A stranger gets a 401, which costs nothing.
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => context.User.FindFirstValue("sub") is { } user
            ? RateLimitPartition.GetFixedWindowLimiter(user, _ => new() { PermitLimit = MostRequests, Window = TimeSpan.FromMinutes(1) }) : RateLimitPartition.GetNoLimiter(""));
        options.AddPolicy("ask", context => RateLimitPartition.GetFixedWindowLimiter(context.User.FindFirstValue("sub") ?? "",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
        options.OnRejected = async (context, _) =>
        {
            var asks = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>() is not null;
            await Results.Problem(asks ? "You can ask 20 questions a minute. Wait a moment and try again." : "That was too many requests in one minute. Wait a moment and try again.", statusCode: 429,
                extensions: new Dictionary<string, object?> { ["code"] = asks ? "too_many_questions" : "too_many_requests" }).ExecuteAsync(context.HttpContext);
        };
    });

    public static IEndpointRouteBuilder MapAskEndpoints(this IEndpointRouteBuilder app)
    {
        var ask = app.MapGroup("/api/ask").WithTags("Ask").RequireAuthorization().RequireRateLimiting("ask");
        ask.WithRequestTimeout(TimeSpan.FromMinutes(3));
        ask.MapPost("", (AskQuestion body, ClaimsPrincipal user, AskService service, CancellationToken ct) => service.AskAsync(user.Id(), body.Question, ct, after: body.After))
            .WithSummary("Answer a question in plain English from your own approved data")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(422).ProducesProblem(429).ProducesProblem(503).ProducesProblem(504);
        ask.MapPost("/stream", (AskQuestion body, ClaimsPrincipal user, AskService service, ILogger<AskService> log, CancellationToken ct) =>
                TypedResults.ServerSentEvents(FollowAsync(service, user.Id(), body, log, ct)))
            .WithSummary("The same, as events: a \"step\" as each stage begins, completes or fails, then one \"answer\" or \"problem\"")
            .ProducesProblem(401).ProducesProblem(429);
        ask.MapPost("/agent", (AskQuestion body, ClaimsPrincipal user, AskAgent agent, CancellationToken ct) => agent.AskAsync(user.Id(), body.Question, ct))
            .WithSummary("Ask AI about a question that Ask can't read. It chooses the queries, and Verity runs them and works out every number")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(429);
        return app;
    }

    /// <summary>The steps live only in this request: nothing is stored, and nobody else can read them. When the browser leaves, the token stops the query.</summary>
    private static async IAsyncEnumerable<SseItem<object>> FollowAsync(AskService service, Guid user, AskQuestion body, ILogger log, [EnumeratorCancellation] CancellationToken ct)
    {
        var steps = Channel.CreateUnbounded<AskStep>();
        var answering = AnswerAsync();
        await foreach (var step in steps.Reader.ReadAllAsync(CancellationToken.None)) yield return new(step, "step");
        yield return await answering;

        async Task<SseItem<object>> AnswerAsync()
        {
            try
            {
                return new(await service.AskAsync(user, body.Question, ct, step => steps.Writer.TryWrite(step), body.After), "answer");
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // The response has begun, so the status can't change any more: the refusal is an event.
                Refusal.Log(log, e);
                return new(Refusal.For(e), "problem");
            }
            finally
            {
                steps.Writer.Complete();
            }
        }
    }
}
