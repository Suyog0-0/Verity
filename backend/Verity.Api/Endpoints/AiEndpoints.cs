using System.Security.Claims;
using Verity.Api.Application;

namespace Verity.Api.Endpoints;

public static class AiEndpoints
{
    public static IEndpointRouteBuilder MapAiEndpoints(this IEndpointRouteBuilder app)
    {
        var permissions = app.MapGroup("/api/ai/permissions").WithTags("AI").RequireAuthorization().ProducesProblem(401);
        permissions.MapGet("", (ClaimsPrincipal user, AiPermissions service, CancellationToken ct) => service.ListAsync(user.Id(), ct))
            .WithSummary("What each use of AI sends and to whom, and what you allowed. Empty while there is no AI");
        permissions.MapPut("/{notice}", (string notice, ClaimsPrincipal user, AiPermissions service, CancellationToken ct) => service.GiveAsync(user.Id(), notice, ct))
            .WithSummary("Allow what this text describes, for yourself").ProducesProblem(409);
        permissions.MapDelete("/{purpose}", (string purpose, ClaimsPrincipal user, AiPermissions service, CancellationToken ct) => service.WithdrawAsync(user.Id(), purpose, ct))
            .WithSummary("Take back everything you allowed for this use").ProducesProblem(400);
        return app;
    }
}
