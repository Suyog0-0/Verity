using System.Security.Claims;
using Verity.Api.Application;

namespace Verity.Api.Endpoints;

public static class ActivityEndpoints
{
    public static WebApplication MapActivityEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api").WithTags("Activity").RequireAuthorization().ProducesProblem(401);
        api.MapGet("/activity", (Guid? batch, string? worker, string? type, string? status, DateTimeOffset? from, DateTimeOffset? to, string? before, ClaimsPrincipal user, ActivityService service, CancellationToken ct) =>
                service.ListAsync(user.Id(), new(batch, worker, type, status, from, to, before), ct))
            .WithSummary("What happened, newest first, 25 at a time").ProducesProblem(400);
        api.MapGet("/activity/overview", (ClaimsPrincipal user, ActivityService service, CancellationToken ct) => service.OverviewAsync(user.Id(), ct))
            .WithSummary("The workers, everything that isn't finished, and how many emails have each status");
        api.MapGet("/batches/{id:guid}/activity", (Guid id, ClaimsPrincipal user, ActivityService service, CancellationToken ct) => service.BatchAsync(user.Id(), id, ct))
            .WithSummary("Where one batch is, each of its stages, and its newest history").ProducesProblem(404);
        api.MapGet("/emails", (string? search, string? status, string? type, Guid? batch, string? sort, int? page, ClaimsPrincipal user, ActivityService service, CancellationToken ct) =>
                service.EmailsAsync(user.Id(), user.FindFirstValue("email"), search, status, type, batch, sort, page ?? 1, ct))
            .WithSummary("Emails about your batches, 25 at a time. Never their text");
        api.MapGet("/emails/{id:guid}", (Guid id, ClaimsPrincipal user, ActivityService service, CancellationToken ct) => service.EmailAsync(user.Id(), user.FindFirstValue("email"), id, ct))
            .WithSummary("One email: every attempt, what went wrong, and whether it can be sent again").ProducesProblem(404);
        return app;
    }
}
