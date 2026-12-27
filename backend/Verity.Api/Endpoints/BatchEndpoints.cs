using System.Security.Claims;
using System.Text.Json.Nodes;
using Verity.Api.Application;

namespace Verity.Api.Endpoints;

public static class BatchEndpoints
{
    public sealed record SaveBatch(string[]? ExpectedDatasets);
    public sealed record AtRevision(int Revision);
    public sealed record Decide(int Revision, Guid RunId, string? Decision, string? Comment);
    public sealed record ReadAnswer(string? Text);
    public sealed record Answer(JsonNode? Decision, string? Typed);
    public sealed record SubmitAnswers(Guid RunId);
    public sealed record DecidePlan(Guid RunId, int Version, string? Hash, string? Decision, string? Comment);
    public sealed record DecideOutput(Guid RunId, string? Hash, string? Decision, string? Comment);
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

        batches.MapGet("/{id:guid}/plan", (Guid id, ClaimsPrincipal user, PlanService service, CancellationToken ct) => service.GetAsync(user.Id(), id, ct))
            .WithSummary("The questions about a batch, their answers, and every version of its cleaning plan");
        batches.MapPost("/{id:guid}/questions/{questionId:guid}/read", (Guid id, Guid questionId, ReadAnswer body, ClaimsPrincipal user, PlanService service, CancellationToken ct) =>
                service.ReadAsync(user.Id(), id, questionId, body.Text, ct))
            .WithSummary("What a typed answer would do. Saves nothing and asks no AI");
        batches.MapPost("/{id:guid}/questions/{questionId:guid}/answer", (Guid id, Guid questionId, Answer body, ClaimsPrincipal user, PlanService service, CancellationToken ct) =>
                service.AnswerAsync(user.Id(), id, questionId, body.Decision, body.Typed, ct))
            .WithSummary("Answer a question, or change the answer. A change withdraws the plan's approval").ProducesProblem(400);
        batches.MapPost("/{id:guid}/questions/submit", (Guid id, SubmitAnswers body, ClaimsPrincipal user, PlanService service, CancellationToken ct) => service.SubmitAsync(user.Id(), id, body.RunId, ct))
            .WithSummary("Hand the answers to the worker, which writes the next version of the plan");
        batches.MapGet("/{id:guid}/suggestions", (Guid id, ClaimsPrincipal user, SuggestionService service, CancellationToken ct) => service.GetAsync(user.Id(), id, ct))
            .WithSummary("Suggested answers to the open questions. Not available while AI is off");
        batches.MapPost("/{id:guid}/suggestions", (Guid id, SubmitAnswers body, ClaimsPrincipal user, SuggestionService service, CancellationToken ct) => service.AskAsync(user.Id(), id, body.RunId, ct))
            .WithSummary("Ask AI for suggestions. They answer nothing by themselves").ProducesProblem(429)
            .WithRequestTimeout(TimeSpan.FromSeconds(50)); // two calls of 20 seconds at most
        batches.MapGet("/{id:guid}/explanations", (Guid id, ClaimsPrincipal user, ExplanationService service, CancellationToken ct) => service.GetAsync(user.Id(), id, ct))
            .WithSummary("Why rows were set aside, what was changed and what can be done. Made from saved results, without AI");
        batches.MapPost("/{id:guid}/explanations", (Guid id, SubmitAnswers body, ClaimsPrincipal user, ExplanationService service, CancellationToken ct) => service.AskAsync(user.Id(), id, body.RunId, ct))
            .WithSummary("Ask AI to say the same facts in plainer words. Changes nothing and isn't kept")
            .WithRequestTimeout(TimeSpan.FromSeconds(50)); // two calls of 20 seconds at most
        batches.MapPost("/{id:guid}/plan", (Guid id, DecidePlan body, ClaimsPrincipal user, PlanService service, CancellationToken ct) =>
                service.DecideAsync(user.Id(), id, body.RunId, body.Version, body.Hash, body.Decision, body.Comment, ct))
            .WithSummary("Approve, reject or send back one exact version of the plan. Nothing is cleaned without an approval").ProducesProblem(400).ProducesProblem(403);

        batches.MapPost("/{id:guid}/output", (Guid id, DecideOutput body, ClaimsPrincipal user, PlanService service, CancellationToken ct) =>
                service.DecideOutputAsync(user.Id(), id, body.RunId, body.Hash, body.Decision, body.Comment, ct))
            .WithSummary("Approve, reject or send back one exact cleaned result. It isn't checked or kept without an approval").ProducesProblem(400).ProducesProblem(403);

        batches.MapGet("/{id:guid}/review", (Guid id, ClaimsPrincipal user, ReviewService service, CancellationToken ct) => service.GetAsync(user.Id(), id, ct))
            .WithSummary("Every prepared revision with its decision and loads");
        batches.MapGet("/{id:guid}/review/{runId:guid}/{dataset}", (Guid id, Guid runId, string dataset, string? show, int? page, bool? masked, ClaimsPrincipal user, ReviewService service, CancellationToken ct) =>
                service.RowsAsync(user.Id(), id, runId, dataset, show, page ?? 1, masked ?? false, ct))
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
