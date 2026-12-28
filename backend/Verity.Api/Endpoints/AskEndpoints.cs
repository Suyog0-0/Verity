using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Domain;

namespace Verity.Api.Endpoints;

public static class AskEndpoints
{
    public sealed record AskQuestion(string? Question);

    public static IServiceCollection AddAskLimit(this IServiceCollection services) => services.AddRateLimiter(options =>
    {
        // shortcut: counted in this process, which is right for one API instance. Move it to the database if there are more.
        options.AddPolicy("ask", context => RateLimitPartition.GetFixedWindowLimiter(context.User.FindFirstValue("sub") ?? "",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
        options.OnRejected = async (context, _) => await Results.Problem("You can ask 20 questions a minute. Wait a moment and try again.", statusCode: 429,
            extensions: new Dictionary<string, object?> { ["code"] = "too_many_questions" }).ExecuteAsync(context.HttpContext);
    });

    public static IEndpointRouteBuilder MapAskEndpoints(this IEndpointRouteBuilder app)
    {
        var ask = app.MapGroup("/api/ask").WithTags("Ask").RequireAuthorization().RequireRateLimiting("ask");
        ask.WithRequestTimeout(TimeSpan.FromMinutes(3));
        ask.MapPost("", (AskQuestion body, ClaimsPrincipal user, AskService service, CancellationToken ct) => service.AskAsync(user.Id(), body.Question, ct))
            .WithSummary("Answer a question in plain English from your own approved data")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(422).ProducesProblem(429).ProducesProblem(503).ProducesProblem(504);
        ask.MapPost("/stream", (AskQuestion body, ClaimsPrincipal user, AskService service, ILogger<AskService> log, CancellationToken ct) =>
                TypedResults.ServerSentEvents(FollowAsync(service, user.Id(), body.Question, log, ct)))
            .WithSummary("The same, as events: a \"step\" as each stage begins, completes or fails, then one \"answer\" or \"problem\"")
            .ProducesProblem(401).ProducesProblem(429);
        ask.MapPost("/agent", (AskQuestion body, ClaimsPrincipal user, AskAgent agent, CancellationToken ct) => agent.AskAsync(user.Id(), body.Question, ct))
            .WithSummary("Ask AI about a question that Ask can't read. It chooses the queries, and Verity runs them and works out every number")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(429);
        return app;
    }

    /// <summary>The steps live only in this request: nothing is stored, and nobody else can read them. When the browser leaves, the token stops the query.</summary>
    private static async IAsyncEnumerable<SseItem<object>> FollowAsync(AskService service, Guid user, string? question, ILogger log, [EnumeratorCancellation] CancellationToken ct)
    {
        var steps = Channel.CreateUnbounded<AskStep>();
        var answering = AnswerAsync();
        await foreach (var step in steps.Reader.ReadAllAsync(CancellationToken.None)) yield return new(step, "step");
        yield return await answering;

        async Task<SseItem<object>> AnswerAsync()
        {
            try
            {
                return new(await service.AskAsync(user, question, ct, step => steps.Writer.TryWrite(step)), "answer");
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // The response has begun, so the status can't change any more: the refusal is an event.
                if (e is not ApiException) log.LogError("Ask failed: {Error}\n{Stack}", AiGateway.Kind(e), e.StackTrace); // not its message, which could repeat a value
                return new(Refusal.For(e), "problem");
            }
            finally
            {
                steps.Writer.Complete();
            }
        }
    }
}
