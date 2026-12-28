using Npgsql;
using Verity.Api.Application;
using Verity.Api.Domain;

namespace Verity.Api.Endpoints;

/// <summary>What a person may read about an error. Refusals keep their message; anything unexpected becomes a plain 500 or 503.</summary>
public sealed record Refusal(int Status, string Code, string Detail)
{
    public static Refusal For(Exception? error) => error switch
    {
        ApiException e => new(e.Status, e.Code, e.Message),
        BadHttpRequestException e => new(e.StatusCode, "bad_request", "The request isn't valid."),
        NpgsqlException or Amazon.Runtime.AmazonClientException or HttpRequestException =>
            new(503, "service_unavailable", "The database or file storage isn't responding. Try again in a minute."),
        _ => new(500, "internal_error", "Something went wrong on our side."),
    };

    /// <summary>What it was and where. Never its message: one from the database can repeat a value of a person's data.</summary>
    public static void Log(ILogger log, Exception error)
    {
        if (error is not ApiException) log.LogError("A request failed: {Error}, {Cause}\n{Stack}", AiGateway.Kind(error), error.InnerException is { } cause ? AiGateway.Kind(cause) : "no cause", error.StackTrace);
    }
}
