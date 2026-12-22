namespace Verity.Api.Domain;

/// <summary>A refusal the user may see. <c>Code</c> is stable for programs; the message is for people.</summary>
public sealed class ApiException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;

    public static ApiException NotFound() => new(404, "not_found", "That batch or upload doesn't exist.");
    public static ApiException Conflict(string code, string message) => new(409, code, message);
    public static ApiException Invalid(string code, string message) => new(400, code, message);
}
