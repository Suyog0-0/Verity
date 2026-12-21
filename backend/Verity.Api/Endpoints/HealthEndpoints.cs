namespace Verity.Api.Endpoints;

public static class HealthEndpoints
{
    public record HealthResponse(string Status, string Service, DateTimeOffset CheckedAt);

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health", (TimeProvider clock) =>
                TypedResults.Ok(new HealthResponse("ok", "verity-api", clock.GetUtcNow())))
            .WithName("GetHealth")
            .WithTags("Health");
        return app;
    }
}
