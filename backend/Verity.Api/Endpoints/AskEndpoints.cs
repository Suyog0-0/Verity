using System.Security.Claims;
using System.Threading.RateLimiting;
using Verity.Api.Application;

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
        app.MapPost("/api/ask", (AskQuestion body, ClaimsPrincipal user, AskService service, CancellationToken ct) => service.AskAsync(user.Id(), body.Question, ct))
            .WithTags("Ask").WithSummary("Answer a question in plain English from your own approved data")
            .RequireAuthorization().RequireRateLimiting("ask").WithRequestTimeout(TimeSpan.FromMinutes(3))
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(422).ProducesProblem(429).ProducesProblem(503).ProducesProblem(504);
        return app;
    }
}
