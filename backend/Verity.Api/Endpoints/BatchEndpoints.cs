using System.Security.Claims;
using Verity.Api.Application;

namespace Verity.Api.Endpoints;

public static class BatchEndpoints
{
    public sealed record SaveBatch(string[]? ExpectedDatasets);
    public sealed record AtRevision(int Revision);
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
    private static Guid Id(this ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue("sub")!);
}
