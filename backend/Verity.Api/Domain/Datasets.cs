namespace Verity.Api.Domain;

/// <summary>The three insurance files Verity accepts: their columns, and which file each one depends on.</summary>
public static class Datasets
{
    public const long MaxFileBytes = 50 * 1024 * 1024;

    /// <summary>The name only keeps obvious mistakes out. How a file is read is decided from its contents.</summary>
    public static readonly string[] FileTypes = [".csv", ".tsv", ".txt", ".json", ".jsonl"];

    public sealed record Definition(string Name, string? Parent, string[] Columns, string[] Categories);

    // In dependency order: customers, then policies, then claims.
    public static readonly Definition[] All =
    [
        new("customers", null, ["customer_id", "age", "gender", "region", "join_date"], ["gender", "region"]),
        new("policies", "customers", ["policy_id", "customer_id", "type", "premium", "start_date", "end_date"], ["type"]),
        new("claims", "policies", ["claim_id", "policy_id", "claim_date", "amount", "status"], ["status"]),
    ];

    public static Definition? Find(string? name) => All.FirstOrDefault(d => d.Name == name);
}
