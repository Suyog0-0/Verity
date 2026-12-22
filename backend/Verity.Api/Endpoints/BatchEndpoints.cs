using System.Security.Claims;
using Verity.Api.Application;

namespace Verity.Api.Endpoints;

public static class BatchEndpoints
{
    public sealed record SaveBatch(string[]? ExpectedDatasets);
    public sealed record AtRevision(int Revision);
    public sealed record Decide(int Revision, Guid RunId, string? Decision, string? Comment);
    public sealed record RequestUpload(string? Dataset, string? FileName, long SizeBytes, string? Sha256);

    public static IEndpointRouteBuilder MapBatchEndpoints(this IEndpointRouteBuilder app)
    {
        var batches = app.MapGroup("/api/batches").WithTags("Batches").RequireAuthorization()
            .ProducesProblem(401).ProducesProblem(404).ProducesProblem(409);

        batches.MapGet("/", (ClaimsPrincipal user, BatchService service, CancellationToken ct) => service.ListAsync(user.Id(), ct))
            .WithSummary("Your 50 newest batches");
        batches.MapGet("/{id:guid}", (Guid id, ClaimsPrincipal user, BatchService service, CancellationToken ct) => service.GetAsync(user.Id(), id, ct))
            .WithSummary("A batch: each dataset's state, what it's waiting for, and every file version");
        batches.MapPut("/{id:guid}", (Guid id, SaveBatch body, ClaimsPrincipal user, BatchService service, CancellationToken ct) => service.SaveAsync(user.Id(), id, body.ExpectedDatasets, ct))
            .WithSummary("Create a batch under an id you choose, or change its expected datasets while it's open").ProducesProblem(400);
        batches.MapPost("/{id:guid}/uploads", (Guid id, RequestUpload body, ClaimsPrincipal user, BatchService service, CancellationToken ct) =>
                service.RequestUploadAsync(user.Id(), id, body.Dataset, body.FileName, body.SizeBytes, body.Sha256, ct))
            .WithSummary("Get a 10-minute URL to upload (or replace) one dataset file").ProducesProblem(400);
        batches.MapPost("/{id:guid}/uploads/{uploadId:guid}/complete", (Guid id, Guid uploadId, ClaimsPrincipal user, BatchService service, CancellationToken ct) =>
                service.CompleteUploadAsync(user.Id(), id, uploadId, ct))
            .WithSummary("Check the uploaded file and accept or reject it").WithRequestTimeout(TimeSpan.FromMinutes(2));
        batches.MapPost("/{id:guid}/seal", (Guid id, AtRevision body, ClaimsPrincipal user, BatchService service, CancellationToken ct) => service.SealAsync(user.Id(), id, body.Revision, ct))
            .WithSummary("Finish the batch: no more uploads, ready for processing");
        batches.MapPost("/{id:guid}/revise", (Guid id, AtRevision body, ClaimsPrincipal user, BatchService service, CancellationToken ct) => service.ReviseAsync(user.Id(), id, body.Revision, ct))
            .WithSummary("Reopen a finished batch as the next revision");
        batches.MapGet("/{id:guid}/notifications", (Guid id, ClaimsPrincipal user, BatchService service, CancellationToken ct) => service.NotificationsAsync(user.Id(), id, ct))
            .WithSummary("Email delivery status for a batch");
        batches.MapGet("/{id:guid}/preparation", (Guid id, ClaimsPrincipal user, BatchService service, CancellationToken ct) => service.PreparationAsync(user.Id(), id, ct))
            .WithSummary("How a finished batch is being prepared: stages, counts and the result");

        batches.MapGet("/{id:guid}/review", (Guid id, ClaimsPrincipal user, ReviewService service, CancellationToken ct) => service.GetAsync(user.Id(), id, ct))
            .WithSummary("Every prepared revision with its decision and loads");
        batches.MapGet("/{id:guid}/review/{runId:guid}/{dataset}", (Guid id, Guid runId, string dataset, string? show, int? page, ClaimsPrincipal user, ReviewService service, HttpResponse response, CancellationToken ct) =>
            {
                response.Headers.CacheControl = "no-store"; // these are people's records
                return service.RowsAsync(user.Id(), id, runId, dataset, show, page ?? 1, ct);
            })
            .WithSummary("Every received row of one dataset, 50 at a time, with what became of it").WithRequestTimeout(TimeSpan.FromMinutes(2));
        batches.MapPost("/{id:guid}/review", (Guid id, Decide body, ClaimsPrincipal user, ReviewService service, CancellationToken ct) =>
                service.DecideAsync(user.Id(), id, body.Revision, body.RunId, body.Decision, body.Comment, ct))
            .WithSummary("Approve or reject one prepared result, once. Approving queues the load").ProducesProblem(400).ProducesProblem(403);
        batches.MapPost("/{id:guid}/load/retry", (Guid id, AtRevision body, ClaimsPrincipal user, ReviewService service, CancellationToken ct) => service.RetryAsync(user.Id(), id, body.Revision, ct))
            .WithSummary("Try a failed load again. The approval stays, and nothing is prepared again").ProducesProblem(403);

        app.MapPost("/api/notifications/{id:guid}/requeue", async (Guid id, ClaimsPrincipal user, BatchService service, CancellationToken ct) =>
            {
                await service.RequeueAsync(user.Id(), id, ct);
                return TypedResults.NoContent();
            })
            .WithTags("Notifications").RequireAuthorization().WithSummary("Send a dead email again (audited)")
            .ProducesProblem(401).ProducesProblem(404).ProducesProblem(409);
        return app;
    }

    /// <summary>The tenant is always the verified token's subject. Nothing in a URL or body can change it.</summary>
    internal static Guid Id(this ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue("sub")!);
}
