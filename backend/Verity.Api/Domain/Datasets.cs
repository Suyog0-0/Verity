namespace Verity.Api.Domain;

/// <summary>The three insurance files Verity accepts: their columns, and which file each one depends on.</summary>
public static class Datasets
{
    public const long MaxFileBytes = 50 * 1024 * 1024;

    public sealed record Definition(string Name, string? Parent, string[] Columns);

    // In dependency order: customers, then policies, then claims.
    public static readonly Definition[] All =
    [
        new("customers", null, ["customer_id", "age", "gender", "region", "join_date"]),
        new("policies", "customers", ["policy_id", "customer_id", "type", "premium", "start_date", "end_date"]),
        new("claims", "policies", ["claim_id", "policy_id", "claim_date", "amount", "status"]),
    ];

    public static Definition? Find(string? name) => All.FirstOrDefault(d => d.Name == name);
}
